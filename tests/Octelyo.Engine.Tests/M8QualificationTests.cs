using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Octelyo.Abstractions;
using Octelyo.Engine;
using Xunit;

namespace Octelyo.Engine.Tests;

public sealed class M8QualificationTests : IDisposable
{
    private readonly string tempDir;

    private static readonly JsonSerializerOptions CamelJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() }
    };

    private static readonly JsonSerializerOptions SettingsJsonOptions = new()
    {
        Converters = { new JsonStringEnumConverter() }
    };

    public M8QualificationTests()
    {
        tempDir = Path.Combine(Path.GetTempPath(), $"octelyo-m8-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
    }

    [Fact]
    public void RestoreDoesNotSilentlyReactivateAnySensitiveOrBackgroundOption()
    {
        var paths = new OctelyoPlatformPaths(tempDir);
        var store = new OctelyoSettingsStore(paths.SettingsPath);
        var backupSvc = new OctelyoBackupService(paths, store);

        // Create backup with every sensitive/background option enabled.
        store.Update(s => s with
        {
            CollectionConsentGranted = true,
            PerAppMonitoringEnabled = true,
            DesktopWidgetEnabled = true,
            AutoStartEnabled = true,
            AutomaticBackups = true,
            UpdateCheckEnabled = true,
            AutomaticUpdateInstall = true
        });
        var backup = backupSvc.CreateBackup(isAutomatic: false);
        Assert.True(backup.Succeeded, backup.Error);

        // Now user has disabled all of them (and consent too).
        store.Update(s => s with
        {
            CollectionConsentGranted = false,
            PerAppMonitoringEnabled = false,
            DesktopWidgetEnabled = false,
            AutoStartEnabled = false,
            AutomaticBackups = false,
            UpdateCheckEnabled = false,
            AutomaticUpdateInstall = false
        });

        var restore = backupSvc.RestoreBackup(backup.ArchivePath!, preserveCurrentConsent: true);
        Assert.True(restore.Succeeded, restore.Error);

        var after = store.Load();
        Assert.False(after.CollectionConsentGranted);
        Assert.False(after.PerAppMonitoringEnabled);
        Assert.False(after.DesktopWidgetEnabled);
        Assert.False(after.AutoStartEnabled);
        Assert.False(after.AutomaticBackups);
        Assert.False(after.UpdateCheckEnabled);
        Assert.False(after.AutomaticUpdateInstall);
    }

    [Fact]
    public void BackupValidationRejectsOutOfRangeRetentionSettings()
    {
        var badSettings = new AppSettings
        {
            RetentionRawDays = 1, // below minimum 2
            CollectorIntervalSeconds = 60
        };
        var settingsBytes = JsonSerializer.SerializeToUtf8Bytes(badSettings, SettingsJsonOptions);
        var sha = Convert.ToHexString(SHA256.HashData(settingsBytes)).ToLowerInvariant();
        var manifest = new BackupManifest(
            OctelyoBackupService.CurrentFormatVersion,
            OctelyoPlatformPaths.DefaultProductName,
            "1.0.0-rc.1",
            DateTimeOffset.UtcNow,
            IsAutomatic: false,
            OctelyoBackupService.IntegrityNoteText,
            [new BackupFileManifestEntry(OctelyoPlatformPaths.SettingsFileName, settingsBytes.Length, sha)]);

        var zipPath = Path.Combine(tempDir, "bad-retention.zip");
        using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            using (var ms = zip.CreateEntry(OctelyoBackupService.ManifestFileName).Open())
                ms.Write(JsonSerializer.SerializeToUtf8Bytes(manifest, CamelJsonOptions));
            using (var ms = zip.CreateEntry(OctelyoPlatformPaths.SettingsFileName).Open())
                ms.Write(settingsBytes);
        }

        var result = OctelyoBackupService.ValidateArchive(zipPath, runSqliteIntegrityChecks: true);
        Assert.False(result.IsValid);
        Assert.Contains("retention", result.Error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void UpdateServiceRejectsWrongArchSizeHashDowngradeAndUserInfoUrl()
    {
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var pubSpki = Convert.ToBase64String(ecdsa.ExportSubjectPublicKeyInfo());
        var policy = new UpdatePolicy(true, "github.com", pubSpki, IncludePrereleases: false, "standalone");

        var dummyFile = Path.Combine(tempDir, "Octelyo-1.0.0-win-x64.msi");
        File.WriteAllBytes(dummyFile, [1, 2, 3, 4, 5]);
        var realHash = Convert.ToHexString(SHA256.HashData([1, 2, 3, 4, 5])).ToLowerInvariant();
        var wrongHash = new string('b', 64);

        Assert.True(UpdateService.VerifyDownloadedArtifactSha256(dummyFile, realHash, 5));
        Assert.False(UpdateService.VerifyDownloadedArtifactSha256(dummyFile, wrongHash, 5));
        Assert.False(UpdateService.VerifyDownloadedArtifactSha256(dummyFile, realHash, 6));
        Assert.False(UpdateService.IsAllowedSourceUrl("https://attacker@github.com/Roman-Cuisset/Octelyo"));
        Assert.False(UpdateService.IsAllowedSourceUrl("https://github.com.evil.example/Roman-Cuisset/Octelyo"));

        // Wrong architecture rejected.
        var x64Only = new UpdateManifest(
            1, "Octelyo", "1.1.0", IsPrerelease: false, DateTimeOffset.UtcNow,
            "https://github.com/Roman-Cuisset/Octelyo/releases/tag/v1.1.0",
            "0.9.0-beta.1",
            [new UpdateAssetDescriptor("win-x64", "msi", "Octelyo-1.1.0-win-x64.msi",
                "https://github.com/Roman-Cuisset/Octelyo/releases/download/v1.1.0/Octelyo-1.1.0-win-x64.msi", 5, realHash)]);
        var x64Raw = JsonSerializer.SerializeToUtf8Bytes(x64Only, CamelJsonOptions);
        var x64Sig = Convert.ToBase64String(ecdsa.SignData(x64Raw, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation));

        var armRes = UpdateService.EvaluateManifest(x64Raw, "1.0.0", "win-arm64", "msi", policy, x64Sig);
        Assert.False(armRes.Succeeded);
        Assert.Equal("no_matching_asset_for_arch", armRes.Error);

        // Downgrade / older version yields no update available.
        var oldRes = UpdateService.EvaluateManifest(x64Raw, "2.0.0", "win-x64", "msi", policy, x64Sig);
        Assert.True(oldRes.Succeeded);
        Assert.False(oldRes.UpdateAvailable);

        // Too old current version rejected for direct upgrade.
        var tooOld = x64Only with { MinimumSupportedVersion = "1.0.0" };
        var tooOldRaw = JsonSerializer.SerializeToUtf8Bytes(tooOld, CamelJsonOptions);
        var tooOldSig = Convert.ToBase64String(ecdsa.SignData(tooOldRaw, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
        var tooOldRes = UpdateService.EvaluateManifest(tooOldRaw, "0.5.0-alpha.1", "win-x64", "msi", policy, tooOldSig);
        Assert.False(tooOldRes.Succeeded);
        Assert.Equal("direct_upgrade_unsupported_too_old", tooOldRes.Error);

        // Prerelease ignored when IncludePrereleases is false.
        var pre = x64Only with { Version = "1.2.0-rc.1", IsPrerelease = true };
        var preRaw = JsonSerializer.SerializeToUtf8Bytes(pre, CamelJsonOptions);
        var preSig = Convert.ToBase64String(ecdsa.SignData(preRaw, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
        var preRes = UpdateService.EvaluateManifest(preRaw, "1.0.0", "win-x64", "msi", policy, preSig);
        Assert.True(preRes.Succeeded);
        Assert.False(preRes.UpdateAvailable);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
        catch { }
    }
}
