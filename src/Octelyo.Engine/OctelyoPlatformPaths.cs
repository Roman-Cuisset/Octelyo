using System.Security.Cryptography;
using System.Text;
using Octelyo.Abstractions;

namespace Octelyo.Engine;

/// <summary>
/// Provides isolated, per-user storage paths for Octelyo across Windows, Linux, and macOS.
/// Deliberately never shares directories, databases, locks, or IPC endpoints with OctetLedger.
/// </summary>
public sealed class OctelyoPlatformPaths : IPlatformPaths
{
    public const string DefaultProductName = "Octelyo";
    public const string DatabaseFileName = "octelyo.db";
    public const string AppsDatabaseFileName = "octelyo-apps.db";
    public const string BudgetsDatabaseFileName = "octelyo-budgets.db";
    public const string SettingsFileName = "settings.json";
    public const string CollectorLogFileName = "collector.log";
    public const string CollectorLockFileName = "collector.lock";
    public const string BackupsDirectoryName = "backups";
    public const string RestoreJournalFileName = "restore-journal.json";

    public OctelyoPlatformPaths(string? dataDirectoryOverride = null)
    {
        DataDirectory = !string.IsNullOrWhiteSpace(dataDirectoryOverride)
            ? Path.GetFullPath(dataDirectoryOverride)
            : ResolveDefaultDataDirectory();

        ScopeHash = ComputeScopeHash(DataDirectory);
        IpcEndpointName = OperatingSystem.IsWindows()
            ? $@"\\.\pipe\octelyo-ipc-{ScopeHash}"
            : Path.Combine(ResolveUnixRuntimeDirectory(), $"octelyo-{ScopeHash}.sock");
    }

    public string ScopeHash { get; }
    public string ProductName => DefaultProductName;
    public string DataDirectory { get; }
    public string DatabasePath => Path.Combine(DataDirectory, DatabaseFileName);
    public string AppsDatabasePath => Path.Combine(DataDirectory, AppsDatabaseFileName);
    public string BudgetsDatabasePath => Path.Combine(DataDirectory, BudgetsDatabaseFileName);
    public string SettingsPath => Path.Combine(DataDirectory, SettingsFileName);
    public string CollectorLogPath => Path.Combine(DataDirectory, CollectorLogFileName);
    public string CollectorLockPath => Path.Combine(DataDirectory, CollectorLockFileName);
    public string BackupsDirectory => Path.Combine(DataDirectory, BackupsDirectoryName);
    public string RestoreJournalPath => Path.Combine(DataDirectory, RestoreJournalFileName);
    public string IpcEndpointName { get; }

    public static string ResolveDefaultDataDirectory()
    {
        if (OperatingSystem.IsWindows())
        {
            var localAppData = Environment.GetEnvironmentVariable("LOCALAPPDATA");
            var root = !string.IsNullOrWhiteSpace(localAppData)
                ? localAppData
                : Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            return Path.Combine(root, DefaultProductName);
        }

        if (OperatingSystem.IsMacOS())
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return Path.Combine(home, "Library", "Application Support", DefaultProductName);
        }

        // Linux / FreeBSD (XDG Base Directory Specification)
        var xdgDataHome = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
        if (!string.IsNullOrWhiteSpace(xdgDataHome))
        {
            return Path.Combine(xdgDataHome, DefaultProductName);
        }

        var unixHome = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return Path.Combine(unixHome, ".local", "share", DefaultProductName);
    }

    private static string ResolveUnixRuntimeDirectory()
    {
        var xdgRuntime = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
        return !string.IsNullOrWhiteSpace(xdgRuntime) ? xdgRuntime : Path.GetTempPath();
    }

    private static string ComputeScopeHash(string dataDirectory)
    {
        var normalized = OperatingSystem.IsWindows()
            ? Path.GetFullPath(dataDirectory).ToUpperInvariant()
            : Path.GetFullPath(dataDirectory);
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(normalized));
        return Convert.ToHexString(bytes)[..16].ToLowerInvariant();
    }
}
