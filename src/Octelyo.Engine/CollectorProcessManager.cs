using System.Diagnostics;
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
        var psi = new ProcessStartInfo
        {
            FileName = exePath,
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden
        };
        psi.ArgumentList.Add("--interval");
        psi.ArgumentList.Add(Math.Clamp(intervalSeconds, 5, 3600).ToString(System.Globalization.CultureInfo.InvariantCulture));
        psi.ArgumentList.Add("--data-dir");
        psi.ArgumentList.Add(paths.DataDirectory);

        try
        {
            var proc = Process.Start(psi);
            if (proc is null) return false;
            proc.Dispose(); // Detached lifetime: closing the GUI never kills the collector.
        }
        catch
        {
            return false;
        }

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
