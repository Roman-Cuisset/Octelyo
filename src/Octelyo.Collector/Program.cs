using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Octelyo.Abstractions;
using Octelyo.Engine;

var options = CollectorOptions.Parse(args);
if (options is null)
{
    Console.Error.WriteLine("Usage: octelyo-collector [--once | --status | --version] [--paused] [--interval <seconds>] [--data-dir <path>]");
    return 2;
}

var appVersion = OctetLedgerEngineInfo.ProductVersion;

if (options.ShowVersion)
{
    Console.WriteLine($"Octelyo.Collector {appVersion} (engine: OctetLedger.Core {OctetLedgerEngineInfo.PinnedTag} @ {OctetLedgerEngineInfo.PinnedCommit[..7]})");
    return 0;
}

var paths = new OctelyoPlatformPaths(options.DataDirectory);
var monitor = new OctetLedgerNetworkMonitor();
var settingsStore = new OctelyoSettingsStore(paths.SettingsPath);

if (options.ShowStatus)
{
    var manager = new CollectorProcessManager(paths);
    var live = await manager.GetStatusAsync();
    if (live is not null)
    {
        Console.WriteLine(JsonSerializer.Serialize(live, new JsonSerializerOptions { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase }));
        return 0;
    }

    var exists = File.Exists(paths.DatabasePath);
    var status = new
    {
        product = "Octelyo.Collector",
        version = appVersion,
        state = "Stopped",
        engine = $"{OctetLedgerEngineInfo.PinnedTag} ({OctetLedgerEngineInfo.PinnedCommit})",
        dataDirectory = paths.DataDirectory,
        databasePath = paths.DatabasePath,
        databaseExists = exists,
        databaseBytes = exists ? new FileInfo(paths.DatabasePath).Length : 0L,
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

using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cts.Cancel();
};
AppDomain.CurrentDomain.ProcessExit += (_, _) =>
{
    try { cts.Cancel(); }
    catch (ObjectDisposedException) { }
};

var logger = new BoundedLog(paths.CollectorLogPath);

if (options.Once)
{
    try
    {
        using var onceStore = new OctetLedgerTrafficHistoryStore(paths.DatabasePath);
        var sample = onceStore.CollectCurrent(() => monitor.ReadInterfaces());
        Console.WriteLine($"Collected {sample.ObservedActiveInterfaces} active interface(s); baselines={sample.BaselinesCreated}; db={paths.DatabasePath}");
        logger.Write($"once observed={sample.ObservedActiveInterfaces} baselines={sample.BaselinesCreated}");
        return 0;
    }
    catch (Exception ex) when (ex is SqliteException or InvalidDataException or IOException or UnauthorizedAccessException)
    {
        logger.Write($"once error: {ex.Message}");
        Console.Error.WriteLine($"Collection failed (existing database was NOT deleted): {ex.Message}");
        return 4;
    }
}

var runtime = new CollectorRuntime(paths, settingsStore, monitor, logger, appVersion, options.IntervalSeconds, options.StartPaused);
await using var ipcServer = new LocalIpcServer(paths.IpcEndpointName, (req, ct) => runtime.HandleIpcAsync(req, cts, ct));
ipcServer.Start();

logger.Write($"started version={appVersion} interval={options.IntervalSeconds}s pid={Environment.ProcessId}");
Console.WriteLine($"Octelyo.Collector {appVersion} started (interval={options.IntervalSeconds}s, pid={Environment.ProcessId}, db={paths.DatabasePath}). Press Ctrl+C to stop.");

try
{
    await runtime.RunLoopAsync(cts.Token);
}
catch (OperationCanceledException)
{
    // Graceful shutdown.
}
finally
{
    runtime.Dispose();
    logger.Write("stopped");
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

internal sealed class CollectorRuntime : IDisposable
{
    private readonly IPlatformPaths paths;
    private readonly ISettingsStore settingsStore;
    private readonly INetworkMonitor monitor;
    private readonly BoundedLog logger;
    private readonly string version;
    private readonly LiveTrafficRateService rateService = new();
    private readonly Lock sync = new();

    private OctetLedgerTrafficHistoryStore? store;
    private AppTrafficHistoryStore? appsStore;
    private BudgetStore? budgetStore;
    private IAppTrafficCollector? appCollector;
    private readonly INotificationService notificationService = PlatformNotificationServiceFactory.Create();
    private AppSettings cachedSettings;
    private int intervalSeconds;
    private bool isPaused;
    private int consecutiveErrors;
    private string? lastError;
    private DateTimeOffset? lastSuccessUtc;
    private DateTimeOffset? lastAppFlushUtc;
    private DateTime? lastRetentionDayLocal;
    private DateTime? lastAppRetentionDayLocal;
    private IReadOnlyList<LiveRateSnapshot> lastLiveRates = [];
    private DateTimeOffset lastRateSampleUtc = DateTimeOffset.MinValue;
    private bool appStartAttemptedThisEnable;

    public CollectorRuntime(
        IPlatformPaths paths,
        ISettingsStore settingsStore,
        INetworkMonitor monitor,
        BoundedLog logger,
        string version,
        int intervalSeconds,
        bool startPaused)
    {
        this.paths = paths;
        this.settingsStore = settingsStore;
        this.monitor = monitor;
        this.logger = logger;
        this.version = version;
        this.intervalSeconds = Math.Clamp(intervalSeconds, 5, 3600);
        isPaused = startPaused;
        cachedSettings = SafeLoadSettings();
    }

    public async Task RunLoopAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            if (ShouldCollect())
            {
                SyncAppMonitoringStateLocked();
                CollectOnceSafe();
                FlushAppTrafficSafe();
                EvaluateBudgetsSafe();
                RunRetentionIfDue();
            }

            int delaySec;
            lock (sync) delaySec = intervalSeconds;
            await Task.Delay(TimeSpan.FromSeconds(delaySec), token);
        }
    }

    public Task<IpcResponse> HandleIpcAsync(IpcRequest request, CancellationTokenSource shutdownCts, CancellationToken ct)
    {
        _ = ct;
        try
        {
            switch (request.Command)
            {
                case IpcProtocol.CmdPing:
                    return Task.FromResult(new IpcResponse(true, "{\"pong\":true}", ProtocolVersion: IpcProtocol.CurrentVersion));

                case IpcProtocol.CmdStatus:
                    var snap = BuildStatusSnapshot();
                    return Task.FromResult(new IpcResponse(true, JsonSerializer.Serialize(snap, IpcProtocol.JsonOptions), ProtocolVersion: IpcProtocol.CurrentVersion));

                case IpcProtocol.CmdSampleNow:
                    if (ShouldCollect(ignorePausedOnce: true))
                    {
                        CollectOnceSafe();
                    }
                    var afterSample = BuildStatusSnapshot();
                    return Task.FromResult(new IpcResponse(true, JsonSerializer.Serialize(afterSample, IpcProtocol.JsonOptions), ProtocolVersion: IpcProtocol.CurrentVersion));

                case IpcProtocol.CmdPause:
                    lock (sync)
                    {
                        isPaused = true;
                        StopAppMonitoringLocked(flushRemaining: true);
                    }
                    logger.Write("paused via IPC");
                    return Task.FromResult(new IpcResponse(true, JsonSerializer.Serialize(BuildStatusSnapshot(), IpcProtocol.JsonOptions), ProtocolVersion: IpcProtocol.CurrentVersion));

                case IpcProtocol.CmdResume:
                    lock (sync)
                    {
                        var prevPerApp = cachedSettings.PerAppMonitoringEnabled;
                        cachedSettings = SafeLoadSettings();
                        isPaused = false;
                        intervalSeconds = Math.Clamp(cachedSettings.CollectorIntervalSeconds, 5, 3600);
                        if (cachedSettings.PerAppMonitoringEnabled != prevPerApp)
                        {
                            appStartAttemptedThisEnable = false;
                        }
                        SyncAppMonitoringStateLocked();
                    }
                    logger.Write("resumed via IPC");
                    return Task.FromResult(new IpcResponse(true, JsonSerializer.Serialize(BuildStatusSnapshot(), IpcProtocol.JsonOptions), ProtocolVersion: IpcProtocol.CurrentVersion));

                case IpcProtocol.CmdReloadSettings:
                    lock (sync)
                    {
                        var prevPerApp = cachedSettings.PerAppMonitoringEnabled;
                        cachedSettings = SafeLoadSettings();
                        intervalSeconds = Math.Clamp(cachedSettings.CollectorIntervalSeconds, 5, 3600);
                        if (!cachedSettings.CollectionConsentGranted)
                        {
                            isPaused = true;
                        }
                        if (cachedSettings.PerAppMonitoringEnabled != prevPerApp)
                        {
                            appStartAttemptedThisEnable = false;
                        }
                        SyncAppMonitoringStateLocked();
                    }
                    return Task.FromResult(new IpcResponse(true, JsonSerializer.Serialize(BuildStatusSnapshot(), IpcProtocol.JsonOptions), ProtocolVersion: IpcProtocol.CurrentVersion));

                case IpcProtocol.CmdGetAppStatus:
                    return Task.FromResult(new IpcResponse(true, JsonSerializer.Serialize(BuildAppStatusSnapshot(), IpcProtocol.JsonOptions), ProtocolVersion: IpcProtocol.CurrentVersion));

                case IpcProtocol.CmdGetAppRates:
                    var appRates = ReadOnDemandAppRates();
                    return Task.FromResult(new IpcResponse(true, JsonSerializer.Serialize(appRates, IpcProtocol.JsonOptions), ProtocolVersion: IpcProtocol.CurrentVersion));

                case IpcProtocol.CmdReloadBudgets:
                    lock (sync)
                    {
                        cachedSettings = SafeLoadSettings();
                        try { budgetStore?.Dispose(); } catch { }
                        budgetStore = null;
                    }
                    if (ShouldCollect())
                    {
                        EvaluateBudgetsSafe();
                    }
                    return Task.FromResult(new IpcResponse(true, "{\"reloaded\":true}", ProtocolVersion: IpcProtocol.CurrentVersion));

                case IpcProtocol.CmdGetInterfaces:
                    var ifaces = monitor.ReadInterfaces(includeFilterDuplicates: false);
                    var described = OctetLedgerNetworkMonitor.DescribeInterfaces(
                        ifaces,
                        cachedSettings.ManualInterfaceSelection,
                        cachedSettings.SelectedInterfaceIds,
                        cachedSettings.PreferredInterfaceId);
                    return Task.FromResult(new IpcResponse(true, JsonSerializer.Serialize(described, IpcProtocol.JsonOptions), ProtocolVersion: IpcProtocol.CurrentVersion));

                case IpcProtocol.CmdGetRates:
                    var liveRates = ComputeOnDemandRates();
                    return Task.FromResult(new IpcResponse(true, JsonSerializer.Serialize(liveRates, IpcProtocol.JsonOptions), ProtocolVersion: IpcProtocol.CurrentVersion));

                case IpcProtocol.CmdShutdown:
                    logger.Write("shutdown requested via IPC");
                    _ = Task.Run(async () =>
                    {
                        await Task.Delay(80, CancellationToken.None);
                        try { await shutdownCts.CancelAsync(); }
                        catch (ObjectDisposedException) { }
                    }, CancellationToken.None);
                    return Task.FromResult(new IpcResponse(true, "{\"shuttingDown\":true}", ProtocolVersion: IpcProtocol.CurrentVersion));

                default:
                    return Task.FromResult(new IpcResponse(false, Error: "Unsupported command.", ProtocolVersion: IpcProtocol.CurrentVersion));
            }
        }
        catch (Exception ex)
        {
            logger.Write($"ipc error ({request.Command}): {ex.Message}");
            return Task.FromResult(new IpcResponse(false, Error: ex.Message, ProtocolVersion: IpcProtocol.CurrentVersion));
        }
    }

    private bool ShouldCollect(bool ignorePausedOnce = false)
    {
        lock (sync)
        {
            if (ignorePausedOnce) return true;
            return !isPaused;
        }
    }

    private IReadOnlyList<LiveRateSnapshot> ComputeOnDemandRates()
    {
        // Only sample NIC counters for live rate display when a client actively requests it.
        var now = DateTimeOffset.UtcNow;
        lock (sync)
        {
            if ((now - lastRateSampleUtc).TotalMilliseconds < 250 && lastLiveRates.Count > 0)
            {
                return lastLiveRates;
            }
        }

        try
        {
            var interfaces = monitor.ReadInterfaces(includeFilterDuplicates: false);
            var rates = rateService.Update(interfaces, now);
            lock (sync)
            {
                lastLiveRates = rates;
                lastRateSampleUtc = now;
            }
            return rates;
        }
        catch (Exception ex)
        {
            logger.Write($"rate error: {ex.Message}");
            return [];
        }
    }

    private void CollectOnceSafe()
    {
        lock (sync)
        {
            try
            {
                var currentStore = EnsureStoreLocked();
                var sample = currentStore.CollectCurrent(() => monitor.ReadInterfaces(includeFilterDuplicates: false));
                lastSuccessUtc = sample.CapturedAtUtc;
                consecutiveErrors = 0;
                lastError = null;
            }
            catch (Exception ex) when (ex is SqliteException or InvalidDataException or IOException or UnauthorizedAccessException)
            {
                consecutiveErrors++;
                lastError = ex.Message;
                logger.Write($"collect error #{consecutiveErrors}: {ex.Message}");
                // Never delete or reset a corrupted database automatically.
                try
                {
                    store?.Dispose();
                }
                catch { }
                store = null;
            }
        }
    }

    private void SyncAppMonitoringStateLocked()
    {
        var shouldRun = !isPaused && cachedSettings.PerAppMonitoringEnabled;
        if (!shouldRun)
        {
            StopAppMonitoringLocked(flushRemaining: true);
            return;
        }

        if (appCollector is { IsRunning: true })
        {
            return;
        }

        if (appStartAttemptedThisEnable)
        {
            return;
        }

        appStartAttemptedThisEnable = true;
        if (appCollector is null)
        {
            var scopeHash = paths is OctelyoPlatformPaths p ? p.ScopeHash : paths.DataDirectory.GetHashCode(StringComparison.Ordinal).ToString("x8", CultureInfo.InvariantCulture);
            // Collector holds exclusive collector.lock for this data directory, so replacing a stale
            // crashed session bearing the exact directory-scoped name is safe and cannot affect other instances.
            appCollector = PlatformAppTrafficCollectorFactory.Create(scopeHash, excludeLoopback: true, allowReplaceExistingSession: true);
        }

        var started = appCollector.StartCapture();
        logger.Write(started
            ? $"per-app monitoring started backend={appCollector.BackendName}"
            : $"per-app monitoring unavailable state={appCollector.State} code={appCollector.NativeErrorCode} detail={appCollector.LastError}");
    }

    private void StopAppMonitoringLocked(bool flushRemaining)
    {
        if (appCollector is null) return;
        if (flushRemaining && appCollector.IsRunning)
        {
            FlushAppTrafficLocked();
        }
        try
        {
            appCollector.StopCapture();
            if (!cachedSettings.PerAppMonitoringEnabled)
            {
                appCollector.Dispose();
                appCollector = null;
                appsStore?.Dispose();
                appsStore = null;
            }
        }
        catch (Exception ex)
        {
            logger.Write($"per-app stop warning: {ex.Message}");
        }
    }

    private void FlushAppTrafficSafe()
    {
        lock (sync)
        {
            FlushAppTrafficLocked();
        }
    }

    private void FlushAppTrafficLocked()
    {
        if (appCollector is null || !appCollector.IsRunning) return;
        AppFlushBatch? batch = null;
        try
        {
            var nowUtc = DateTimeOffset.UtcNow;
            batch = appCollector.DrainPendingBatch(nowUtc);
            if (batch.Buckets.Count == 0 && batch.Intervals.Count == 0) return;

            var appsDbPath = paths is OctelyoPlatformPaths p
                ? p.AppsDatabasePath
                : Path.Combine(paths.DataDirectory, OctelyoPlatformPaths.AppsDatabaseFileName);
            appsStore ??= new AppTrafficHistoryStore(appsDbPath);
            appsStore.SaveBatch(batch);
            appCollector.ConfirmBatchPersisted(batch.BatchId);
            lastAppFlushUtc = nowUtc;
        }
        catch (Exception ex) when (ex is SqliteException or InvalidDataException or IOException or UnauthorizedAccessException)
        {
            if (batch is { BatchId: > 0 })
            {
                // Preserve uncommitted buckets in memory so the next cycle retries without silent loss.
                appCollector.RequeueBatchAfterFailure(batch.BatchId);
            }
            logger.Write($"per-app flush error (batch retained for retry): {ex.Message}");
            try { appsStore?.Dispose(); } catch { }
            appsStore = null;
        }
    }

    private AppMonitoringStatusSnapshot BuildAppStatusSnapshot()
    {
        lock (sync)
        {
            if (!cachedSettings.PerAppMonitoringEnabled)
            {
                return new AppMonitoringStatusSnapshot(
                    Enabled: false,
                    AppMonitoringState.Disabled,
                    appCollector?.BackendName ?? (OperatingSystem.IsWindows() ? "Windows ETW" : "Platform backend"),
                    HasRequiredPrivileges: appCollector?.HasRequiredPrivileges ?? true,
                    NativeErrorCode: 0,
                    StatusDetail: null,
                    EventsProcessed: 0,
                    EventsLost: 0,
                    BuffersLost: 0,
                    TrackedApplications: 0,
                    LastFlushUtc: lastAppFlushUtc,
                    HasVpnProcessTraffic: false,
                    UnidentifiedBytesTotal: 0);
            }

            if (appCollector is null)
            {
                return new AppMonitoringStatusSnapshot(
                    Enabled: true,
                    AppMonitoringState.Disabled,
                    OperatingSystem.IsWindows() ? "Windows ETW" : "Platform backend",
                    HasRequiredPrivileges: true,
                    NativeErrorCode: 0,
                    StatusDetail: null,
                    0, 0, 0, 0,
                    lastAppFlushUtc,
                    false,
                    0);
            }

            return appCollector.GetStatusSnapshot(enabled: true, lastAppFlushUtc);
        }
    }

    private IReadOnlyList<AppLiveRateSnapshot> ReadOnDemandAppRates()
    {
        lock (sync)
        {
            if (appCollector is null || !appCollector.IsRunning) return [];
            return appCollector.GetCurrentRates(DateTimeOffset.UtcNow);
        }
    }

    private void RunRetentionIfDue()
    {
        var todayLocal = DateTime.Now.Date;
        lock (sync)
        {
            if (lastRetentionDayLocal != todayLocal && store is not null)
            {
                try
                {
                    var retentionDays = Math.Clamp(cachedSettings.RetentionRawDays, 2, 3660);
                    var summary = store.ApplyRetention(retentionDays, DateTimeOffset.UtcNow);
                    lastRetentionDayLocal = todayLocal;
                    if (summary.RawMinutesArchived > 0)
                    {
                        logger.Write($"retention archived={summary.RawMinutesArchived} minutes into {summary.DailyRowsWritten} daily rows");
                    }
                }
                catch (Exception ex) when (ex is SqliteException or IOException)
                {
                    logger.Write($"retention error: {ex.Message}");
                }
            }

            if (lastAppRetentionDayLocal != todayLocal && appsStore is not null)
            {
                try
                {
                    var appRet = appsStore.ApplyRetention(DateTimeOffset.UtcNow);
                    lastAppRetentionDayLocal = todayLocal;
                    if (appRet.RawMinutesArchived > 0 || appRet.DailyRowsPurged > 0)
                    {
                        logger.Write($"per-app retention archived={appRet.RawMinutesArchived} minutes into {appRet.DailyRowsWritten} days, purged={appRet.DailyRowsPurged}");
                    }
                }
                catch (Exception ex) when (ex is SqliteException or IOException)
                {
                    logger.Write($"per-app retention error: {ex.Message}");
                }
            }
        }
    }

    private void EvaluateBudgetsSafe()
    {
        lock (sync)
        {
            if (isPaused || !cachedSettings.CollectionConsentGranted || store is null)
                return;

            var budgetsDbPath = paths is OctelyoPlatformPaths p
                ? p.BudgetsDatabasePath
                : Path.Combine(paths.DataDirectory, OctelyoPlatformPaths.BudgetsDatabaseFileName);
            if (!File.Exists(budgetsDbPath))
                return;

            try
            {
                budgetStore ??= new BudgetStore(budgetsDbPath);
                var notified = BudgetEvaluationService.EvaluateAndNotify(
                    budgetStore,
                    store,
                    notificationService,
                    cachedSettings,
                    DateTimeOffset.UtcNow);
                if (notified > 0)
                {
                    logger.Write($"budget notification delivered count={notified} backend={notificationService.BackendName}");
                }
            }
            catch (Exception ex) when (ex is SqliteException or InvalidDataException or IOException or UnauthorizedAccessException)
            {
                logger.Write($"budget eval warning: {ex.Message}");
                try { budgetStore?.Dispose(); } catch { }
                budgetStore = null;
            }
        }
    }

    private OctetLedgerTrafficHistoryStore EnsureStoreLocked()
    {
        store ??= new OctetLedgerTrafficHistoryStore(paths.DatabasePath);
        return store;
    }

    private CollectorIpcSnapshot BuildStatusSnapshot()
    {
        long dbBytes = File.Exists(paths.DatabasePath) ? new FileInfo(paths.DatabasePath).Length : 0;
        var tracked = 0;
        var minutes = 0L;
        DateTimeOffset? dbLast = null;
        int activePhys = 0;
        string? primaryName = null;
        double dlBps = 0, ulBps = 0;
        bool ratesAvail = false;
        CollectorState state;
        int errors;
        string? errMsg;
        bool collecting;
        int intSec;
        AppSettings cfg;

        lock (sync)
        {
            errors = consecutiveErrors;
            errMsg = lastError;
            collecting = !isPaused;
            intSec = intervalSeconds;
            cfg = cachedSettings;

            if (store is not null)
            {
                try
                {
                    var st = store.GetStatus();
                    dbBytes = st.DatabaseBytes;
                    tracked = st.TrackedInterfaces;
                    minutes = st.StoredMinutes;
                    dbLast = st.LastCollectionUtc;
                }
                catch (Exception ex)
                {
                    errMsg ??= ex.Message;
                }
            }

            state = errors > 0
                ? CollectorState.Error
                : isPaused
                    ? CollectorState.Stopped
                    : CollectorState.Running;

            var lastRateCopy = lastLiveRates;
            if (lastRateCopy.Count > 0)
            {
                try
                {
                    var ifaces = monitor.ReadInterfaces(includeFilterDuplicates: false);
                    var phys = ifaces.Where(i => i.IsPhysicalByEngine && string.Equals(i.Status, "Up", StringComparison.OrdinalIgnoreCase)).ToArray();
                    activePhys = phys.Length;
                    primaryName = monitor.SelectPrimary(ifaces, cfg.PreferredInterfaceId)?.Name;
                    (dlBps, ulBps, ratesAvail) = LiveTrafficRateService.AggregateSelected(
                        lastRateCopy, ifaces, cfg.ManualInterfaceSelection, cfg.SelectedInterfaceIds, cfg.PreferredInterfaceId);
                }
                catch { }
            }
        }

        return new CollectorIpcSnapshot(
            state,
            version,
            $"{OctetLedgerEngineInfo.PinnedTag} ({OctetLedgerEngineInfo.PinnedCommit[..7]})",
            Environment.ProcessId,
            paths.DataDirectory,
            paths.DatabasePath,
            dbBytes,
            tracked,
            minutes,
            lastSuccessUtc ?? dbLast,
            errors,
            errMsg,
            collecting,
            intSec,
            activePhys,
            primaryName,
            dlBps,
            ulBps,
            ratesAvail);
    }

    private AppSettings SafeLoadSettings()
    {
        try
        {
            return settingsStore.Load();
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException)
        {
            logger.Write($"settings load warning: {ex.Message}");
            return new AppSettings();
        }
    }

    public void Dispose()
    {
        lock (sync)
        {
            StopAppMonitoringLocked(flushRemaining: true);
            appCollector?.Dispose();
            appCollector = null;
            appsStore?.Dispose();
            appsStore = null;
            budgetStore?.Dispose();
            budgetStore = null;
            store?.Dispose();
            store = null;
        }
    }
}

internal sealed class BoundedLog(string path, long maxBytes = 256 * 1024)
{
    private readonly Lock sync = new();

    public void Write(string message)
    {
        lock (sync)
        {
            try
            {
                var dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                if (File.Exists(path) && new FileInfo(path).Length > maxBytes)
                {
                    var backup = path + ".1";
                    File.Move(path, backup, overwrite: true);
                }
                File.AppendAllText(path, $"{DateTimeOffset.UtcNow:O} {message}{Environment.NewLine}");
            }
            catch (IOException)
            {
                // Logging must never break collection.
            }
        }
    }
}

internal sealed record CollectorOptions(
    bool Once,
    bool ShowStatus,
    bool ShowVersion,
    bool StartPaused,
    int IntervalSeconds,
    string? DataDirectory)
{
    public static CollectorOptions? Parse(string[] args)
    {
        var once = false;
        var status = false;
        var version = false;
        var paused = false;
        var interval = 60;
        string? dataDir = null;

        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--once": once = true; break;
                case "--status": status = true; break;
                case "--version": version = true; break;
                case "--paused": paused = true; break;
                case "--interval" when i + 1 < args.Length &&
                                       int.TryParse(args[++i], NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) &&
                                       parsed is >= 5 and <= 3600:
                    interval = parsed;
                    break;
                case "--data-dir" when i + 1 < args.Length && !string.IsNullOrWhiteSpace(args[i + 1]):
                    dataDir = args[++i];
                    break;
                default:
                    return null;
            }
        }

        return new CollectorOptions(once, status, version, paused, interval, dataDir);
    }
}
