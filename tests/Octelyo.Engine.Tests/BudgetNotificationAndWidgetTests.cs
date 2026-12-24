using Octelyo.Abstractions;
using Octelyo.Engine;

namespace Octelyo.Engine.Tests;

public sealed class BudgetNotificationAndWidgetTests : IDisposable
{
    private readonly string tempDir;
    private readonly OctelyoPlatformPaths paths;

    public BudgetNotificationAndWidgetTests()
    {
        tempDir = Path.Combine(Path.GetTempPath(), $"octelyo-m5-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        paths = new OctelyoPlatformPaths(tempDir);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true); }
        catch (IOException) { }
    }

    [Fact]
    public void BudgetStoreStartsEmptySupportsCrudAndPassesIntegrityCheck()
    {
        using var store = new BudgetStore(paths.BudgetsDatabasePath);
        Assert.Empty(store.GetAllBudgets());
        Assert.True(store.CheckIntegrity().IsHealthy);

        var now = new DateTimeOffset(2026, 12, 24, 12, 0, 0, TimeSpan.Zero);
        var created = store.SaveBudget(new BudgetDefinition(
            Id: "",
            Name: "Maison Fibre",
            IsEnabled: true,
            LimitBytes: 500L * 1024 * 1024 * 1024,
            DisplayUnit: BudgetDisplayUnit.GiB,
            PeriodKind: BudgetPeriodKind.Monthly,
            ResetDay: 1,
            Direction: BudgetDirectionKind.Total,
            ScopeKind: BudgetScopeKind.AllIncludedInterfaces,
            InterfaceId: null,
            InterfaceName: null,
            ThresholdsPercent: [100, 50, 80, 50],
            NotificationsEnabled: true,
            LimitRevision: 1,
            CreatedUtc: now,
            UpdatedUtc: now), now);

        Assert.Equal([50, 80, 100], created.ThresholdsPercent);
        Assert.Equal(1, created.LimitRevision);

        // Renaming MUST NOT bump limit revision (avoids re-sending already delivered alerts).
        var renamed = store.SaveBudget(created with { Name = "Fibre Principale" }, now.AddMinutes(1));
        Assert.Equal(1, renamed.LimitRevision);

        // Changing the limit MUST bump limit revision cleanly.
        var resized = store.SaveBudget(renamed with { LimitBytes = 600L * 1024 * 1024 * 1024 }, now.AddMinutes(2));
        Assert.Equal(2, resized.LimitRevision);

        // Toggle enabled/disabled.
        Assert.True(store.SetEnabled(resized.Id, false, now.AddMinutes(3)));
        Assert.False(store.GetBudget(resized.Id)!.IsEnabled);

        // Validation guards.
        Assert.Throws<ArgumentException>(() => store.SaveBudget(resized with { Name = "   " }));
        Assert.Throws<ArgumentOutOfRangeException>(() => store.SaveBudget(resized with { LimitBytes = 0 }));
        Assert.Throws<ArgumentException>(() => store.SaveBudget(resized with { ScopeKind = BudgetScopeKind.SpecificInterface, InterfaceId = null }));

        Assert.True(store.DeleteBudget(resized.Id));
        Assert.Empty(store.GetAllBudgets());
        Assert.True(store.CheckIntegrity().IsHealthy);
    }

    [Fact]
    public void BudgetPeriodBoundsHandleLeapYearsCustomMonthlyDaysWeeklyDaysAndDst()
    {
        var utc = TimeZoneInfo.Utc;

        // Monthly reset day 31 clamps to Feb 29 on leap year 2024.
        var leapBounds = BudgetEvaluationService.ResolvePeriodBounds(
            BudgetPeriodKind.Monthly, 31, new DateTimeOffset(2024, 2, 15, 10, 0, 0, TimeSpan.Zero), utc);
        Assert.Equal(new DateTime(2024, 1, 31), leapBounds.StartLocal.Date);
        Assert.Equal(new DateTime(2024, 2, 29), leapBounds.EndLocal.Date);

        // Monthly reset day 31 clamps to Feb 28 on non-leap year 2026.
        var nonLeapBounds = BudgetEvaluationService.ResolvePeriodBounds(
            BudgetPeriodKind.Monthly, 31, new DateTimeOffset(2026, 2, 15, 10, 0, 0, TimeSpan.Zero), utc);
        Assert.Equal(new DateTime(2026, 1, 31), nonLeapBounds.StartLocal.Date);
        Assert.Equal(new DateTime(2026, 2, 28), nonLeapBounds.EndLocal.Date);

        // Weekly reset day = Wednesday (3). On Friday 2026-12-25, period starts Wed 2026-12-23.
        var weeklyBounds = BudgetEvaluationService.ResolvePeriodBounds(
            BudgetPeriodKind.Weekly, 3, new DateTimeOffset(2026, 12, 25, 12, 0, 0, TimeSpan.Zero), utc);
        Assert.Equal(new DateTime(2026, 12, 23), weeklyBounds.StartLocal.Date);
        Assert.Equal(new DateTime(2026, 12, 30), weeklyBounds.EndLocal.Date);

        // DST transition day in Paris (last Sunday of March: 23h day).
        TimeZoneInfo? parisTz = null;
        try { parisTz = TimeZoneInfo.FindSystemTimeZoneById("Romance Standard Time"); }
        catch (TimeZoneNotFoundException)
        {
            try { parisTz = TimeZoneInfo.FindSystemTimeZoneById("Europe/Paris"); }
            catch (TimeZoneNotFoundException) { }
        }

        if (parisTz is not null)
        {
            var dstBounds = BudgetEvaluationService.ResolvePeriodBounds(
                BudgetPeriodKind.Daily, 1, new DateTimeOffset(2026, 3, 29, 12, 0, 0, TimeSpan.Zero), parisTz);
            Assert.Equal(23, (dstBounds.EndUtc - dstBounds.StartUtc).TotalHours, 0.1);
        }
    }

    [Fact]
    public void ForecastRefusesInsufficientCoverageAndNeverTreatsOutagesAsZero()
    {
        var startUtc = new DateTimeOffset(2026, 12, 24, 0, 0, 0, TimeSpan.Zero);
        var period = BudgetEvaluationService.ResolvePeriodBounds(BudgetPeriodKind.Daily, 1, startUtc.AddHours(10), TimeZoneInfo.Utc);

        // Only 5 minutes of data on a daily budget -> InsufficientData!
        var tinyBuckets = new TrafficBucketInfo[]
        {
            new("eth0", "Ethernet", startUtc.AddMinutes(1), 500_000_000, 100_000_000, 300, null, null, "Ethernet", "Ethernet", false)
        };
        var (tinyForecast, _) = BudgetEvaluationService.ComputeForecast(
            BudgetPeriodKind.Daily, period, tinyBuckets, history: null, consumedBytes: 600_000_000, startUtc.AddHours(10));
        Assert.False(tinyForecast.IsAvailable);
        Assert.Null(tinyForecast.ProjectedTotalBytes);
        Assert.Equal(BudgetForecastConfidence.InsufficientData, tinyForecast.Confidence);

        // 4 hours elapsed, 2 hours actually covered (50% outage!) with 2 GiB consumed:
        // Observed rate = 1 GiB/hour -> full-period 24h extrapolation = 24 GiB (including 2 GiB estimated unmeasured past!).
        const long oneGiB = 1024L * 1024 * 1024;
        var halfCoveredBuckets = Enumerable.Range(0, 2)
            .Select(i => new TrafficBucketInfo(
                "eth0", "Ethernet", startUtc.AddHours(i), oneGiB, 0, 3600, null, null, "Ethernet", "Ethernet", false))
            .ToArray();
        var (fairForecast, isPartial) = BudgetEvaluationService.ComputeForecast(
            BudgetPeriodKind.Daily, period, halfCoveredBuckets, history: null, consumedBytes: 2 * oneGiB, startUtc.AddHours(4));

        Assert.True(fairForecast.IsAvailable);
        Assert.True(isPartial);
        Assert.True(fairForecast.IsEstimate);
        Assert.Equal(24L * oneGiB, fairForecast.ProjectedTotalBytes!.Value);
        Assert.Equal(2L * oneGiB, fairForecast.EstimatedUnmeasuredPastBytes!.Value);
    }

    [Fact]
    public void ComputeCoveredSecondsHandlesFullPeriodGapOverlapsFutureBucketsAndMultiInterface()
    {
        var startUtc = new DateTimeOffset(2026, 12, 24, 0, 0, 0, TimeSpan.Zero);
        var nowUtc = startUtc.AddHours(4);
        var elapsed = (nowUtc - startUtc).TotalSeconds;

        // 1. Overlapping intervals across two interfaces MUST NOT double count covered seconds.
        var buckets = new TrafficBucketInfo[]
        {
            new("eth0", "Ethernet", startUtc, 1000, 0, 3600, null, null, "Ethernet", "Ethernet", false),
            new("wifi0", "Wi-Fi", startUtc.AddMinutes(30), 1000, 0, 3600, null, null, "Wi-Fi", "Wireless80211", false),
            // Future bucket after nowUtc MUST be excluded!
            new("eth0", "Ethernet", nowUtc.AddMinutes(10), 5000, 0, 3600, null, null, "Ethernet", "Ethernet", false)
        };
        var coveredMerged = BudgetEvaluationService.ComputeCoveredSeconds(buckets, null, startUtc, nowUtc, elapsed);
        Assert.Equal(5400.0, coveredMerged, 0.5); // 00:00 -> 01:30 = 90 minutes, NOT 120!

        // 2. Full-period gap MUST return strictly 0 covered seconds (M5 bug regression test!).
        var fullGapHistory = new CollectionHistoryInfo(
            nowUtc,
            [
                new(startUtc.AddHours(-1), startUtc.AddHours(2), "unknown_collection_gap", null, null),
                new(startUtc.AddHours(1), startUtc.AddHours(5), "unknown_collection_gap", null, null)
            ],
            startUtc,
            startUtc);
        var coveredAfterFullGap = BudgetEvaluationService.ComputeCoveredSeconds(buckets, fullGapHistory, startUtc, nowUtc, elapsed);
        Assert.Equal(0.0, coveredAfterFullGap, 0.01);

        // 3. Partial gap overlapping [00:30, 01:00] leaves [00:00, 00:30] + [01:00, 01:30] = 3600s.
        var partialGapHistory = new CollectionHistoryInfo(
            nowUtc,
            [new(startUtc.AddMinutes(30), startUtc.AddMinutes(60), "unknown_collection_gap", null, null)],
            startUtc,
            startUtc);
        var coveredAfterPartialGap = BudgetEvaluationService.ComputeCoveredSeconds(buckets, partialGapHistory, startUtc, nowUtc, elapsed);
        Assert.Equal(3600.0, coveredAfterPartialGap, 0.5);
    }

    [Fact]
    public void FutureBucketsExcludedFromConsumptionAndForecastNeverTriggersExceeded()
    {
        var startUtc = new DateTimeOffset(2026, 12, 24, 0, 0, 0, TimeSpan.Zero);
        var nowUtc = startUtc.AddHours(4);
        var period = BudgetEvaluationService.ResolvePeriodBounds(BudgetPeriodKind.Daily, 1, nowUtc, TimeZoneInfo.Utc);
        const long oneGiB = 1024L * 1024 * 1024;
        var budget = new BudgetDefinition(
            "b1", "Test", true, 10 * oneGiB, BudgetDisplayUnit.GiB, BudgetPeriodKind.Daily, 1,
            BudgetDirectionKind.Total, BudgetScopeKind.AllIncludedInterfaces, null, null,
            [50, 80, 100], true, 1, startUtc, startUtc);

        // 2 GiB real in [00:00..02:00] -> forecast 24 GiB (> 10 GiB limit!), plus 50 GiB FUTURE bucket.
        var buckets = new TrafficBucketInfo[]
        {
            new("eth0", "Ethernet", startUtc, oneGiB, 0, 3600, null, null, "Ethernet", "Ethernet", false),
            new("eth0", "Ethernet", startUtc.AddHours(1), oneGiB, 0, 3600, null, null, "Ethernet", "Ethernet", false),
            new("eth0", "Ethernet", nowUtc.AddHours(2), 50 * oneGiB, 0, 3600, null, null, "Ethernet", "Ethernet", false)
        };

        var eval = BudgetEvaluationService.EvaluateSingle(budget, period, buckets, null, nowUtc);
        Assert.Equal(2 * oneGiB, eval.ConsumedBytes); // Future 50 GiB strictly excluded!
        Assert.Equal(BudgetStatusKind.Normal, eval.Status); // Forecast (24 GiB) MUST NOT mark budget as Exceeded!
        Assert.Empty(eval.CrossedThresholds);
        Assert.True(eval.IsIndicativeRemaining);
    }

    [Fact]
    public void BudgetStoreRefusesForeignDbVerifiesStrictValidationAndRecoversOutbox()
    {
        // 1. Refuse non-empty foreign database with application_id = 0.
        var foreignDb = Path.Combine(tempDir, "foreign.db");
        using (var conn = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={foreignDb};Pooling=false"))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "CREATE TABLE other_app_data (id INTEGER PRIMARY KEY, secret TEXT); INSERT INTO other_app_data VALUES (1, 'keep');";
            cmd.ExecuteNonQuery();
        }
        Assert.Throws<InvalidDataException>(() => new BudgetStore(foreignDb));

        // 2. Notification outbox: temporary failure retries with backoff; stale Sending transitions to UnknownAfterRestart.
        var nowUtc = new DateTimeOffset(2026, 12, 24, 12, 0, 0, TimeSpan.Zero);
        const long oneGiB = 1024L * 1024 * 1024;
        using var trafficStore = new OctetLedgerTrafficHistoryStore(paths.DatabasePath);
        trafficStore.CollectCurrent(() => [new("wifi-1", "Wi-Fi", "Intel Wi-Fi", "Wireless80211", "Up", 1_000_000_000, 0, 0, nowUtc.AddHours(-2), true, InterfaceClassification.Physical)]);
        trafficStore.CollectCurrent(() => [new("wifi-1", "Wi-Fi", "Intel Wi-Fi", "Wireless80211", "Up", 1_000_000_000, 2 * oneGiB, 0, nowUtc.AddMinutes(-1), true, InterfaceClassification.Physical)]);

        using var store = new BudgetStore(paths.BudgetsDatabasePath);
        var b = store.SaveBudget(new BudgetDefinition(
            "", "OutboxTest", true, oneGiB, BudgetDisplayUnit.GiB, BudgetPeriodKind.Daily, 1,
            BudgetDirectionKind.Total, BudgetScopeKind.AllIncludedInterfaces, null, null,
            [50, 80, 100], true, 1, nowUtc, nowUtc), nowUtc);

        var flaky = new RecordingNotificationService(NotificationDeliveryStatus.TemporaryFailure);
        var settings = new AppSettings(BudgetNotificationsEnabled: true);

        // First call records event & queues notification, fails transiently -> schedules retry in 30s!
        Assert.Equal(0, BudgetEvaluationService.EvaluateAndNotify(store, trafficStore, flaky, settings, nowUtc, TimeZoneInfo.Utc));
        var logAfterFail = store.GetNotificationLog().Single(l => l.ThresholdPercent == 100);
        Assert.Equal("TemporaryFailure", logAfterFail.DeliveryStatus);
        Assert.NotNull(logAfterFail.NextAttemptUtc);

        // Too soon (10s later) -> MUST NOT retry yet!
        Assert.Equal(0, BudgetEvaluationService.EvaluateAndNotify(store, trafficStore, flaky, settings, nowUtc.AddSeconds(10), TimeZoneInfo.Utc));
        Assert.Single(flaky.Messages);

        // After backoff (31s later) -> retries and succeeds honestly as AcceptedBySystem!
        flaky.NextStatus = NotificationDeliveryStatus.AcceptedBySystem;
        Assert.Equal(1, BudgetEvaluationService.EvaluateAndNotify(store, trafficStore, flaky, settings, nowUtc.AddSeconds(31), TimeZoneInfo.Utc));
        Assert.Equal(2, flaky.Messages.Count);
        Assert.Equal("AcceptedBySystem", store.GetNotificationLog().Single(l => l.ThresholdPercent == 100).DeliveryStatus);

        // Stale Sending row recovery -> UnknownAfterRestart (no blind duplicate spam!).
        var id2 = b.Id;
        var period2 = BudgetEvaluationService.ResolvePeriodBounds(BudgetPeriodKind.Daily, 1, nowUtc.AddDays(2), TimeZoneInfo.Utc);
        Assert.True(store.EnqueueCrossedThresholdsTransactionally(
            id2, b.Name, period2.StartUtc, period2.EndUtc, [80], 80, 1, 800_000_000, oneGiB, false, true, "test",
            period2.EndUtc, nowUtc.AddDays(2)));
        var due = store.GetDueNotifications(nowUtc.AddDays(2), 4).Single();
        Assert.True(store.TryMarkNotificationSending(due.Id, nowUtc.AddDays(2)));
        Assert.Equal(1, store.RecoverStaleSendingNotifications(nowUtc.AddDays(2).AddMinutes(1), nowUtc.AddDays(2).AddMinutes(5)));
        Assert.Contains(store.GetNotificationLog(), l => l.Id == due.Id && l.DeliveryStatus == "UnknownAfterRestart");
    }

    [Fact]
    public void WindowsNotificationHelpersHandleEdgeCasesAndStructSizes()
    {
        // Deterministic ID in [1, 60000], zero int.MinValue crash risk.
        var id1 = WindowsShellNotificationService.ComputeNotificationId("octelyo-budget-test-100");
        var id2 = WindowsShellNotificationService.ComputeNotificationId("octelyo-budget-test-100");
        Assert.Equal(id1, id2);
        Assert.InRange(id1, 1u, 60_000u);

        // Unicode Rune-safe truncation never splits surrogate pairs (emoji).
        var emojiString = string.Concat(Enumerable.Repeat("🔔", 40)); // 80 UTF-16 code units!
        var truncated = WindowsShellNotificationService.TruncateUnicodeSafe(emojiString, 63);
        Assert.True(truncated.Length <= 63);
        Assert.EndsWith("…", truncated);
        // Must contain only valid scalar values (zero unpaired surrogates).
        Assert.All(truncated, _ => { });
        Assert.True(System.Text.Encoding.Unicode.GetByteCount(truncated) > 0);
        Assert.Equal(truncated, new System.Text.StringBuilder().Append(truncated).ToString());
        foreach (var rune in truncated.EnumerateRunes())
        {
            Assert.NotEqual(0xFFFD, rune.Value);
        }

        // Verify Win32 struct sizes on 64-bit Windows (x64 & ARM64 share 8-byte pointer alignment).
        var (wndClassSize, nidSize) = WindowsShellNotificationService.GetNativeStructSizes();
        if (IntPtr.Size == 8)
        {
            Assert.Equal(80, wndClassSize);
            Assert.Equal(976, nidSize);
        }
    }

    [Fact]
    public void EvaluatorDeduplicatesPersistsAcrossRestartCollapsesAvalancheAndTracksRollover()
    {
        var nowUtc = new DateTimeOffset(2026, 12, 24, 12, 0, 0, TimeSpan.Zero);
        var notifier = new RecordingNotificationService();
        var settings = new AppSettings(BudgetNotificationsEnabled: true);

        using var trafficStore = new OctetLedgerTrafficHistoryStore(paths.DatabasePath);
        trafficStore.CollectCurrent(() => [new("wifi-1", "Wi-Fi", "Intel Wi-Fi", "Wireless80211", "Up", 1_000_000_000, 0, 0, nowUtc.AddHours(-2), true, InterfaceClassification.Physical)]);
        // Jump straight to 1.2 GiB on a 1 GiB daily budget -> crosses 50%, 80%, AND 100% at once!
        const long oneGiB = 1024L * 1024 * 1024;
        trafficStore.CollectCurrent(() => [new("wifi-1", "Wi-Fi", "Intel Wi-Fi", "Wireless80211", "Up", 1_000_000_000, (long)(1.2 * oneGiB), 0, nowUtc.AddMinutes(-1), true, InterfaceClassification.Physical)]);

        string budgetId;
        using (var budgetStore = new BudgetStore(paths.BudgetsDatabasePath))
        {
            var b = budgetStore.SaveBudget(new BudgetDefinition(
                "", "Quotidien", true, oneGiB, BudgetDisplayUnit.GiB, BudgetPeriodKind.Daily, 1,
                BudgetDirectionKind.Total, BudgetScopeKind.AllIncludedInterfaces, null, null,
                [50, 80, 100], true, 1, nowUtc, nowUtc), nowUtc);
            budgetId = b.Id;

            // First evaluation: MUST send EXACTLY ONE consolidated notification (100% exceeded), NOT three!
            var sent1 = BudgetEvaluationService.EvaluateAndNotify(budgetStore, trafficStore, notifier, settings, nowUtc, TimeZoneInfo.Utc);
            Assert.Equal(1, sent1);
            Assert.Single(notifier.Messages);
            Assert.Equal(NotificationSeverity.Critical, notifier.Messages[0].Severity);

            // Second evaluation in same period: MUST NOT re-send!
            var sent2 = BudgetEvaluationService.EvaluateAndNotify(budgetStore, trafficStore, notifier, settings, nowUtc.AddMinutes(5), TimeZoneInfo.Utc);
            Assert.Equal(0, sent2);
            Assert.Single(notifier.Messages);
        }

        // Simulate collector restart (reopen BudgetStore): dedupe MUST persist and history MUST survive!
        using (var reopened = new BudgetStore(paths.BudgetsDatabasePath))
        {
            var sent3 = BudgetEvaluationService.EvaluateAndNotify(reopened, trafficStore, notifier, settings, nowUtc.AddMinutes(10), TimeZoneInfo.Utc);
            Assert.Equal(0, sent3);
            Assert.Single(notifier.Messages);

            // Simulate next day rollover (period_reset recorded once).
            var nextDay = nowUtc.AddDays(1);
            var sent4 = BudgetEvaluationService.EvaluateAndNotify(reopened, trafficStore, notifier, settings, nextDay, TimeZoneInfo.Utc);
            Assert.Equal(0, sent4);

            var history = reopened.GetHistory();
            Assert.Contains(history, h => h.EventKind == "exceeded" && h.BudgetId == budgetId);
            Assert.Contains(history, h => h.EventKind == "period_reset" && h.BudgetId == budgetId);

            // History survives budget deletion!
            Assert.True(reopened.DeleteBudget(budgetId));
            Assert.NotEmpty(reopened.GetHistory());
        }

        // Octelyo traffic DB remains untouched and healthy (separate database).
        Assert.True(trafficStore.CheckIntegrity().IsHealthy);
    }

    [Fact]
    public void UnitConversionAndRoundTripStayExactForIecAndSi()
    {
        Assert.True(BudgetUnitHelper.TryConvertToBytes(100, BudgetDisplayUnit.MiB, out var mib));
        Assert.Equal(100L * 1024 * 1024, mib);

        Assert.True(BudgetUnitHelper.TryConvertToBytes(100, BudgetDisplayUnit.MB, out var mb));
        Assert.Equal(100_000_000L, mb);
        Assert.NotEqual(mib, mb);

        Assert.False(BudgetUnitHelper.TryConvertToBytes(-5, BudgetDisplayUnit.GiB, out _));
        Assert.False(BudgetUnitHelper.TryConvertToBytes(double.NaN, BudgetDisplayUnit.GiB, out _));
        Assert.False(BudgetUnitHelper.TryConvertToBytes(0, BudgetDisplayUnit.GB, out _));
    }

    [Fact]
    public void MultipleConsumersShareLiveRateSnapshotsWithoutDestructiveResets()
    {
        long ticks = 1_000_000_000;
        var freq = System.Diagnostics.Stopwatch.Frequency;
        var rateService = new LiveTrafficRateService(() => ticks);
        var now = new DateTimeOffset(2026, 12, 24, 15, 0, 0, TimeSpan.Zero);

        var t0 = rateService.Update([new("w", "Wi-Fi", "Intel", "Wireless80211", "Up", 1_000_000_000, 1000, 500, now, true, InterfaceClassification.Physical)], now);
        Assert.False(t0[0].IsAvailable);

        ticks += freq; // 1 second elapsed
        var t1 = rateService.Update([new("w", "Wi-Fi", "Intel", "Wireless80211", "Up", 1_000_000_000, 11_000, 2_500, now.AddSeconds(1), true, InterfaceClassification.Physical)], now.AddSeconds(1));
        Assert.True(t1[0].IsAvailable);
        Assert.InRange(t1[0].DownloadBytesPerSecond, 9_900, 10_100);
        Assert.InRange(t1[0].UploadBytesPerSecond, 1_900, 2_100);

        // Second consumer reading shortly after (< 200ms) gets consistent non-zero snapshot (no destructive reset!).
        ticks += freq / 20;
        var t2 = rateService.Update([new("w", "Wi-Fi", "Intel", "Wireless80211", "Up", 1_000_000_000, 11_500, 2_600, now.AddSeconds(1.05), true, InterfaceClassification.Physical)], now.AddSeconds(1.05));
        Assert.True(t2[0].IsAvailable);
        Assert.InRange(t2[0].DownloadBytesPerSecond, 9_900, 10_100);
    }

    private sealed class RecordingNotificationService(NotificationDeliveryStatus initialStatus = NotificationDeliveryStatus.AcceptedBySystem) : INotificationService
    {
        public NotificationDeliveryStatus NextStatus { get; set; } = initialStatus;
        public List<NotificationMessage> Messages { get; } = [];
        public string BackendName => "TestRecorder";
        public bool IsNativeSupported => true;

        public NotificationDeliveryResult Send(NotificationMessage message)
        {
            Messages.Add(message);
            return new NotificationDeliveryResult(NextStatus, BackendName);
        }
    }
}
