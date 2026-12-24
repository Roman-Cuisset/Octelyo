using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Octelyo.Abstractions;

namespace Octelyo.Engine;

/// <summary>
/// Resolves numeric OS process IDs (PIDs) into stable, privacy-minimal <see cref="AppIdentityInfo"/>.
/// - Keys PID cache by (PID, ProcessStartTimeTicks) to handle PID reuse cleanly.
/// - Merges multiprocess applications (same executable path or MSIX package family) under one stable AppKey.
/// - Classifies known VPN tunnel processes so outer encapsulated traffic is never double-counted with app traffic.
/// - NEVER reads command-line arguments, environment variables, or remote endpoints.
/// </summary>
public sealed class ProcessIdentityResolver
{
    private const int ProcessQueryLimitedInformation = 0x1000;
    private const int ErrorInsufficientBuffer = 122;

    private static readonly string[] VpnProcessMarkers =
    [
        "tailscaled", "tailscale-ipn", "wireguard", "openvpn", "openvpnserv",
        "nordvpn-service", "nordlynx", "protonvpn", "mullvad-daemon", "warp-svc",
        "zerotier-one", "vpnclient", "vpnagent", "fortissl", "pangps"
    ];

    private static readonly string[] BrowserMarkers = ["chrome", "msedge", "firefox", "brave", "opera", "vivaldi", "arc", "zen"];
    private static readonly string[] MediaMarkers = ["vlc", "spotify", "mpv", "netflix", "plex", "twitch", "obs64", "obs32"];
    private static readonly string[] CommsMarkers = ["discord", "teams", "ms-teams", "slack", "zoom", "telegram", "signal", "thunderbird", "outlook"];
    private static readonly string[] DevMarkers = ["code", "devenv", "rider", "dotnet", "node", "python", "git", "curl", "winget", "cargo", "rustc", "wsl"];
    private static readonly string[] SyncMarkers = ["onedrive", "dropbox", "googledrivefs", "nextcloud", "syncthing", "icloud"];

    private readonly ConcurrentDictionary<int, CachedProcessEntry> pidCache = new();
    private readonly ConcurrentDictionary<string, AppIdentityInfo> pathCache = new(StringComparer.OrdinalIgnoreCase);

    public static readonly AppIdentityInfo SystemIdentity = new(
        "sys:windows-system",
        "Windows System",
        "System",
        Category: "System",
        IsSystemProcess: true);

    public static readonly AppIdentityInfo UnidentifiedIdentity = new(
        "unknown:unresolvable",
        "Unidentified Process",
        "unknown",
        Category: "Other",
        IsUnidentified: true);

    public AppIdentityInfo Resolve(uint pid)
    {
        if (pid is 0 or 4)
        {
            return SystemIdentity;
        }

        var intPid = (int)pid;
        if (OperatingSystem.IsWindows())
        {
            return ResolveWindows(intPid);
        }

        return ResolveManagedFallback(intPid);
    }

    /// <summary>
    /// Builds a stable, deterministic AppKey from an executable path or package family name.
    /// Never uses raw PID as a permanent historical identifier.
    /// </summary>
    public static string ComputeStableAppKey(string? executablePath, string? packageFamilyName, string fallbackName)
    {
        var source = !string.IsNullOrWhiteSpace(packageFamilyName)
            ? $"pkg:{packageFamilyName.Trim().ToLowerInvariant()}"
            : !string.IsNullOrWhiteSpace(executablePath)
                ? $"exe:{Path.GetFullPath(executablePath).Trim().ToLowerInvariant()}"
                : $"name:{fallbackName.Trim().ToLowerInvariant()}";

        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(source.Normalize(NormalizationForm.FormC)));
        return $"app:{Convert.ToHexString(hash)[..16].ToLowerInvariant()}";
    }

    public static bool IsVpnExecutable(string executableName)
    {
        var baseName = Path.GetFileNameWithoutExtension(executableName);
        if (string.IsNullOrWhiteSpace(baseName)) return false;
        foreach (var marker in VpnProcessMarkers)
        {
            if (baseName.Contains(marker, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    public static string ClassifyCategory(string executableName, bool isSystem, bool isVpn)
    {
        if (isVpn) return "VPN";
        if (isSystem) return "System";
        var baseName = Path.GetFileNameWithoutExtension(executableName);
        if (MatchesAny(baseName, BrowserMarkers)) return "Browser";
        if (MatchesAny(baseName, MediaMarkers)) return "Media";
        if (MatchesAny(baseName, CommsMarkers)) return "Comms";
        if (MatchesAny(baseName, DevMarkers)) return "Dev";
        if (MatchesAny(baseName, SyncMarkers)) return "Sync";
        return "Other";
    }

    public void PruneExitedProcesses()
    {
        if (pidCache.Count < 128) return;
        var nowTicks = DateTimeOffset.UtcNow.UtcTicks;
        var cutoffTicks = TimeSpan.FromMinutes(10).Ticks;
        foreach (var kvp in pidCache)
        {
            if (nowTicks - kvp.Value.LastVerifiedTicks > cutoffTicks)
            {
                pidCache.TryRemove(kvp.Key, out _);
            }
        }
    }

    private AppIdentityInfo ResolveWindows(int pid)
    {
        var handle = NativeOpenProcess(ProcessQueryLimitedInformation, false, (uint)pid);
        if (handle == IntPtr.Zero)
        {
            // Keep brief cached hit only if we have no handle (process may have just exited!).
            if (pidCache.TryGetValue(pid, out var recent) &&
                (DateTimeOffset.UtcNow.UtcTicks - recent.LastVerifiedTicks) < TimeSpan.FromSeconds(15).Ticks)
            {
                return recent.Identity;
            }
            return UnidentifiedIdentity;
        }

        try
        {
            var startTicks = TryGetProcessStartTicksWindows(handle);
            var nowTicks = DateTimeOffset.UtcNow.UtcTicks;

            if (pidCache.TryGetValue(pid, out var cached) &&
                startTicks != 0 &&
                cached.StartTimeTicks == startTicks)
            {
                // Update last verified timestamp in-place for PID reuse accuracy.
                pidCache[pid] = cached with { LastVerifiedTicks = nowTicks };
                return cached.Identity;
            }

            var exePath = TryGetProcessImagePathWindows(handle);
            var pkgFamily = TryGetPackageFamilyNameWindows(handle);
            if (string.IsNullOrWhiteSpace(exePath) && string.IsNullOrWhiteSpace(pkgFamily))
            {
                return UnidentifiedIdentity;
            }

            var identity = BuildIdentityFromLocalMetadata(exePath, pkgFamily);
            pidCache[pid] = new CachedProcessEntry(startTicks, nowTicks, identity);
            return identity;
        }
        finally
        {
            NativeCloseHandle(handle);
        }
    }

    private AppIdentityInfo ResolveManagedFallback(int pid)
    {
        try
        {
            using var proc = Process.GetProcessById(pid);
            long startTicks = 0;
            try { startTicks = proc.StartTime.ToUniversalTime().Ticks; } catch { }
            var nowTicks = DateTimeOffset.UtcNow.UtcTicks;

            if (pidCache.TryGetValue(pid, out var cached) && startTicks != 0 && cached.StartTimeTicks == startTicks)
            {
                pidCache[pid] = cached with { LastVerifiedTicks = nowTicks };
                return cached.Identity;
            }

            string? exePath = null;
            try { exePath = proc.MainModule?.FileName; } catch { }
            var fallbackName = proc.ProcessName;
            var identity = !string.IsNullOrWhiteSpace(exePath)
                ? BuildIdentityFromLocalMetadata(exePath, null)
                : new AppIdentityInfo(
                    ComputeStableAppKey(null, null, fallbackName),
                    NormalizeDisplayName(fallbackName),
                    fallbackName,
                    Category: ClassifyCategory(fallbackName, isSystem: false, isVpn: IsVpnExecutable(fallbackName)),
                    IsVpnProcess: IsVpnExecutable(fallbackName));

            pidCache[pid] = new CachedProcessEntry(startTicks, nowTicks, identity);
            return identity;
        }
        catch
        {
            return UnidentifiedIdentity;
        }
    }

    private AppIdentityInfo BuildIdentityFromLocalMetadata(string? exePath, string? packageFamilyName)
    {
        var cacheKey = !string.IsNullOrWhiteSpace(packageFamilyName)
            ? $"pkg:{packageFamilyName}"
            : exePath ?? string.Empty;

        if (!string.IsNullOrEmpty(cacheKey) && pathCache.TryGetValue(cacheKey, out var cached))
        {
            return cached;
        }

        var exeName = !string.IsNullOrWhiteSpace(exePath)
            ? Path.GetFileName(exePath)
            : packageFamilyName ?? "unknown";

        string? productName = null;
        string? companyName = null;
        if (!string.IsNullOrWhiteSpace(exePath) && File.Exists(exePath))
        {
            try
            {
                var vi = FileVersionInfo.GetVersionInfo(exePath);
                productName = CleanMeta(vi.FileDescription) ?? CleanMeta(vi.ProductName);
                companyName = CleanMeta(vi.CompanyName);
            }
            catch
            {
                // Ignore version metadata read failures cleanly.
            }
        }

        var display = NormalizeDisplayName(
            productName ??
            (!string.IsNullOrWhiteSpace(packageFamilyName)
                ? ExtractPackageDisplayName(packageFamilyName)
                : Path.GetFileNameWithoutExtension(exeName)));

        var isSystem = IsSystemExecutable(exePath, exeName);
        var isVpn = IsVpnExecutable(exeName);
        var category = ClassifyCategory(exeName, isSystem, isVpn);
        var appKey = ComputeStableAppKey(exePath, packageFamilyName, exeName);

        var info = new AppIdentityInfo(
            appKey,
            display,
            exeName,
            exePath,
            companyName,
            category,
            packageFamilyName,
            isSystem,
            isVpn,
            IsUnidentified: false);

        if (!string.IsNullOrEmpty(cacheKey))
        {
            pathCache[cacheKey] = info;
        }
        return info;
    }

    private static bool IsSystemExecutable(string? exePath, string exeName)
    {
        if (exeName.Equals("svchost.exe", StringComparison.OrdinalIgnoreCase) ||
            exeName.Equals("system", StringComparison.OrdinalIgnoreCase) ||
            exeName.Equals("lsass.exe", StringComparison.OrdinalIgnoreCase) ||
            exeName.Equals("services.exe", StringComparison.OrdinalIgnoreCase) ||
            exeName.Equals("MsMpEng.exe", StringComparison.OrdinalIgnoreCase) ||
            exeName.Equals("SearchIndexer.exe", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (!string.IsNullOrWhiteSpace(exePath))
        {
            var winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            if (!string.IsNullOrWhiteSpace(winDir) &&
                exePath.StartsWith(Path.Combine(winDir, "System32"), StringComparison.OrdinalIgnoreCase) &&
                exeName.Equals("dashost.exe", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static string ExtractPackageDisplayName(string packageFamilyName)
    {
        var idx = packageFamilyName.IndexOf('_');
        var raw = idx > 0 ? packageFamilyName[..idx] : packageFamilyName;
        var lastDot = raw.LastIndexOf('.');
        return lastDot >= 0 && lastDot < raw.Length - 1 ? raw[(lastDot + 1)..] : raw;
    }

    private static string NormalizeDisplayName(string value)
    {
        var trimmed = value.Trim();
        return string.IsNullOrWhiteSpace(trimmed) ? "Unknown" : trimmed.Normalize(NormalizationForm.FormC);
    }

    private static string? CleanMeta(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var trimmed = value.Trim();
        return trimmed.Length == 0 ? null : trimmed.Normalize(NormalizationForm.FormC);
    }

    private static bool MatchesAny(string value, string[] markers)
    {
        foreach (var m in markers)
        {
            if (value.Contains(m, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static long TryGetProcessStartTicksWindows(IntPtr handle)
    {
        return NativeGetProcessTimes(handle, out var creation, out _, out _, out _)
            ? (long)(((ulong)creation.dwHighDateTime << 32) | creation.dwLowDateTime)
            : 0;
    }

    private static string? TryGetProcessImagePathWindows(IntPtr handle)
    {
        var size = 512u;
        var buffer = new char[size];
        if (NativeQueryFullProcessImageNameW(handle, 0, buffer, ref size) && size > 0)
        {
            return new string(buffer, 0, (int)size);
        }

        if (Marshal.GetLastWin32Error() == ErrorInsufficientBuffer)
        {
            size = 2048u;
            buffer = new char[size];
            if (NativeQueryFullProcessImageNameW(handle, 0, buffer, ref size) && size > 0)
            {
                return new string(buffer, 0, (int)size);
            }
        }
        return null;
    }

    private static string? TryGetPackageFamilyNameWindows(IntPtr handle)
    {
        try
        {
            uint len = 128;
            var buffer = new char[len];
            var rc = NativeGetPackageFamilyName(handle, ref len, buffer);
            if (rc == ErrorInsufficientBuffer && len > 0 && len < 1024)
            {
                buffer = new char[len];
                rc = NativeGetPackageFamilyName(handle, ref len, buffer);
            }
            if (rc == 0 && len > 1)
            {
                var actualLen = (int)len;
                while (actualLen > 0 && buffer[actualLen - 1] == '\0') actualLen--;
                return actualLen > 0 ? new string(buffer, 0, actualLen) : null;
            }
        }
        catch (EntryPointNotFoundException)
        {
            // Older OS without packaged-app API.
        }
        catch (DllNotFoundException)
        {
        }
        return null;
    }

    private sealed record CachedProcessEntry(long StartTimeTicks, long LastVerifiedTicks, AppIdentityInfo Identity);

    [StructLayout(LayoutKind.Sequential)]
    private struct FileTime
    {
        public uint dwLowDateTime;
        public uint dwHighDateTime;
    }

    [DllImport("kernel32.dll", EntryPoint = "OpenProcess", SetLastError = true)]
    private static extern IntPtr NativeOpenProcess(int desiredAccess, [MarshalAs(UnmanagedType.Bool)] bool inheritHandle, uint processId);

    [DllImport("kernel32.dll", EntryPoint = "CloseHandle", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool NativeCloseHandle(IntPtr handle);

    [DllImport("kernel32.dll", EntryPoint = "GetProcessTimes", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool NativeGetProcessTimes(
        IntPtr handle,
        out FileTime creationTime,
        out FileTime exitTime,
        out FileTime kernelTime,
        out FileTime userTime);

    [DllImport("kernel32.dll", EntryPoint = "QueryFullProcessImageNameW", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool NativeQueryFullProcessImageNameW(
        IntPtr handle,
        uint flags,
        [Out] char[] exeName,
        ref uint size);

    [DllImport("kernel32.dll", EntryPoint = "GetPackageFamilyName", CharSet = CharSet.Unicode)]
    private static extern int NativeGetPackageFamilyName(
        IntPtr handle,
        ref uint packageFamilyNameLength,
        [Out] char[] packageFamilyName);
}
