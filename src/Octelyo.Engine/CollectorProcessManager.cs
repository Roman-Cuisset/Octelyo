using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text.Json;
using Octelyo.Abstractions;

namespace Octelyo.Engine;

/// <summary>
/// Manages lifecycle and IPC communication with the independent <c>octelyo-collector</c> process.
/// Guarantees single-instance reuse across GUI close/reopen without spawning duplicate collectors.
/// </summary>
public sealed class CollectorProcessManager : IAsyncDisposable
{
    private readonly IPlatformPaths paths;
    private readonly LocalIpcClient ipcClient;

    public CollectorProcessManager(IPlatformPaths paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        this.paths = paths;
        ipcClient = new LocalIpcClient(paths.IpcEndpointName);
    }

    public static string? FindCollectorExecutable()
    {
        var exeName = OperatingSystem.IsWindows() ? "octelyo-collector.exe" : "octelyo-collector";
        var baseDir = AppContext.BaseDirectory;

        // 1. Sibling binary (installed / published layout)
        var sibling = Path.Combine(baseDir, exeName);
        if (File.Exists(sibling)) return sibling;

        // 2. Repository dev/test build output fallback
        var candidates = new[]
        {
            Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "..", "Octelyo.Collector", "bin", "Release", "net10.0", exeName)),
            Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "..", "Octelyo.Collector", "bin", "Debug", "net10.0", exeName))
        };
        return candidates.FirstOrDefault(File.Exists);
    }

    public async Task<bool> IsRunningAsync(CancellationToken ct = default) =>
        await ipcClient.PingAsync(ct).ConfigureAwait(false);

    public async Task<CollectorIpcSnapshot?> GetStatusAsync(CancellationToken ct = default)
    {
        var response = await ipcClient.SendAsync(new IpcRequest(IpcProtocol.CmdStatus), ct).ConfigureAwait(false);
        if (!response.Ok || string.IsNullOrWhiteSpace(response.PayloadJson))
            return null;

        try
        {
            return JsonSerializer.Deserialize<CollectorIpcSnapshot>(response.PayloadJson, IpcProtocol.JsonOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public async Task<IReadOnlyList<LiveRateSnapshot>?> GetLiveRatesAsync(CancellationToken ct = default)
    {
        var response = await ipcClient.SendAsync(new IpcRequest(IpcProtocol.CmdGetRates), ct).ConfigureAwait(false);
        if (!response.Ok || string.IsNullOrWhiteSpace(response.PayloadJson))
            return null;

        try
        {
            return JsonSerializer.Deserialize<LiveRateSnapshot[]>(response.PayloadJson, IpcProtocol.JsonOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public async Task<WidgetIpcSnapshot?> GetWidgetStateAsync(CancellationToken ct = default)
    {
        var response = await ipcClient.SendAsync(new IpcRequest(IpcProtocol.CmdGetWidgetState), ct).ConfigureAwait(false);
        if (!response.Ok || string.IsNullOrWhiteSpace(response.PayloadJson))
            return null;

        try
        {
            return JsonSerializer.Deserialize<WidgetIpcSnapshot>(response.PayloadJson, IpcProtocol.JsonOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public Task<bool> EnsureStartedAsync(int intervalSeconds = 60, CancellationToken ct = default) =>
        EnsureStartedAsync(intervalSeconds, skipRunningCheck: false, ct);

    public async Task<bool> EnsureStartedAsync(int intervalSeconds, bool skipRunningCheck, CancellationToken ct = default)
    {
        // Always reconnect to an already-running collector instead of starting a second instance.
        if (!skipRunningCheck && await IsRunningAsync(ct).ConfigureAwait(false))
        {
            await ipcClient.SendAsync(new IpcRequest(IpcProtocol.CmdResume), ct).ConfigureAwait(false);
            return true;
        }

        var exePath = FindCollectorExecutable();
        if (exePath is null) return false;

        Directory.CreateDirectory(paths.DataDirectory);
        var clampedInterval = Math.Clamp(intervalSeconds, 5, 3600);
        if (!TryStartDetached(exePath, clampedInterval, paths.DataDirectory))
            return false;

        // Wait briefly for the IPC named pipe / socket to accept connections.
        var deadline = DateTimeOffset.UtcNow.AddSeconds(4);
        while (DateTimeOffset.UtcNow < deadline && !ct.IsCancellationRequested)
        {
            if (await IsRunningAsync(ct).ConfigureAwait(false))
                return true;
            await Task.Delay(120, ct).ConfigureAwait(false);
        }
        return false;
    }

    private static bool TryStartDetached(string exePath, int intervalSeconds, string dataDirectory)
    {
        var intervalText = intervalSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (OperatingSystem.IsWindows())
        {
            if (TryStartDetachedWindows(exePath, intervalText, dataDirectory))
                return true;
        }

        var psi = new ProcessStartInfo
        {
            FileName = exePath,
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden
        };
        psi.ArgumentList.Add("--interval");
        psi.ArgumentList.Add(intervalText);
        psi.ArgumentList.Add("--data-dir");
        psi.ArgumentList.Add(dataDirectory);

        try
        {
            var proc = Process.Start(psi);
            if (proc is null) return false;
            proc.Dispose(); // Detached lifetime: closing the GUI never kills the collector.
            return true;
        }
        catch
        {
            return false;
        }
    }

    private const uint CreateNewProcessGroup = 0x00000200;
    private const uint CreateBreakawayFromJob = 0x01000000;
    private const uint CreateNoWindow = 0x08000000;
    private const uint StartfUseShowWindow = 0x00000001;
    private const ushort SwHide = 0;
    private const int ErrorAccessDenied = 5;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct StartupInfo
    {
        public uint Cb;
        public IntPtr LpReserved;
        public IntPtr LpDesktop;
        public IntPtr LpTitle;
        public uint DwX;
        public uint DwY;
        public uint DwXSize;
        public uint DwYSize;
        public uint DwXCountChars;
        public uint DwYCountChars;
        public uint DwFillAttribute;
        public uint DwFlags;
        public ushort WShowWindow;
        public ushort CbReserved2;
        public IntPtr LpReserved2;
        public IntPtr HStdInput;
        public IntPtr HStdOutput;
        public IntPtr HStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInformation
    {
        public IntPtr HProcess;
        public IntPtr HThread;
        public uint DwProcessId;
        public uint DwThreadId;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateProcessW(
        string? lpApplicationName,
        [In, Out] char[] lpCommandLine,
        IntPtr lpProcessAttributes,
        IntPtr lpThreadAttributes,
        [MarshalAs(UnmanagedType.Bool)] bool bInheritHandles,
        uint dwCreationFlags,
        IntPtr lpEnvironment,
        string? lpCurrentDirectory,
        ref StartupInfo lpStartupInfo,
        out ProcessInformation lpProcessInformation);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr hObject);

    [SupportedOSPlatform("windows")]
    private static bool TryStartDetachedWindows(string exePath, string intervalText, string dataDirectory)
    {
        // Escape trailing backslash inside quotes so CreateProcessW parses paths cleanly.
        var safeDir = dataDirectory.EndsWith('\\') ? dataDirectory + "\\" : dataDirectory;
        var cmdText = $"\"{exePath}\" --interval {intervalText} --data-dir \"{safeDir}\"";

        var si = new StartupInfo
        {
            Cb = (uint)Marshal.SizeOf<StartupInfo>(),
            DwFlags = StartfUseShowWindow,
            WShowWindow = SwHide
        };

        // First attempt: break away from any parent Job Object (e.g., dev tools / shells with KILL_ON_JOB_CLOSE).
        var flags = CreateNoWindow | CreateNewProcessGroup | CreateBreakawayFromJob;
        var cmd = (cmdText + '\0').ToCharArray();
        if (CreateProcessW(exePath, cmd, IntPtr.Zero, IntPtr.Zero, bInheritHandles: false, flags, IntPtr.Zero, dataDirectory, ref si, out var pi))
        {
            CloseHandle(pi.HThread);
            CloseHandle(pi.HProcess);
            return true;
        }

        // If the parent Job Object denies breakaway (ERROR_ACCESS_DENIED), retry without breakaway
        // while still suppressing any console window and isolating the process group.
        if (Marshal.GetLastWin32Error() == ErrorAccessDenied)
        {
            flags = CreateNoWindow | CreateNewProcessGroup;
            cmd = (cmdText + '\0').ToCharArray();
            if (CreateProcessW(exePath, cmd, IntPtr.Zero, IntPtr.Zero, bInheritHandles: false, flags, IntPtr.Zero, dataDirectory, ref si, out pi))
            {
                CloseHandle(pi.HThread);
                CloseHandle(pi.HProcess);
                return true;
            }
        }

        return false;
    }

    public async Task<bool> SampleNowAsync(CancellationToken ct = default)
    {
        var resp = await ipcClient.SendAsync(new IpcRequest(IpcProtocol.CmdSampleNow), ct).ConfigureAwait(false);
        return resp.Ok;
    }

    public async Task<bool> PauseAsync(CancellationToken ct = default)
    {
        var resp = await ipcClient.SendAsync(new IpcRequest(IpcProtocol.CmdPause), ct).ConfigureAwait(false);
        return resp.Ok;
    }

    public async Task<bool> ResumeAsync(CancellationToken ct = default)
    {
        var resp = await ipcClient.SendAsync(new IpcRequest(IpcProtocol.CmdResume), ct).ConfigureAwait(false);
        return resp.Ok;
    }

    public async Task<bool> ReloadSettingsAsync(CancellationToken ct = default)
    {
        var resp = await ipcClient.SendAsync(new IpcRequest(IpcProtocol.CmdReloadSettings), ct).ConfigureAwait(false);
        return resp.Ok;
    }

    public async Task<bool> ReloadBudgetsAsync(CancellationToken ct = default)
    {
        var resp = await ipcClient.SendAsync(new IpcRequest(IpcProtocol.CmdReloadBudgets), ct).ConfigureAwait(false);
        return resp.Ok;
    }

    public async Task<AppMonitoringStatusSnapshot?> GetAppMonitoringStatusAsync(CancellationToken ct = default)
    {
        var response = await ipcClient.SendAsync(new IpcRequest(IpcProtocol.CmdGetAppStatus), ct).ConfigureAwait(false);
        if (!response.Ok || string.IsNullOrWhiteSpace(response.PayloadJson))
            return null;

        try
        {
            return JsonSerializer.Deserialize<AppMonitoringStatusSnapshot>(response.PayloadJson, IpcProtocol.JsonOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public async Task<IReadOnlyList<AppLiveRateSnapshot>?> GetAppLiveRatesAsync(CancellationToken ct = default)
    {
        var response = await ipcClient.SendAsync(new IpcRequest(IpcProtocol.CmdGetAppRates), ct).ConfigureAwait(false);
        if (!response.Ok || string.IsNullOrWhiteSpace(response.PayloadJson))
            return null;

        try
        {
            return JsonSerializer.Deserialize<AppLiveRateSnapshot[]>(response.PayloadJson, IpcProtocol.JsonOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public async Task<bool> RequestShutdownAsync(CancellationToken ct = default)
    {
        var resp = await ipcClient.SendAsync(new IpcRequest(IpcProtocol.CmdShutdown), ct).ConfigureAwait(false);
        return resp.Ok;
    }

    public ValueTask DisposeAsync() => ipcClient.DisposeAsync();
}
