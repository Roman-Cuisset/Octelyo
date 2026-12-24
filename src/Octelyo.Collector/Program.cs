using System.Globalization;
using System.Text.Json;
using Octelyo.Abstractions;
using Octelyo.Engine;

var options = CollectorOptions.Parse(args);
if (options is null)
{
    Console.Error.WriteLine("Usage: octelyo-collector [--once | --status | --version] [--interval <seconds>] [--data-dir <path>]");
    return 2;
}

if (options.ShowVersion)
{
    Console.WriteLine($"Octelyo.Collector 0.1.0-alpha (engine: OctetLedger.Core {OctetLedgerEngineInfo.PinnedTag} @ {OctetLedgerEngineInfo.PinnedCommit[..7]})");
    return 0;
}

var paths = new OctelyoPlatformPaths(options.DataDirectory);
var monitor = new OctetLedgerNetworkMonitor();

if (options.ShowStatus)
{
    var exists = File.Exists(paths.DatabasePath);
    var status = new
    {
        product = "Octelyo.Collector",
        version = "0.1.0-alpha",
        engine = $"{OctetLedgerEngineInfo.PinnedTag} ({OctetLedgerEngineInfo.PinnedCommit})",
        dataDirectory = paths.DataDirectory,
        databasePath = paths.DatabasePath,
        databaseExists = exists,
        ipcEndpoint = paths.IpcEndpointName
    };
    Console.WriteLine(JsonSerializer.Serialize(status, new JsonSerializerOptions { WriteIndented = true }));
    return 0;
}

Directory.CreateDirectory(paths.DataDirectory);
using var instanceLock = TryAcquireCollectorLock(paths.CollectorLockPath);
if (instanceLock is null)
{
    Console.Error.WriteLine($"Another Octelyo collector already holds lock '{paths.CollectorLockPath}'.");
    return 3;
}

using var store = new OctetLedgerTrafficHistoryStore(paths.DatabasePath);
using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cts.Cancel();
};

if (options.Once)
{
    var sample = store.CollectCurrent(() => monitor.ReadInterfaces());
    Console.WriteLine($"Collected {sample.ObservedActiveInterfaces} active interface(s); baselines={sample.BaselinesCreated}; db={paths.DatabasePath}");
    return 0;
}

Console.WriteLine($"Octelyo.Collector 0.1.0-alpha started (interval={options.IntervalSeconds}s, db={paths.DatabasePath}). Press Ctrl+C to stop.");
try
{
    while (!cts.IsCancellationRequested)
    {
        var sample = store.CollectCurrent(() => monitor.ReadInterfaces());
        Console.WriteLine($"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss} observed={sample.ObservedActiveInterfaces} baselines={sample.BaselinesCreated}");
        await Task.Delay(TimeSpan.FromSeconds(options.IntervalSeconds), cts.Token);
    }
}
catch (OperationCanceledException)
{
    // Graceful shutdown.
}
return 0;

static FileStream? TryAcquireCollectorLock(string lockPath)
{
    try
    {
        return new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
    }
    catch (IOException)
    {
        return null;
    }
}

internal sealed record CollectorOptions(
    bool Once,
    bool ShowStatus,
    bool ShowVersion,
    int IntervalSeconds,
    string? DataDirectory)
{
    public static CollectorOptions? Parse(string[] args)
    {
        var once = false;
        var status = false;
        var version = false;
        var interval = 60;
        string? dataDir = null;

        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--once": once = true; break;
                case "--status": status = true; break;
                case "--version": version = true; break;
                case "--interval" when i + 1 < args.Length &&
                                       int.TryParse(args[++i], NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) &&
                                       parsed is >= 1 and <= 3600:
                    interval = parsed;
                    break;
                case "--data-dir" when i + 1 < args.Length && !string.IsNullOrWhiteSpace(args[i + 1]):
                    dataDir = args[++i];
                    break;
                default:
                    return null;
            }
        }

        return new CollectorOptions(once, status, version, interval, dataDir);
    }
}
