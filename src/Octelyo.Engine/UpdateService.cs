using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Octelyo.Engine;

public sealed record UpdateAssetDescriptor(
    string Architecture,
    string InstallerType,
    string FileName,
    string Url,
    long SizeBytes,
    string Sha256);

public sealed record UpdateManifest(
    int FormatVersion,
    string Product,
    string Version,
    bool IsPrerelease,
    DateTimeOffset PublishedUtc,
    string ReleaseNotesUrl,
    string? MinimumSupportedVersion,
    IReadOnlyList<UpdateAssetDescriptor> Assets);

public sealed record UpdateCheckResult(
    bool Succeeded,
    bool UpdateAvailable,
    bool IsDisabledInPrivateBuild,
    string CurrentVersion,
    UpdateManifest? Manifest,
    UpdateAssetDescriptor? MatchingAsset,
    string? Error = null);

public sealed record UpdatePolicy(
    bool EnabledInDistribution,
    string AllowedHost,
    string? PublicKeySpkiBase64,
    bool IncludePrereleases,
    string PackageManagerSource);

/// <summary>
/// Offline-testable, zero-secret update manifest validator and policy engine.
/// <para>
/// Security posture for 0.9.0-beta.1 (private repository):
/// - Automatic network update checks remain EXPLICITLY INACTIVE in private beta builds
///   (no GitHub token or private repo credential is ever embedded).
/// - No automatic download or installation is ever performed; user consent is mandatory.
/// - Enforces HTTPS host allowlist, SHA-256 verification of downloaded artifacts,
///   optional ECDSA P-256 SPKI manifest signature verification (distinct from Windows Authenticode),
///   architecture/type matching, and package-manager awareness (WinGet installs defer to WinGet).
/// </para>
/// </summary>
public static class UpdateService
{
    public const int SupportedManifestFormatVersion = 1;
    public const string DefaultAllowedHost = "github.com";
    public static readonly TimeSpan DefaultCheckInterval = TimeSpan.FromHours(24);

    // Public repo is not live yet (M8). Update checks stay explicitly inactive in private builds.
    public static readonly UpdatePolicy PrivateBuildPolicy = new(
        EnabledInDistribution: false,
        AllowedHost: DefaultAllowedHost,
        PublicKeySpkiBase64: null,
        IncludePrereleases: false,
        PackageManagerSource: "standalone");

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public static bool IsCheckDue(DateTimeOffset? lastCheckUtc, DateTimeOffset nowUtc, TimeSpan? interval = null)
    {
        if (!lastCheckUtc.HasValue) return true;
        return (nowUtc - lastCheckUtc.Value) >= (interval ?? DefaultCheckInterval);
    }

    public static bool IsAllowedSourceUrl(string? rawUrl, string allowedHost = DefaultAllowedHost)
    {
        if (string.IsNullOrWhiteSpace(rawUrl)) return false;
        if (!Uri.TryCreate(rawUrl, UriKind.Absolute, out var uri)) return false;
        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)) return false;
        if (!string.IsNullOrEmpty(uri.UserInfo)) return false;
        return string.Equals(uri.Host, allowedHost, StringComparison.OrdinalIgnoreCase) ||
               (string.Equals(allowedHost, "github.com", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(uri.Host, "objects.githubusercontent.com", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Verifies a detached ECDSA P-256 (SHA-256) signature over the raw UTF-8 manifest JSON bytes.
    /// NOTE: This verifies manifest publisher integrity for Octelyo updates only; it is NOT
    /// a Windows Authenticode code signature and does not suppress SmartScreen warnings.
    /// </summary>
    public static bool VerifyManifestSignature(byte[] rawManifestUtf8, string signatureBase64, string publicKeySpkiBase64)
    {
        if (rawManifestUtf8 is null || rawManifestUtf8.Length == 0) return false;
        if (string.IsNullOrWhiteSpace(signatureBase64) || string.IsNullOrWhiteSpace(publicKeySpkiBase64)) return false;

        try
        {
            var sig = Convert.FromBase64String(signatureBase64);
            var spki = Convert.FromBase64String(publicKeySpkiBase64);
            using var ecdsa = ECDsa.Create();
            ecdsa.ImportSubjectPublicKeyInfo(spki, out var bytesRead);
            if (bytesRead != spki.Length) return false;
            return ecdsa.VerifyData(rawManifestUtf8, sig, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException)
        {
            return false;
        }
    }

    public static bool VerifyDownloadedArtifactSha256(string filePath, string expectedSha256Hex, long expectedSizeBytes)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath)) return false;
        if (string.IsNullOrWhiteSpace(expectedSha256Hex) || expectedSha256Hex.Length != 64) return false;
        if (expectedSizeBytes <= 0) return false;

        var info = new FileInfo(filePath);
        if (info.Length != expectedSizeBytes) return false;

        using var fs = File.OpenRead(filePath);
        var actualHex = Convert.ToHexString(SHA256.HashData(fs));
        return CryptographicOperations.FixedTimeEquals(
            Encoding.ASCII.GetBytes(actualHex.ToLowerInvariant()),
            Encoding.ASCII.GetBytes(expectedSha256Hex.ToLowerInvariant()));
    }

    public static UpdateCheckResult EvaluateManifest(
        byte[] rawManifestUtf8,
        string currentVersion,
        string architecture,
        string preferredInstallerType,
        UpdatePolicy policy,
        string? signatureBase64 = null)
    {
        ArgumentNullException.ThrowIfNull(policy);
        ArgumentException.ThrowIfNullOrWhiteSpace(currentVersion);

        if (!policy.EnabledInDistribution)
        {
            return new UpdateCheckResult(
                Succeeded: false,
                UpdateAvailable: false,
                IsDisabledInPrivateBuild: true,
                CurrentVersion: currentVersion,
                Manifest: null,
                MatchingAsset: null,
                Error: "update_check_inactive_private_build");
        }

        if (!string.IsNullOrWhiteSpace(policy.PublicKeySpkiBase64))
        {
            if (string.IsNullOrWhiteSpace(signatureBase64) ||
                !VerifyManifestSignature(rawManifestUtf8, signatureBase64, policy.PublicKeySpkiBase64))
            {
                return new UpdateCheckResult(false, false, false, currentVersion, null, null, "invalid_manifest_signature");
            }
        }

        UpdateManifest? manifest;
        try
        {
            manifest = JsonSerializer.Deserialize<UpdateManifest>(rawManifestUtf8, JsonOptions);
        }
        catch (JsonException ex)
        {
            return new UpdateCheckResult(false, false, false, currentVersion, null, null, $"invalid_manifest_json: {ex.Message}");
        }

        if (manifest is null || manifest.FormatVersion != SupportedManifestFormatVersion)
        {
            return new UpdateCheckResult(false, false, false, currentVersion, manifest, null, "unsupported_manifest_format");
        }

        if (!string.Equals(manifest.Product, OctelyoPlatformPaths.DefaultProductName, StringComparison.Ordinal))
        {
            return new UpdateCheckResult(false, false, false, currentVersion, manifest, null, "manifest_product_mismatch");
        }

        if (!string.IsNullOrWhiteSpace(manifest.ReleaseNotesUrl) && !IsAllowedSourceUrl(manifest.ReleaseNotesUrl, policy.AllowedHost))
        {
            return new UpdateCheckResult(false, false, false, currentVersion, manifest, null, "untrusted_release_notes_url");
        }

        if (manifest.IsPrerelease && !policy.IncludePrereleases)
        {
            return new UpdateCheckResult(true, false, false, currentVersion, manifest, null);
        }

        if (CompareSemVer(manifest.Version, currentVersion) <= 0)
        {
            return new UpdateCheckResult(true, false, false, currentVersion, manifest, null);
        }

        if (!string.IsNullOrWhiteSpace(manifest.MinimumSupportedVersion) &&
            CompareSemVer(currentVersion, manifest.MinimumSupportedVersion) < 0)
        {
            return new UpdateCheckResult(false, true, false, currentVersion, manifest, null, "direct_upgrade_unsupported_too_old");
        }

        var normalizedArch = NormalizeArch(architecture);
        var asset = manifest.Assets.FirstOrDefault(a =>
            string.Equals(NormalizeArch(a.Architecture), normalizedArch, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(a.InstallerType, preferredInstallerType, StringComparison.OrdinalIgnoreCase));

        if (asset is null)
        {
            return new UpdateCheckResult(false, true, false, currentVersion, manifest, null, "no_matching_asset_for_arch");
        }

        if (!IsAllowedSourceUrl(asset.Url, policy.AllowedHost) ||
            string.IsNullOrWhiteSpace(asset.Sha256) ||
            asset.Sha256.Length != 64 ||
            asset.SizeBytes <= 0)
        {
            return new UpdateCheckResult(false, true, false, currentVersion, manifest, null, "invalid_or_untrusted_asset_metadata");
        }

        return new UpdateCheckResult(true, true, false, currentVersion, manifest, asset);
    }

    public static int CompareSemVer(string left, string right)
    {
        var (lm, lpre) = SplitSemVer(left);
        var (rm, rpre) = SplitSemVer(right);

        var cmp = lm.CompareTo(rm);
        if (cmp != 0) return cmp;

        // Release > prerelease.
        if (string.IsNullOrEmpty(lpre) && string.IsNullOrEmpty(rpre)) return 0;
        if (string.IsNullOrEmpty(lpre)) return 1;
        if (string.IsNullOrEmpty(rpre)) return -1;

        var lParts = lpre.Split('.');
        var rParts = rpre.Split('.');
        var len = Math.Min(lParts.Length, rParts.Length);
        for (var i = 0; i < len; i++)
        {
            var lNumOk = int.TryParse(lParts[i], out var lNum);
            var rNumOk = int.TryParse(rParts[i], out var rNum);
            if (lNumOk && rNumOk)
            {
                if (lNum != rNum) return lNum.CompareTo(rNum);
            }
            else if (lNumOk != rNumOk)
            {
                return lNumOk ? -1 : 1;
            }
            else
            {
                var sc = string.CompareOrdinal(lParts[i], rParts[i]);
                if (sc != 0) return sc;
            }
        }
        return lParts.Length.CompareTo(rParts.Length);
    }

    private static (Version Core, string Pre) SplitSemVer(string raw)
    {
        var s = raw.Trim().TrimStart('v', 'V');
        var plus = s.IndexOf('+');
        if (plus >= 0) s = s[..plus];
        var dash = s.IndexOf('-');
        var coreText = dash >= 0 ? s[..dash] : s;
        var pre = dash >= 0 ? s[(dash + 1)..] : string.Empty;
        var parts = coreText.Split('.');
        var major = parts.Length > 0 && int.TryParse(parts[0], out var mj) ? mj : 0;
        var minor = parts.Length > 1 && int.TryParse(parts[1], out var mn) ? mn : 0;
        var patch = parts.Length > 2 && int.TryParse(parts[2], out var pt) ? pt : 0;
        return (new Version(major, minor, patch), pre);
    }

    private static string NormalizeArch(string arch) => arch.Trim().ToLowerInvariant() switch
    {
        "x64" or "amd64" or "win-x64" => "win-x64",
        "arm64" or "aarch64" or "win-arm64" => "win-arm64",
        _ => arch.Trim().ToLowerInvariant()
    };
}
