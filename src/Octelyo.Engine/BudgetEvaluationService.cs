using Octelyo.Abstractions;

namespace Octelyo.Engine;

/// <summary>
/// Deterministic, offline budget evaluator and local consumption forecaster.
/// - All volume accounting runs strictly in integer bytes (never rounded display values).
/// - Handles DST transitions, leap years, and custom monthly/weekly reset days.
/// - Never treats collection outages as zero consumption when estimating end-of-period usage.
/// - Deduplicates notifications persistently by (budget, period_start_utc, threshold, limit_revision)
///   and collapses simultaneous threshold crossings into a single consolidated notification.
/// </summary>
public static class BudgetEvaluationService
{
    public const int DefaultThreshold1 = 50;
    public const int DefaultThreshold2 = 80;
    public const int DefaultThreshold3 = 100;
    public static readonly IReadOnlyList<int> DefaultThresholds = [DefaultThreshold1, DefaultThreshold2, DefaultThreshold3];

    public static BudgetPeriodBounds ResolvePeriodBounds(
        BudgetPeriodKind periodKind,
        int resetDay,
        DateTimeOffset nowUtc,
        TimeZoneInfo? timeZone = null)
    {
        var tz = timeZone ?? TimeZoneInfo.Local;
        var nowLocal = TimeZoneInfo.ConvertTime(nowUtc, tz).DateTime;
        var today = nowLocal.Date;

        DateTime startLocalDate;
        DateTime endLocalDate;

        switch (periodKind)
        {
            case BudgetPeriodKind.Daily:
                startLocalDate = today;
                endLocalDate = today.AddDays(1);
                break;

            case BudgetPeriodKind.Weekly:
                var targetIsoDay = Math.Clamp(resetDay, 1, 7); // 1 = Monday .. 7 = Sunday
                var currentIsoDay = today.DayOfWeek == DayOfWeek.Sunday ? 7 : (int)today.DayOfWeek;
                var delta = (currentIsoDay - targetIsoDay + 7) % 7;
                startLocalDate = today.AddDays(-delta);
                endLocalDate = startLocalDate.AddDays(7);
                break;

            case BudgetPeriodKind.Monthly:
                var day = Math.Clamp(resetDay, 1, 31);
                var currentCycleDay = Math.Min(day, DateTime.DaysInMonth(today.Year, today.Month));
                if (today.Day >= currentCycleDay)
                {
                    startLocalDate = new DateTime(today.Year, today.Month, currentCycleDay, 0, 0, 0, DateTimeKind.Unspecified);
                    var nextMonth = new DateTime(today.Year, today.Month, 1).AddMonths(1);
                    var nextCycleDay = Math.Min(day, DateTime.DaysInMonth(nextMonth.Year, nextMonth.Month));
                    endLocalDate = new DateTime(nextMonth.Year, nextMonth.Month, nextCycleDay, 0, 0, 0, DateTimeKind.Unspecified);
                }
                else
                {
                    var prevMonth = new DateTime(today.Year, today.Month, 1).AddMonths(-1);
                    var prevCycleDay = Math.Min(day, DateTime.DaysInMonth(prevMonth.Year, prevMonth.Month));
                    startLocalDate = new DateTime(prevMonth.Year, prevMonth.Month, prevCycleDay, 0, 0, 0, DateTimeKind.Unspecified);
                    endLocalDate = new DateTime(today.Year, today.Month, currentCycleDay, 0, 0, 0, DateTimeKind.Unspecified);
                }
                break;

            default:
                startLocalDate = today;
                endLocalDate = today.AddDays(1);
                break;
        }

        var startUtc = ToLocalMidnightUtc(startLocalDate, tz);
        var endUtc = ToLocalMidnightUtc(endLocalDate, tz);
        if (endUtc <= startUtc) endUtc = startUtc.AddHours(24);

        var startLocal = TimeZoneInfo.ConvertTime(startUtc, tz);
        var endLocal = TimeZoneInfo.ConvertTime(endUtc, tz);
        return new BudgetPeriodBounds(startLocal, endLocal, startUtc, endUtc);
    }

    public static IReadOnlyList<BudgetEvaluation> EvaluateAll(
        IReadOnlyList<BudgetDefinition> budgets,
        OctetLedgerTrafficHistoryStore? trafficStore,
        DateTimeOffset nowUtc,
        TimeZoneInfo? timeZone = null,
        AppSettings? settings = null)
    {
        if (budgets.Count == 0) return [];

        var tz = timeZone ?? TimeZoneInfo.Local;
        var boundsByBudget = budgets.ToDictionary(
            b => b.Id,
            b => ResolvePeriodBounds(b.PeriodKind, b.ResetDay, nowUtc, tz));

        var earliestStart = boundsByBudget.Values.Min(p => p.StartUtc);
        var allBuckets = trafficStore is not null ? trafficStore.ReadBuckets(earliestStart) : [];
        var history = trafficStore?.ReadCollectionHistory(earliestStart, nowUtc, tz);

        var results = new List<BudgetEvaluation>(budgets.Count);
        foreach (var budget in budgets)
        {
            results.Add(EvaluateSingle(budget, boundsByBudget[budget.Id], allBuckets, history, nowUtc, settings));
        }
        return results;
    }

    public static BudgetEvaluation EvaluateSingle(
        BudgetDefinition budget,
        BudgetPeriodBounds period,
        IReadOnlyList<TrafficBucketInfo> allBuckets,
        CollectionHistoryInfo? history,
        DateTimeOffset nowUtc,
        AppSettings? settings = null)
    {
        var filteredBuckets = FilterBucketsForBudget(allBuckets, budget, period, settings);
        long dlBytes = 0;
        long ulBytes = 0;
        foreach (var b in filteredBuckets)
        {
            dlBytes = checked(dlBytes + Math.Max(0, b.BytesReceived));
            ulBytes = checked(ulBytes + Math.Max(0, b.BytesSent));
        }

        var consumed = budget.Direction switch
        {
            BudgetDirectionKind.Download => dlBytes,
            BudgetDirectionKind.Upload => ulBytes,
            _ => checked(dlBytes + ulBytes)
        };

        var usagePct = budget.LimitBytes <= 0 ? 0 : consumed / (double)budget.LimitBytes * 100.0;
        var remaining = Math.Max(0L, budget.LimitBytes - consumed);
        var exceeded = Math.Max(0L, consumed - budget.LimitBytes);

        var thresholds = BudgetUnitHelper.NormalizeThresholds(budget.ThresholdsPercent);
        var crossed = thresholds.Where(t => usagePct >= t).ToArray();
        int? highestCrossed = crossed.Length > 0 ? crossed[^1] : null;

        BudgetStatusKind status;
        if (!budget.IsEnabled)
        {
            status = BudgetStatusKind.Disabled;
        }
        else if (consumed > budget.LimitBytes || usagePct >= 100.0)
        {
            status = BudgetStatusKind.Exceeded;
        }
        else
        {
            var warningThreshold = thresholds.Where(t => t < 100).DefaultIfEmpty(80).Max();
            // If user configured 50/80/100, warning triggers at 80%; if only 50/100, triggers at 50%.
            status = usagePct >= warningThreshold ? BudgetStatusKind.NearThreshold : BudgetStatusKind.Normal;
        }

        var (forecast, isPartial) = ComputeForecast(budget.PeriodKind, period, filteredBuckets, history, consumed, nowUtc);

        return new BudgetEvaluation(
            budget,
            period,
            consumed,
            dlBytes,
            ulBytes,
            usagePct,
            remaining,
            exceeded,
            status,
            highestCrossed,
            crossed,
            forecast,
            HasTrafficData: filteredBuckets.Length > 0,
            IsPartialData: isPartial,
            EvaluatedAtUtc: nowUtc);
    }

    public static (BudgetForecast Forecast, bool IsPartial) ComputeForecast(
        BudgetPeriodKind periodKind,
        BudgetPeriodBounds period,
        IReadOnlyList<TrafficBucketInfo> bucketsInPeriod,
        CollectionHistoryInfo? history,
        long consumedBytes,
        DateTimeOffset nowUtc)
    {
        var effectiveNow = nowUtc < period.StartUtc
            ? period.StartUtc
            : nowUtc > period.EndUtc
                ? period.EndUtc
                : nowUtc;

        var totalSeconds = Math.Max(1.0, (period.EndUtc - period.StartUtc).TotalSeconds);
        var elapsedSeconds = Math.Max(0.0, (effectiveNow - period.StartUtc).TotalSeconds);

        // Compute covered duration from real bucket intervals (capped to elapsedSeconds, never inflating past window).
        var coveredSeconds = ComputeCoveredSeconds(bucketsInPeriod, history, period.StartUtc, effectiveNow, elapsedSeconds);
        var coverageRatio = elapsedSeconds > 0 ? Math.Clamp(coveredSeconds / elapsedSeconds, 0.0, 1.0) : 0.0;

        var hasUnknownGap = history is not null && (
            history.Gaps.Any(g =>
                g.Reason is "unknown_collection_gap" or "unknown_coverage" or "counter_reset" &&
                g.StartUtc < effectiveNow && (g.EndUtc is null || g.EndUtc.Value > period.StartUtc)) ||
            (history.TrackingStartedUtc.HasValue && history.TrackingStartedUtc.Value > period.StartUtc.AddMinutes(5)));

        var isPartial = hasUnknownGap || (elapsedSeconds >= 300 && coverageRatio < 0.90);

        if (effectiveNow >= period.EndUtc)
        {
            return (new BudgetForecast(
                IsAvailable: bucketsInPeriod.Count > 0,
                ProjectedTotalBytes: bucketsInPeriod.Count > 0 ? consumedBytes : null,
                CoverageRatio: coverageRatio,
                ElapsedSeconds: elapsedSeconds,
                CoveredSeconds: coveredSeconds,
                TotalPeriodSeconds: totalSeconds,
                Confidence: coverageRatio >= 0.85 ? BudgetForecastConfidence.High : BudgetForecastConfidence.Moderate,
                ReasonCode: bucketsInPeriod.Count > 0 ? "period_completed" : "insufficient_data"), isPartial);
        }

        var (minCoveredSec, minElapsedFraction, minCoverage) = periodKind switch
        {
            BudgetPeriodKind.Daily => (15.0 * 60.0, 0.05, 0.25),
            BudgetPeriodKind.Weekly => (2.0 * 3600.0, 0.03, 0.25),
            BudgetPeriodKind.Monthly => (6.0 * 3600.0, 0.02, 0.20),
            _ => (15.0 * 60.0, 0.05, 0.25)
        };

        var elapsedFraction = elapsedSeconds / totalSeconds;
        if (bucketsInPeriod.Count == 0 ||
            coveredSeconds < minCoveredSec ||
            elapsedFraction < minElapsedFraction ||
            coverageRatio < minCoverage)
        {
            return (new BudgetForecast(
                IsAvailable: false,
                ProjectedTotalBytes: null,
                CoverageRatio: coverageRatio,
                ElapsedSeconds: elapsedSeconds,
                CoveredSeconds: coveredSeconds,
                TotalPeriodSeconds: totalSeconds,
                Confidence: BudgetForecastConfidence.InsufficientData,
                ReasonCode: "insufficient_data"), isPartial);
        }

        // Key fairness rule: divide strictly by actually covered seconds so outages never pull the forecast down as zero traffic.
        var observedRateBps = consumedBytes / coveredSeconds;
        var remainingSeconds = Math.Max(0.0, totalSeconds - elapsedSeconds);
        var projectedDouble = consumedBytes + observedRateBps * remainingSeconds;
        var projectedBytes = projectedDouble > long.MaxValue / 2
            ? long.MaxValue / 2
            : (long)Math.Round(projectedDouble, MidpointRounding.AwayFromZero);

        var confidence = coverageRatio >= 0.85 && elapsedFraction >= 0.25
            ? BudgetForecastConfidence.High
            : coverageRatio >= 0.50
                ? BudgetForecastConfidence.Moderate
                : BudgetForecastConfidence.Low;

        return (new BudgetForecast(
            IsAvailable: true,
            ProjectedTotalBytes: projectedBytes,
            CoverageRatio: coverageRatio,
            ElapsedSeconds: elapsedSeconds,
            CoveredSeconds: coveredSeconds,
            TotalPeriodSeconds: totalSeconds,
            Confidence: confidence,
            ReasonCode: confidence == BudgetForecastConfidence.High ? "ok_high" : confidence == BudgetForecastConfidence.Moderate ? "ok_moderate" : "ok_low"), isPartial);
    }

    /// <summary>
    /// Evaluates active budgets, persists period rollover history, deduplicates crossed thresholds,
    /// and sends at most ONE consolidated notification per budget per evaluation cycle to avoid notification avalanches.
    /// </summary>
    public static int EvaluateAndNotify(
        BudgetStore budgetStore,
        OctetLedgerTrafficHistoryStore trafficStore,
        INotificationService notifier,
        AppSettings settings,
        DateTimeOffset nowUtc,
        TimeZoneInfo? timeZone = null,
        Func<BudgetEvaluation, int, NotificationMessage>? messageFormatter = null)
    {
        ArgumentNullException.ThrowIfNull(budgetStore);
        ArgumentNullException.ThrowIfNull(trafficStore);
        ArgumentNullException.ThrowIfNull(notifier);
        ArgumentNullException.ThrowIfNull(settings);

        var budgets = budgetStore.GetAllBudgets();
        if (budgets.Count == 0) return 0;

        var evaluations = EvaluateAll(budgets, trafficStore, nowUtc, timeZone, settings);
        var sentCount = 0;

        foreach (var eval in evaluations)
        {
            var b = eval.Budget;
            if (!b.IsEnabled) continue;

            // 1. Detect period rollover even after collector restart.
            var prevState = budgetStore.GetPeriodState(b.Id);
            if (prevState is not null && prevState.Value.StartUtc < eval.Period.StartUtc)
            {
                budgetStore.RecordHistoryEvent(
                    b.Id,
                    b.Name,
                    "period_reset",
                    prevState.Value.StartUtc,
                    prevState.Value.EndUtc,
                    prevState.Value.ConsumedBytes,
                    b.LimitBytes,
                    thresholdPercent: null,
                    isPartialData: prevState.Value.IsPartial,
                    createdUtc: nowUtc);
            }

            budgetStore.UpsertPeriodState(
                b.Id,
                eval.Period.StartUtc,
                eval.Period.EndUtc,
                eval.ConsumedBytes,
                eval.IsPartialData,
                nowUtc);

            // 2. Check crossed thresholds against persistent deduplication log.
            if (eval.CrossedThresholds.Count == 0) continue;

            var alreadyNotified = budgetStore.GetNotifiedThresholds(b.Id, eval.Period.StartUtc, b.LimitRevision);
            var newlyCrossed = eval.CrossedThresholds.Where(t => !alreadyNotified.Contains(t)).OrderBy(t => t).ToArray();
            if (newlyCrossed.Length == 0) continue;

            var highestNew = newlyCrossed[^1];
            var canSend = settings.BudgetNotificationsEnabled && b.NotificationsEnabled;

            NotificationDeliveryResult delivery = new(
                NotificationDeliveryStatus.SuppressedOrQuiet,
                notifier.BackendName,
                canSend ? null : "muted_by_settings");

            if (canSend)
            {
                var msg = messageFormatter is not null
                    ? messageFormatter(eval, highestNew)
                    : BuildDefaultNotificationMessage(eval, highestNew, nowUtc);
                delivery = notifier.Send(msg);
                if (delivery.Status == NotificationDeliveryStatus.Delivered)
                {
                    sentCount++;
                }
            }

            // Record ALL newly crossed thresholds so lower ones never trigger later (anti-avalanche).
            foreach (var thr in newlyCrossed)
            {
                var isPrimary = thr == highestNew;
                var recorded = budgetStore.TryRecordNotification(
                    b.Id,
                    eval.Period.StartUtc,
                    eval.Period.EndUtc,
                    thr,
                    b.LimitRevision,
                    eval.ConsumedBytes,
                    b.LimitBytes,
                    delivery.Channel,
                    isPrimary ? delivery.Status.ToString() : "CollapsedIntoHigherThreshold",
                    isPrimary ? delivery.Detail : $"collapsed_into_{highestNew}",
                    nowUtc);

                if (recorded && isPrimary)
                {
                    var kind = thr >= 100 || eval.ConsumedBytes > b.LimitBytes ? "exceeded" : "threshold_reached";
                    budgetStore.RecordHistoryEvent(
                        b.Id,
                        b.Name,
                        kind,
                        eval.Period.StartUtc,
                        eval.Period.EndUtc,
                        eval.ConsumedBytes,
                        b.LimitBytes,
                        thr,
                        eval.IsPartialData,
                        nowUtc);
                }
            }
        }

        return sentCount;
    }

    private static NotificationMessage BuildDefaultNotificationMessage(BudgetEvaluation eval, int thresholdPercent, DateTimeOffset nowUtc)
    {
        var isExceeded = eval.ConsumedBytes > eval.Budget.LimitBytes || thresholdPercent >= 100;
        var severity = isExceeded ? NotificationSeverity.Critical : NotificationSeverity.Warning;
        var used = FormatBytesCompact(eval.ConsumedBytes, eval.Budget.DisplayUnit);
        var limit = FormatBytesCompact(eval.Budget.LimitBytes, eval.Budget.DisplayUnit);
        var pct = Math.Round(eval.UsagePercent, 1);

        var title = isExceeded
            ? $"Octelyo — {eval.Budget.Name} exceeded"
            : $"Octelyo — {eval.Budget.Name} ({thresholdPercent}%)";
        var body = $"{used} / {limit} ({pct:0.#}%)";
        var tag = $"octelyo-budget-{eval.Budget.Id}-{thresholdPercent}";
        return new NotificationMessage(tag, title, body, severity, nowUtc);
    }

    private static string FormatBytesCompact(long bytes, BudgetDisplayUnit unit)
    {
        var val = BudgetUnitHelper.ConvertFromBytes(bytes, unit);
        return $"{val:0.##} {unit}";
    }

    private static TrafficBucketInfo[] FilterBucketsForBudget(
        IReadOnlyList<TrafficBucketInfo> allBuckets,
        BudgetDefinition budget,
        BudgetPeriodBounds period,
        AppSettings? settings)
    {
        if (allBuckets.Count == 0) return [];

        var inPeriod = allBuckets.Where(b => b.MinuteUtc >= period.StartUtc && b.MinuteUtc < period.EndUtc);

        if (budget.ScopeKind == BudgetScopeKind.SpecificInterface && !string.IsNullOrWhiteSpace(budget.InterfaceId))
        {
            return inPeriod
                .Where(b => string.Equals(b.InterfaceId, budget.InterfaceId, StringComparison.OrdinalIgnoreCase))
                .ToArray();
        }

        if (settings is { ManualInterfaceSelection: true, SelectedInterfaceIds.Count: > 0 })
        {
            var selected = new HashSet<string>(settings.SelectedInterfaceIds, StringComparer.OrdinalIgnoreCase);
            return inPeriod.Where(b => selected.Contains(b.InterfaceId)).ToArray();
        }

        return inPeriod
            .Where(b => OctetLedgerNetworkMonitor.IsPhysicalByEngine(b.InterfaceName, b.InterfaceDescription, b.InterfaceType))
            .ToArray();
    }

    private static double ComputeCoveredSeconds(
        IReadOnlyList<TrafficBucketInfo> bucketsInPeriod,
        CollectionHistoryInfo? history,
        DateTimeOffset startUtc,
        DateTimeOffset effectiveNowUtc,
        double elapsedSeconds)
    {
        if (elapsedSeconds <= 0 || bucketsInPeriod.Count == 0) return 0;

        // Deduplicate by timestamp across multiple interfaces so two NICs never double the covered time.
        var totalFromBuckets = bucketsInPeriod
            .GroupBy(b => b.MinuteUtc)
            .Sum(g =>
            {
                var maxInt = g.Max(x => Math.Max(0.0, x.IntervalSeconds));
                var isArchive = g.Any(x => x.IsDailyArchive);
                return isArchive ? Math.Min(maxInt, 86400.0) : Math.Min(maxInt, 3600.0);
            });

        // Also subtract any explicit collection gaps inside [startUtc, effectiveNowUtc] if bucket coverage looked optimistic.
        var gapSeconds = 0.0;
        if (history is not null)
        {
            foreach (var gap in history.Gaps)
            {
                if (gap.Reason is not ("unknown_collection_gap" or "unknown_coverage")) continue;
                var gs = gap.StartUtc < startUtc ? startUtc : gap.StartUtc;
                var ge = (gap.EndUtc ?? effectiveNowUtc) > effectiveNowUtc ? effectiveNowUtc : (gap.EndUtc ?? effectiveNowUtc);
                if (ge > gs) gapSeconds += (ge - gs).TotalSeconds;
            }
        }

        var maxAllowed = Math.Max(0.0, elapsedSeconds - Math.Min(gapSeconds, elapsedSeconds));
        return Math.Clamp(totalFromBuckets, 0.0, Math.Min(elapsedSeconds, maxAllowed > 0 ? maxAllowed : totalFromBuckets));
    }

    private static DateTimeOffset ToLocalMidnightUtc(DateTime localDate, TimeZoneInfo timeZone)
    {
        var boundary = DateTime.SpecifyKind(localDate.Date, DateTimeKind.Unspecified);
        while (timeZone.IsInvalidTime(boundary))
        {
            boundary = boundary.AddMinutes(1);
        }
        var offset = timeZone.IsAmbiguousTime(boundary)
            ? timeZone.GetAmbiguousTimeOffsets(boundary).Max()
            : timeZone.GetUtcOffset(boundary);
        return new DateTimeOffset(boundary, offset).ToUniversalTime();
    }
}
