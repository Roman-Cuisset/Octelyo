using System.Globalization;
using System.Text;
using System.Text.Json;
using Octelyo.Abstractions;
using Octelyo.Engine;

namespace Octelyo.Engine.Tests;

public sealed class PerAppMonitoringTests : IDisposable
{
    private readonly string tempDir = Path.Combine(Path.GetTempPath(), $"octelyo-apps-{Guid.NewGuid():N}");

    public PerAppMonitoringTests()
    {
        Directory.CreateDirectory(tempDir);
    }

    [Fact]
    public void StableAppKeyIgnoresPidAndMergesMultiprocessIdentities()
    {
        var keyA = ProcessIdentityResolver.ComputeStableAppKey(@"C:\Program Files\Browser\browser.exe", null, "browser.exe");
        var keyB = ProcessIdentityResolver.ComputeStableAppKey(@"c:\program files\browser\BROWSER.EXE", null, "browser.exe");
        Assert.Equal(keyA, keyB);
        Assert.StartsWith("app:", keyA, StringComparison.Ordinal);

        var pkgA = ProcessIdentityResolver.ComputeStableAppKey(@"C:\Program Files\WindowsApps\App_1.0\app.exe", "Contoso.App_1234", "app.exe");
        var pkgB = ProcessIdentityResolver.ComputeStableAppKey(@"C:\Program Files\WindowsApps\App_2.0\app.exe", "Contoso.App_1234", "app.exe");
        Assert.Equal(pkgA, pkgB);

        // Known VPN tunnel executables are detected to prevent outer-tunnel double counting.
        Assert.True(ProcessIdentityResolver.IsVpnExecutable("tailscaled.exe"));
        Assert.True(ProcessIdentityResolver.IsVpnExecutable("wireguard.exe"));
        Assert.True(ProcessIdentityResolver.IsVpnExecutable("openvpn.exe"));
        Assert.False(ProcessIdentityResolver.IsVpnExecutable("msedge.exe"));

        // Resolver handles current process cleanly without crashing or exposing command lines.
        var resolver = new ProcessIdentityResolver();
        var self = resolver.Resolve((uint)Environment.ProcessId);
        Assert.False(self.IsUnidentified);
        Assert.StartsWith("app:", self.AppKey, StringComparison.Ordinal);

        // System PIDs 0 and 4 map to stable System identity.
        Assert.True(resolver.Resolve(0).IsSystemProcess);
        Assert.True(resolver.Resolve(4).IsSystemProcess);
    }

    [Fact]
    public void AggregatorSeparatesTcpUdpVpnUnidentifiedAndTracksLostEvents()
    {
        var agg = new AppTrafficAggregator();
        var t0 = new DateTimeOffset(2026, 12, 24, 14, 0, 15, TimeSpan.Zero);

        var browser = new AppIdentityInfo("app:browser", "Browser", "browser.exe", Category: "Browser");
        var vpn = new AppIdentityInfo("app:tailscale", "Tailscale", "tailscaled.exe", Category: "VPN", IsVpnProcess: true);
        var unknown = ProcessIdentityResolver.UnidentifiedIdentity;

        agg.Record(browser, 1000, isSend: false, isUdp: false, t0);
        agg.Record(browser, 400, isSend: true, isUdp: false, t0.AddSeconds(5));
        agg.Record(browser, 600, isSend: false, isUdp: true, t0.AddSeconds(10));
        agg.Record(browser, 200, isSend: true, isUdp: true, t0.AddSeconds(12));
        agg.Record(vpn, 2500, isSend: true, isUdp: true, t0.AddSeconds(15));
        agg.Record(unknown, 300, isSend: false, isUdp: false, t0.AddSeconds(20));
        agg.RecordLossDelta(eventsLostDelta: 7, buffersLostDelta: 1, t0.AddSeconds(25), "etw_events_lost");

        var totals = agg.GetTotals();
        Assert.Equal(6, totals.EventsProcessed);
        Assert.Equal(7, totals.EventsLost);
        Assert.Equal(1, totals.BuffersLost);
        Assert.Equal(3, totals.TrackedApps);
        Assert.True(totals.HasVpnTraffic);
        Assert.Equal(300, totals.UnidentifiedBytes);

        var batch = agg.Drain(t0.AddSeconds(30));
        Assert.True(batch.BatchId > 0);
        Assert.Equal(1, agg.InFlightBatchCount);
        Assert.Equal(3, batch.Buckets.Count);
        var bRow = Assert.Single(batch.Buckets, b => b.Identity.AppKey == "app:browser");
        Assert.Equal(1600, bRow.BytesReceived);
        Assert.Equal(600, bRow.BytesSent);
        Assert.Equal(1000, bRow.TcpBytesReceived);
        Assert.Equal(400, bRow.TcpBytesSent);
        Assert.Equal(600, bRow.UdpBytesReceived);
        Assert.Equal(200, bRow.UdpBytesSent);
        Assert.True(bRow.IsPartial);

        var iv = Assert.Single(batch.Intervals);
        Assert.Equal(AppMonitoringState.Partial, iv.State);
        Assert.Equal(7, iv.EventsLost);
        Assert.Equal(2500, iv.VpnBytesSent);
        Assert.Equal(300, iv.UnidentifiedBytesReceived);

        agg.ConfirmBatch(batch.BatchId);
        Assert.Equal(0, agg.InFlightBatchCount);

        // Drain is empty after confirming flush.
        var empty = agg.Drain(t0.AddSeconds(35));
        Assert.Empty(empty.Buckets);
        Assert.Empty(empty.Intervals);
    }

    [Fact]
    public void EtwAbiLayoutMatchesWindowsSdkExactSizesAndOffsets()
    {
        if (!OperatingSystem.IsWindows()) return;

        var layout = WindowsEtwAppTrafficCollector.GetAbiLayoutReport();
        Assert.Equal(48, layout.WnodeHeaderSize);
        Assert.Equal(120, layout.EventTracePropertiesSize);
        Assert.Equal(116, layout.EventTracePropertiesLoggerNameOffset);
        Assert.Equal(48, layout.EventTraceHeaderSize);
        Assert.Equal(88, layout.EventTraceSize);
        Assert.Equal(172, layout.TimeZoneInformationSize);
        Assert.Equal(280, layout.TraceLogfileHeaderSize);
        Assert.Equal(448, layout.EventTraceLogfileWSize);
        Assert.Equal(32, layout.EventTraceLogfileWCurrentEventOffset);
        Assert.Equal(120, layout.EventTraceLogfileWLogfileHeaderOffset);
        Assert.Equal(424, layout.EventTraceLogfileWEventRecordCallbackOffset);
        Assert.Equal(80, layout.EventHeaderSize);
        Assert.Equal(112, layout.EventRecordSize);
        Assert.Equal(86, layout.EventRecordUserDataLengthOffset);
        Assert.Equal(96, layout.EventRecordUserDataOffset);
    }

    [Fact]
    public void LoopbackFilterCoversIpv4Ipv6AndIpv4MappedIpv6()
    {
        if (!OperatingSystem.IsWindows()) return;

        static uint Ipv4Net(byte a, byte b, byte c, byte d) => (uint)(a | (b << 8) | (c << 16) | (d << 24));
        Assert.True(WindowsEtwAppTrafficCollector.IsLoopbackIpv4(Ipv4Net(127, 0, 0, 1), Ipv4Net(127, 0, 0, 1)));
        Assert.True(WindowsEtwAppTrafficCollector.IsLoopbackIpv4(Ipv4Net(127, 0, 1, 5), Ipv4Net(127, 0, 0, 1)));
        Assert.False(WindowsEtwAppTrafficCollector.IsLoopbackIpv4(Ipv4Net(8, 8, 8, 8), Ipv4Net(192, 168, 0, 10)));
        Assert.False(WindowsEtwAppTrafficCollector.IsLoopbackIpv4(Ipv4Net(127, 0, 0, 1), Ipv4Net(192, 168, 0, 10)));

        Span<byte> v6Loopback = stackalloc byte[16];
        v6Loopback[15] = 1;
        Assert.True(WindowsEtwAppTrafficCollector.IsLoopbackIpv6Address(v6Loopback));

        Span<byte> v4MappedLoopback = stackalloc byte[16];
        v4MappedLoopback[10] = 0xFF;
        v4MappedLoopback[11] = 0xFF;
        v4MappedLoopback[12] = 127;
        v4MappedLoopback[15] = 1;
        Assert.True(WindowsEtwAppTrafficCollector.IsLoopbackIpv6Address(v4MappedLoopback));

        Span<byte> v4MappedPublic = stackalloc byte[16];
        v4MappedPublic[10] = 0xFF;
        v4MappedPublic[11] = 0xFF;
        v4MappedPublic[12] = 8;
        v4MappedPublic[13] = 8;
        v4MappedPublic[14] = 8;
        v4MappedPublic[15] = 8;
        Assert.False(WindowsEtwAppTrafficCollector.IsLoopbackIpv6Address(v4MappedPublic));

        Span<byte> v6Public = stackalloc byte[16];
        v6Public[0] = 0x20;
        v6Public[1] = 0x01;
        v6Public[15] = 1;
        Assert.False(WindowsEtwAppTrafficCollector.IsLoopbackIpv6Address(v6Public));
    }

    [Fact]
    public void VpnHeuristicDistinguishesExactDaemonsHelpersAndUncertainNames()
    {
        var (d1, u1) = ProcessIdentityResolver.ClassifyVpnExecutable("tailscaled.exe");
        Assert.True(d1);
        Assert.False(u1);

        var (d2, u2) = ProcessIdentityResolver.ClassifyVpnExecutable("wireguard.exe");
        Assert.True(d2);
        Assert.False(u2);

        var (d3, u3) = ProcessIdentityResolver.ClassifyVpnExecutable("openvpn.exe");
        Assert.True(d3);
        Assert.False(u3);

        // GUI / helper binaries must NOT be treated as tunnel daemons.
        Assert.Equal((false, false), ProcessIdentityResolver.ClassifyVpnExecutable("tailscale-ipn.exe"));
        Assert.Equal((false, false), ProcessIdentityResolver.ClassifyVpnExecutable("openvpn-gui.exe"));
        Assert.Equal((false, false), ProcessIdentityResolver.ClassifyVpnExecutable("customvpn-installer.exe"));

        // Unknown binary containing VPN marker is flagged uncertain (not silently assumed).
        Assert.Equal((false, true), ProcessIdentityResolver.ClassifyVpnExecutable("acmetunnelservice.exe"));
        Assert.Equal((false, false), ProcessIdentityResolver.ClassifyVpnExecutable("msedge.exe"));
    }

    [Fact]
    public void AggregatorTwoPhasePersistenceHandlesRetryPartialInheritanceRateSharingAndBounds()
    {
        var fakeTicks = 0L;
        var agg = new AppTrafficAggregator(
            maxPendingBuckets: 20,
            maxPendingIntervals: 20,
            maxLiveRateApps: 20,
            maxSeenApps: 20,
            monotonicTimestampProvider: () => fakeTicks);

        var t0 = new DateTimeOffset(2026, 12, 24, 15, 0, 0, TimeSpan.Zero);
        var browser = new AppIdentityInfo("app:b", "Browser", "browser.exe", Category: "Browser");

        // 1. Report loss BEFORE any bucket exists in minute t0 -> later bucket MUST inherit IsPartial = true!
        agg.RecordLossDelta(eventsLostDelta: 3, buffersLostDelta: 0, t0.AddSeconds(5), "etw_events_lost");
        agg.Record(browser, 4_000, isSend: false, isUdp: false, t0.AddSeconds(10));
        agg.Record(browser, 1_000, isSend: true, isUdp: false, t0.AddSeconds(12));

        // 2. Non-destructive multi-consumer live rate snapshot (Dashboard + M5 Widget read identical rates!).
        fakeTicks += System.Diagnostics.Stopwatch.Frequency * 2; // +2.0s monotonic
        var consumer1 = agg.GetCurrentRateSnapshot(t0.AddSeconds(14));
        var consumer2 = agg.GetCurrentRateSnapshot(t0.AddSeconds(14).AddMilliseconds(200));
        Assert.Single(consumer1);
        Assert.Single(consumer2);
        Assert.Equal(2_000.0, consumer1[0].DownloadBytesPerSecond, precision: 2);
        Assert.Equal(consumer1[0].DownloadBytesPerSecond, consumer2[0].DownloadBytesPerSecond, precision: 2);

        // 3. Two-phase persistence retry on simulated SQLite write lock (ZERO loss, ZERO duplication!).
        var dbPath = Path.Combine(tempDir, "retry-apps.db");
        using var store = new AppTrafficHistoryStore(dbPath);
        var pending = agg.Drain(t0.AddSeconds(20));
        Assert.Equal(1, agg.InFlightBatchCount);
        Assert.True(Assert.Single(pending.Buckets).IsPartial); // inherited from earlier loss!

        // Hold an exclusive SQLite write lock on a second connection to force lock failure.
        using (var locker = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={dbPath};Pooling=False;Default Timeout=1"))
        {
            locker.Open();
            using var lockTx = locker.BeginTransaction(deferred: false);
            using (var touch = locker.CreateCommand())
            {
                touch.Transaction = lockTx;
                touch.CommandText = "UPDATE app_identity SET is_hidden = is_hidden;";
                touch.ExecuteNonQuery();
            }

            Assert.Throws<Microsoft.Data.Sqlite.SqliteException>(() => store.SaveBatch(pending));
            agg.RequeueBatch(pending.BatchId);
            Assert.Equal(0, agg.InFlightBatchCount);
        }

        // Release lock and retry -> exact single copy persisted!
        var retried = agg.Drain(t0.AddSeconds(25));
        store.SaveBatch(retried);
        agg.ConfirmBatch(retried.BatchId);

        var q = store.Query(StatsPeriod.Today, t0.AddMinutes(5), AppMonitoringState.Active, timeZone: TimeZoneInfo.Utc);
        Assert.Equal(4_000, q.AttributedDownloadBytes);
        Assert.Equal(1_000, q.AttributedUploadBytes);
        Assert.True(q.HasPartialData);

        // 4. Bounded capacity overflow is counted explicitly and never grows unboundedly.
        for (var i = 0; i < 30; i++)
        {
            agg.Record(new AppIdentityInfo($"app:{i}", $"App {i}", $"app{i}.exe"), 100, false, false, t0.AddMinutes(1));
        }
        Assert.True(agg.OverflowDroppedEvents > 0);
        var overflowBatch = agg.Drain(t0.AddMinutes(2));
        Assert.True(overflowBatch.Buckets.Count <= 20);
    }

    [Fact]
    public void AppsStorePersistsAggregatesSeparatesVpnHidesWithoutAlteringTotalsAndRollsUpRetention()
    {
        var dbPath = Path.Combine(tempDir, "octelyo-apps.db");
        var tz = TimeZoneInfo.Utc;
        var oldTime = new DateTimeOffset(2026, 10, 1, 10, 15, 0, TimeSpan.Zero);
        var today = new DateTimeOffset(2026, 12, 24, 12, 5, 0, TimeSpan.Zero);

        var browser = new AppIdentityInfo("app:browser", "Edge Browser", "msedge.exe", Category: "Browser");
        var player = new AppIdentityInfo("app:player", "Media Player", "mpv.exe", Category: "Media");
        var vpn = new AppIdentityInfo("app:vpn", "Tailscale", "tailscaled.exe", Category: "VPN", IsVpnProcess: true);

        using var store = new AppTrafficHistoryStore(dbPath);
        var agg = new AppTrafficAggregator();
        agg.Record(browser, 8000, isSend: false, isUdp: false, oldTime);
        agg.Record(browser, 2000, isSend: true, isUdp: false, oldTime);
        agg.Record(browser, 6000, isSend: false, isUdp: false, today);
        agg.Record(player, 4000, isSend: false, isUdp: true, today);
        agg.Record(vpn, 9999, isSend: true, isUdp: true, today);
        agg.Record(ProcessIdentityResolver.UnidentifiedIdentity, 500, isSend: false, isUdp: false, today);

        store.SaveBatch(agg.Drain(today.AddSeconds(10)));
        Assert.True(store.CheckIntegrity().IsHealthy);

        // Today query excludes VPN wrapper bytes & unidentified bytes from AttributedTotalBytes (no double count!).
        var qToday = store.Query(StatsPeriod.Today, today, AppMonitoringState.Active, globalPhysicalTotalBytes: 25_000, timeZone: tz);
        Assert.True(qToday.HasAnyData);
        Assert.True(qToday.HasVpnProcessTraffic);
        Assert.True(qToday.HasPartialData); // unidentified bytes present
        Assert.Equal(10_000, qToday.AttributedDownloadBytes);
        Assert.Equal(0, qToday.AttributedUploadBytes);
        Assert.Equal(9_999, qToday.VpnProcessUploadBytes);
        Assert.Equal(500, qToday.UnidentifiedDownloadBytes);

        // ShareOfAttributedPercent sums strictly to 100% across attributed non-VPN apps.
        var browserItem = Assert.Single(qToday.Items, i => i.AppKey == "app:browser");
        var playerItem = Assert.Single(qToday.Items, i => i.AppKey == "app:player");
        Assert.Equal(60.0, browserItem.ShareOfAttributedPercent, precision: 2);
        Assert.Equal(40.0, playerItem.ShareOfAttributedPercent, precision: 2);

        // Hiding an application MUST NOT alter historical totals!
        store.SetApplicationHidden("app:player", true);
        var qAfterHide = store.Query(StatsPeriod.Today, today, AppMonitoringState.Active, timeZone: tz);
        Assert.Equal(10_000, qAfterHide.AttributedDownloadBytes);
        Assert.True(Assert.Single(qAfterHide.Items, i => i.AppKey == "app:player").IsHidden);

        // Retention rolls old minutes into daily rows while preserving exact totals!
        var beforeAll = store.Query(StatsPeriod.AllHistory, today, AppMonitoringState.Active, timeZone: tz);
        var ret = store.ApplyRetention(today, rawMinuteDays: 30, dailyDays: 730, intervalDays: 90, timeZone: tz);
        Assert.Equal(1, ret.RawMinutesArchived);
        Assert.Equal(1, ret.DailyRowsWritten);
        var afterAll = store.Query(StatsPeriod.AllHistory, today, AppMonitoringState.Active, timeZone: tz);
        Assert.Equal(beforeAll.AttributedDownloadBytes, afterAll.AttributedDownloadBytes);
        Assert.Equal(beforeAll.AttributedUploadBytes, afterAll.AttributedUploadBytes);

        // Safe CSV/JSON export with formula neutralization and demo block.
        var csvPath = Path.Combine(tempDir, "apps.csv");
        var jsonPath = Path.Combine(tempDir, "apps.json");
        TrafficExportService.WriteAppCsvFile(csvPath, qToday, allowOverwrite: false, today);
        TrafficExportService.WriteAppJsonFile(jsonPath, qToday, allowOverwrite: false, today);
        Assert.True(File.Exists(csvPath));
        Assert.True(File.Exists(jsonPath));
        Assert.Contains("attributed_non_vpn_bytes", File.ReadAllText(csvPath, Encoding.UTF8), StringComparison.Ordinal);

        using var doc = JsonDocument.Parse(File.ReadAllText(jsonPath, Encoding.UTF8));
        Assert.Equal("applications", doc.RootElement.GetProperty("exportKind").GetString());
        Assert.Equal("attributed_non_vpn_bytes", doc.RootElement.GetProperty("shareDenominator").GetString());

        Assert.Throws<InvalidOperationException>(() => TrafficExportService.ToAppCsv(qToday with { IsSyntheticDemo = true }));
        Assert.Throws<InvalidOperationException>(() => TrafficExportService.ToAppJson(qToday with { IsSyntheticDemo = true }));
    }

    [Fact]
    public void WindowsEtwCollectorHandlesPrivilegesHonestlyWithoutCrashing()
    {
        if (!OperatingSystem.IsWindows()) return;

        using var collector = new WindowsEtwAppTrafficCollector($"test-{Guid.NewGuid():N}"[..16]);
        var started = collector.StartCapture();
        if (started)
        {
            Assert.True(collector.IsRunning);
            Assert.True(collector.HasRequiredPrivileges);
            collector.StopCapture();
            Assert.False(collector.IsRunning);
        }
        else
        {
            // On a standard non-elevated Windows account, ERROR_ACCESS_DENIED (5) is expected.
            Assert.Equal(AppMonitoringState.InsufficientPrivileges, collector.State);
            Assert.False(collector.HasRequiredPrivileges);
            Assert.Equal(5, collector.NativeErrorCode);
            Assert.False(collector.IsRunning);
        }
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
        catch (IOException) { }
    }
}
