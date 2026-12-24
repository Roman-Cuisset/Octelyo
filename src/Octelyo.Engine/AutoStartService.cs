using Microsoft.Win32;

namespace Octelyo.Engine;

public sealed record AutoStartStatus(
    bool IsSupported,
    bool IsEnabled,
    string? RegisteredCommand,
    string Mechanism,
    string? Error = null);

/// <summary>
/// Manages per-user logon auto-start for the headless <c>octelyo-collector</c> process ONLY
/// (never launches the main GUI window automatically, never requires admin privileges,
/// and refuses activation when collection consent has not been granted).
/// </summary>
public static class AutoStartService
{
    public const string WindowsRunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    public const string WindowsRunValueName = "OctelyoCollector";

    public static bool IsSupported => OperatingSystem.IsWindows();

    public static string BuildCollectorCommand(string collectorExePath, string dataDirectory, int intervalSeconds = 60)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(collectorExePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        var clampedInterval = Math.Clamp(intervalSeconds, 5, 3600);
        return $"\"{Path.GetFullPath(collectorExePath)}\" --interval {clampedInterval} --data-dir \"{Path.GetFullPath(dataDirectory)}\"";
    }

    public static AutoStartStatus GetStatus()
    {
        if (!OperatingSystem.IsWindows())
        {
            return new AutoStartStatus(false, false, null, OperatingSystem.IsLinux() ? "systemd --user (M9)" : OperatingSystem.IsMacOS() ? "launchd (M11)" : "Unsupported");
        }

        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(WindowsRunKeyPath, writable: false);
            var value = key?.GetValue(WindowsRunValueName) as string;
            return new AutoStartStatus(
                IsSupported: true,
                IsEnabled: !string.IsNullOrWhiteSpace(value),
                RegisteredCommand: value,
                Mechanism: @"HKCU\Software\Microsoft\Windows\CurrentVersion\Run");
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            return new AutoStartStatus(true, false, null, @"HKCU\Software\Microsoft\Windows\CurrentVersion\Run", ex.Message);
        }
    }

    public static AutoStartStatus SetEnabled(
        bool enable,
        bool collectionConsentGranted,
        string? collectorExePath = null,
        string? dataDirectory = null,
        int intervalSeconds = 60)
    {
        if (!OperatingSystem.IsWindows())
        {
            return new AutoStartStatus(false, false, null, "Unsupported", "auto_start_not_implemented_on_platform");
        }

        if (enable && !collectionConsentGranted)
        {
            return new AutoStartStatus(true, false, null, @"HKCU\Software\Microsoft\Windows\CurrentVersion\Run", "consent_required");
        }

        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(WindowsRunKeyPath, writable: true)
                            ?? Registry.CurrentUser.CreateSubKey(WindowsRunKeyPath, writable: true);
            if (key is null)
            {
                return new AutoStartStatus(true, false, null, @"HKCU\Software\Microsoft\Windows\CurrentVersion\Run", "registry_key_unavailable");
            }

            if (!enable)
            {
                key.DeleteValue(WindowsRunValueName, throwOnMissingValue: false);
                return new AutoStartStatus(true, false, null, @"HKCU\Software\Microsoft\Windows\CurrentVersion\Run");
            }

            var exe = collectorExePath ?? CollectorProcessManager.FindCollectorExecutable();
            if (string.IsNullOrWhiteSpace(exe) || !File.Exists(exe))
            {
                return new AutoStartStatus(true, false, null, @"HKCU\Software\Microsoft\Windows\CurrentVersion\Run", "collector_executable_not_found");
            }

            var dir = dataDirectory ?? OctelyoPlatformPaths.ResolveDefaultDataDirectory();
            var cmd = BuildCollectorCommand(exe, dir, intervalSeconds);
            key.SetValue(WindowsRunValueName, cmd, RegistryValueKind.String);
            return new AutoStartStatus(true, true, cmd, @"HKCU\Software\Microsoft\Windows\CurrentVersion\Run");
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            return new AutoStartStatus(true, false, null, @"HKCU\Software\Microsoft\Windows\CurrentVersion\Run", ex.Message);
        }
    }

    public static void RemoveOnUninstall()
    {
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(WindowsRunKeyPath, writable: true);
            key?.DeleteValue(WindowsRunValueName, throwOnMissingValue: false);
        }
        catch { }
    }
}
