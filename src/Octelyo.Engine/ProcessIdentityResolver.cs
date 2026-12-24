using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Octelyo.Abstractions;

namespace Octelyo.Engine;

/// <summary>
/// Resolves numeric OS process IDs (PIDs) into stable, privacy-minimal <see cref="AppIdentityInfo"/>.
/// - Keys PID cache by (PID, ProcessStartTimeTicks) to defend against rapid PID reuse.
/// - NEVER falls back to a stale cached identity when <c>OpenProcess</c> fails (avoids misattributing
///   a reused or protected process's traffic to an exited process).
/// - Uses monotonic <see cref="Environment.TickCount64"/> for cache aging and enforces bounded cache sizes.
/// - Distinguishes exact known VPN tunnel daemons from ambiguous/uncertain VPN-like executables.
/// - NEVER reads command-line arguments, environment variables, or remote endpoints.
/// </summary>
public sealed class ProcessIdentityResolver
{
    public const int MaxPidCacheEntries = 2048;
    public const int MaxPathCacheEntries = 1024;
    private const long PidCacheTtlMs = 10 * 60 * 1000;
    private const int ProcessQueryLimitedInformation = 0x1000;
    private const int ErrorInsufficientBuffer = 122;

    // Exact executable basenames (without extension, case-insensitive) of known VPN tunnel daemons.
    // Tight matching reduces false positives (e.g., installer/UI helper binaries).
    private static readonly HashSet<string> ExactVpnDaemons = new(StringComparer.OrdinalIgnoreCase)
    {
        "tailscaled",
        "wireguard",
        "openvpn",
        "openvpnserv",
        "openvpnserv2",
        "nordlynx",
        "nordvpn-service",
        "protonvpnservice",
        "protonvpn.wireguardservice",
        "mullvad-daemon",
        "warp-svc",
        "zerotier-one",
        "zerotier-one_x64",
        "zerotier-one_arm64",
        "vpnagent",
        "pangps",
        "fortisslvpn",
        "softethervpn",
        "vpnserver",
        "vpnbridge"
    };

    // Soft markers for executables whose name suggests VPN tooling but isn't a verified tunnel daemon.
    private static readonly string[] UncertainVpnMarkers = ["vpn", "tunnel", "wireguard", "wintun", "tailscale", "openvpn"];

    private static readonly string[] BrowserMarkers = ["chrome", "msedge", "firefox", "brave", "opera", "vivaldi", "arc", "zen"];
    private static readonly string[] MediaMarkers = ["vlc", "spotify", "mpv", "netflix", "plex", "twitch", "obs64", "obs32"];
    private static readonly string[] CommsMarkers = ["discord", "teams", "ms-teams", "slack", "zoom", "telegram", "signal", "thunderbird", "outlook"];
    private static readonly string[] DevMarkers = ["code", "devenv", "rider", "dotnet", "node", "python", "git", "curl", "winget", "cargo", "rustc", "wsl"];
    private static readonly string[] SyncMarkers = ["onedrive", "dropbox", "googledrivefs", "nextcloud", "syncthing", "icloud"];

    private readonly ConcurrentDictionary<int, CachedProcessEntry> pidCache = new();
    private readonly ConcurrentDictionary<string, AppIdentityInfo> pathCache = new(StringComparer.OrdinalIgnoreCase);

    private long accessDeniedCount;
    private long exitedOrUnresolvedCount;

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

    public int PidCacheCount => pidCache.Count;
    public int PathCacheCount => pathCache.Count;
    public long AccessDeniedCount => Interlocked.Read(ref accessDeniedCount);
    public long ExitedOrUnresolvedCount => Interlocked.Read(ref exitedOrUnresolvedCount);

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

    public static (bool IsVpnProcess, bool IsVpnUncertain) ClassifyVpnExecutable(string executableName)
    {
        var baseName = Path.GetFileNameWithoutExtension(executableName);
        if (string.IsNullOrWhiteSpace(baseName)) return (false, false);

        if (ExactVpnDaemons.Contains(baseName))
        {
            return (true, false);
        }

        // Known GUI/helper binaries are clearly not tunnel daemons.
        if (baseName.EndsWith("-ui", StringComparison.OrdinalIgnoreCase) ||
            baseName.EndsWith("-installer", StringComparison.OrdinalIgnoreCase) ||
            baseName.Equals("tailscale-ipn", StringComparison.OrdinalIgnoreCase) ||
            baseName.Equals("openvpn-gui", StringComparison.OrdinalIgnoreCase))
        {
            return (false, false);
        }

        foreach (var marker in UncertainVpnMarkers)
        {
            if (baseName.Contains(marker, StringComparison.OrdinalIgnoreCase))
            {
                return (false, true);
            }
        }

        return (false, false);
    }

    public static bool IsVpnExecutable(string executableName) => ClassifyVpnExecutable(executableName).IsVpnProcess;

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
        var nowMs = Environment.TickCount64;
        if (pidCache.Count > 64)
        {
            foreach (var kvp in pidCache)
            {
                if (nowMs - kvp.Value.LastVerifiedTickMs > PidCacheTtlMs)
                {
                    pidCache.TryRemove(kvp.Key, out _);
                }
            }
        }

        if (pidCache.Count > MaxPidCacheEntries)
        {
            foreach (var old in pidCache.OrderBy(k => k.Value.LastVerifiedTickMs).Take(pidCache.Count - MaxPidCacheEntries / 2))
            {
                pidCache.TryRemove(old.Key, out _);
            }
        }

        if (pathCache.Count > MaxPathCacheEntries)
        {
            foreach (var key in pathCache.Keys.Take(pathCache.Count - MaxPathCacheEntries / 2))
            {
                pathCache.TryRemove(key, out _);
            }
        }
    }

    private AppIdentityInfo ResolveWindows(int pid)
    {
        var handle = NativeOpenProcess(ProcessQueryLimitedInformation, false, (uint)pid);
        if (handle == IntPtr.Zero)
        {
            var err = Marshal.GetLastWin32Error();
            if (err == 5) Interlocked.Increment(ref accessDeniedCount);
            else Interlocked.Increment(ref exitedOrUnresolvedCount);

            // Safety guarantee: NEVER fall back to a stale cached identity when OpenProcess fails.
            // A different/protected process may have reused the PID.
            pidCache.TryRemove(pid, out _);
            return UnidentifiedIdentity;
        }

        try
        {
            var startTicks = TryGetProcessStartTicksWindows(handle);
            var nowMs = Environment.TickCount64;

            if (startTicks != 0 &&
                pidCache.TryGetValue(pid, out var cached) &&
                cached.StartTimeTicks == startTicks)
            {
                pidCache[pid] = cached with { LastVerifiedTickMs = nowMs };
                return cached.Identity;
            }

            // If start time is unavailable (or changed), do NOT reuse a cached PID entry.
            var exePath = TryGetProcessImagePathWindows(handle);
            var pkgFamily = TryGetPackageFamilyNameWindows(handle);
            if (string.IsNullOrWhiteSpace(exePath) && string.IsNullOrWhiteSpace(pkgFamily))
            {
                Interlocked.Increment(ref exitedOrUnresolvedCount);
                return UnidentifiedIdentity;
            }

            var identity = BuildIdentityFromLocalMetadata(exePath, pkgFamily);
            if (startTicks != 0)
            {
                if (pidCache.Count >= MaxPidCacheEntries) PruneExitedProcesses();
                pidCache[pid] = new CachedProcessEntry(startTicks, nowMs, identity);
            }
            return identity;
        }
        finally
        {
            _ = NativeCloseHandle(handle);
        }
    }

    private AppIdentityInfo ResolveManagedFallback(int pid)
    {
        try
        {
            using var proc = Process.GetProcessById(pid);
            long startTicks = 0;
            try { startTicks = proc.StartTime.ToUniversalTime().Ticks; } catch { }
            var nowMs = Environment.TickCount64;

            if (startTicks != 0 &&
                pidCache.TryGetValue(pid, out var cached) &&
                cached.StartTimeTicks == startTicks)
            {
                pidCache[pid] = cached with { LastVerifiedTickMs = nowMs };
                return cached.Identity;
            }

            string? exePath = null;
            try { exePath = proc.MainModule?.FileName; } catch { }
            var fallbackName = proc.ProcessName;
            var (isVpn, isVpnUncertain) = ClassifyVpnExecutable(fallbackName);
            var identity = !string.IsNullOrWhiteSpace(exePath)
                ? BuildIdentityFromLocalMetadata(exePath, null)
                : new AppIdentityInfo(
                    ComputeStableAppKey(null, null, fallbackName),
                    NormalizeDisplayName(fallbackName),
                    fallbackName,
                    Category: ClassifyCategory(fallbackName, isSystem: false, isVpn),
                    IsVpnProcess: isVpn,
                    IsVpnUncertain: isVpnUncertain);

            if (startTicks != 0)
            {
                if (pidCache.Count >= MaxPidCacheEntries) PruneExitedProcesses();
                pidCache[pid] = new CachedProcessEntry(startTicks, nowMs, identity);
            }
            return identity;
        }
        catch
        {
            Interlocked.Increment(ref exitedOrUnresolvedCount);
            pidCache.TryRemove(pid, out _);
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
        var (isVpn, isVpnUncertain) = ClassifyVpnExecutable(exeName);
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
            IsUnidentified: false,
            IsHidden: false,
            IsVpnUncertain: isVpnUncertain);

        if (!string.IsNullOrEmpty(cacheKey))
        {
            if (pathCache.Count >= MaxPathCacheEntries) PruneExitedProcesses();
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
        }
        catch (DllNotFoundException)
        {
        }
        return null;
    }

    private sealed record CachedProcessEntry(long StartTimeTicks, long LastVerifiedTickMs, AppIdentityInfo Identity);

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
