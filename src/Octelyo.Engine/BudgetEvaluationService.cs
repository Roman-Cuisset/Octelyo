using Octelyo.Abstractions;

namespace Octelyo.Engine;

/// <summary>
/// Deterministic, offline budget evaluator and local consumption forecaster.
/// - All volume accounting runs strictly in integer bytes (saturating 128-bit sum, never rounded display values).
/// - Handles DST transitions, leap years, and custom monthly/weekly reset days.
/// - Computes true covered duration via exact interval merging minus merged collection gaps (never reintroduces
///   covered seconds when gaps cover the whole elapsed period, never double-counts simultaneous interfaces,
///   and strictly excludes buckets after the evaluation timestamp).
/// - Primary forecast extrapolates total period consumption from observed rate over real covered time,
///   explicitly including estimated unmeasured past intervals without ever inserting estimates into history.
/// - Persists threshold crossings transactionally BEFORE dispatching notifications (outbox pattern with
///   bounded retries, exponential backoff, expiration, and crash-safe UnknownAfterRestart handling).
/// </summary>
public static class BudgetEvaluationService
{
    public const int DefaultThreshold1 = 50;
    public const int DefaultThreshold2 = 80;
    public const int DefaultThreshold3 = 100;
    public const int MaxNotificationAttempts = 4;
    public static readonly TimeSpan NotificationExpiryWindow = TimeSpan.FromHours(6);
    public static readonly TimeSpan StaleSendingThreshold = TimeSpan.FromMinutes(2);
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
        var allBuckets = trafficStore is not null
            ? trafficStore.ReadBucketsInRange(earliestStart, nowUtc)
            : [];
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
        var effectiveNow = nowUtc < period.StartUtc
            ? period.StartUtc
            : nowUtc > period.EndUtc
                ? period.EndUtc
                : nowUtc;

        // Strictly exclude any bucket starting at or after the evaluation instant.
        var filteredBuckets = FilterBucketsForBudget(allBuckets, budget, period, effectiveNow, settings);

        Int128 dlSum = 0;
        Int128 ulSum = 0;
        foreach (var b in filteredBuckets)
        {
            dlSum += Math.Max(0L, b.BytesReceived);
            ulSum += Math.Max(0L, b.BytesSent);
        }

        var dlBytes = ClampToLong(dlSum);
        var ulBytes = ClampToLong(ulSum);
        var consumedSum = budget.Direction switch
        {
            BudgetDirectionKind.Download => dlSum,
            BudgetDirectionKind.Upload => ulSum,
            _ => dlSum + ulSum
        };
        var consumed = ClampToLong(consumedSum);

        var usagePct = budget.LimitBytes <= 0
            ? 0.0
            : (double)consumedSum / budget.LimitBytes * 100.0;
        var remainingInt128 = budget.LimitBytes > consumedSum ? (Int128)budget.LimitBytes - consumedSum : Int128.Zero;
        var exceededInt128 = consumedSum > budget.LimitBytes ? consumedSum - (Int128)budget.LimitBytes : Int128.Zero;
        var remaining = ClampToLong(remainingInt128);
        var exceeded = ClampToLong(exceededInt128);
        var isExactLimit = budget.LimitBytes > 0 && consumedSum == budget.LimitBytes;

        var thresholds = BudgetUnitHelper.NormalizeThresholds(budget.ThresholdsPercent);
        // Exact integer comparison via Int128 cross-multiplication prevents floating-point rounding
        // errors at very large byte volumes (e.g. near petabytes / long.MaxValue).
        var crossed = thresholds.Where(t => HasCrossedThresholdExact(consumedSum, budget.LimitBytes, t)).ToArray();
        int? highestCrossed = crossed.Length > 0 ? crossed[^1] : null;

        BudgetStatusKind status;
        if (!budget.IsEnabled)
        {
            status = BudgetStatusKind.Disabled;
        }
        else if (consumedSum >= budget.LimitBytes)
        {
            // Both exact limit reached and exceeded are real measured threshold states (never from forecast alone).
            status = BudgetStatusKind.Exceeded;
        }
        else
        {
            var warningThresholds = thresholds.Where(t => t < 100).ToArray();
            if (warningThresholds.Length > 0)
            {
                var warningThreshold = warningThresholds[^1];
                status = HasCrossedThresholdExact(consumedSum, budget.LimitBytes, warningThreshold)
                    ? BudgetStatusKind.NearThreshold
                    : BudgetStatusKind.Normal;
            }
            else
            {
                status = BudgetStatusKind.Normal;
            }
        }

        var scopedHistory = ScopeHistoryForBudget(history, budget);
        var overlappingArchive = HasDailyArchiveOverlappingPeriodBoundary(allBuckets, budget, period, effectiveNow, settings);
        var (forecast, isPartial) = ComputeForecast(budget.PeriodKind, period, filteredBuckets, scopedHistory, consumed, nowUtc, overlappingArchive);
        var isIndicativeRemaining = isPartial && budget.IsEnabled && consumedSum < budget.LimitBytes;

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
            EvaluatedAtUtc: nowUtc,
            IsSyntheticDemo: false,
            IsLimitExactlyReached: isExactLimit,
            IsIndicativeRemaining: isIndicativeRemaining);
    }

    public static bool HasCrossedThresholdExact(Int128 consumedBytes, long limitBytes, int thresholdPercent)
    {
        if (limitBytes <= 0 || thresholdPercent <= 0) return false;
        return consumedBytes * 100 >= (Int128)limitBytes * thresholdPercent;
    }

    public static (BudgetForecast Forecast, bool IsPartial) ComputeForecast(
        BudgetPeriodKind periodKind,
        BudgetPeriodBounds period,
        IReadOnlyList<TrafficBucketInfo> bucketsInPeriod,
        CollectionHistoryInfo? history,
        long consumedBytes,
        DateTimeOffset nowUtc,
        bool hasOverlappingBoundaryArchive = false)
    {
        var effectiveNow = nowUtc < period.StartUtc
            ? period.StartUtc
            : nowUtc > period.EndUtc
                ? period.EndUtc
                : nowUtc;

        var totalSeconds = Math.Max(1.0, (period.EndUtc - period.StartUtc).TotalSeconds);
        var elapsedSeconds = Math.Max(0.0, (effectiveNow - period.StartUtc).TotalSeconds);

        var eligibleBuckets = bucketsInPeriod
            .Where(b => b.MinuteUtc >= period.StartUtc && b.MinuteUtc < effectiveNow)
            .ToArray();
        var hasDailyArchive = hasOverlappingBoundaryArchive || eligibleBuckets.Any(b => b.IsDailyArchive);

        // Exact covered seconds via merged collection intervals minus merged collection gaps.
        var coveredSeconds = ComputeCoveredSeconds(eligibleBuckets, history, period.StartUtc, effectiveNow, elapsedSeconds);
        var coverageRatio = elapsedSeconds > 0 ? Math.Clamp(coveredSeconds / elapsedSeconds, 0.0, 1.0) : 0.0;

        var hasUnknownGap = history is not null && (
            history.Gaps.Any(g =>
                g.Reason is "unknown_collection_gap" or "unknown_coverage" or "counter_reset" &&
                g.StartUtc < effectiveNow && (g.EndUtc is null || g.EndUtc.Value > period.StartUtc)) ||
            (history.TrackingStartedUtc.HasValue && history.TrackingStartedUtc.Value > period.StartUtc.AddMinutes(5)));

        // If a daily archive overlaps a still-running partial day OR straddles period.StartUtc, sub-day precision cannot be verified.
        var hasPartialDailyArchive = hasOverlappingBoundaryArchive || (hasDailyArchive && eligibleBuckets.Any(b =>
            b.IsDailyArchive && b.MinuteUtc.AddSeconds(Math.Min(Math.Max(0.0, b.IntervalSeconds), 86400.0)) > effectiveNow));

        var isPartial = hasUnknownGap || hasPartialDailyArchive || (elapsedSeconds >= 300 && coverageRatio < 0.90);

        if (effectiveNow >= period.EndUtc)
        {
            var completeConfidence = coverageRatio >= 0.85 && !hasUnknownGap
                ? BudgetForecastConfidence.High
                : coverageRatio >= 0.50
                    ? BudgetForecastConfidence.Moderate
                    : eligibleBuckets.Length > 0
                        ? BudgetForecastConfidence.Low
                        : BudgetForecastConfidence.InsufficientData;

            return (new BudgetForecast(
                IsAvailable: eligibleBuckets.Length > 0,
                ProjectedTotalBytes: eligibleBuckets.Length > 0 ? consumedBytes : null,
                CoverageRatio: coverageRatio,
                ElapsedSeconds: elapsedSeconds,
                CoveredSeconds: coveredSeconds,
                TotalPeriodSeconds: totalSeconds,
                Confidence: completeConfidence,
                ReasonCode: eligibleBuckets.Length > 0 ? "period_completed" : "insufficient_data",
                IsEstimate: isPartial,
                EstimatedUnmeasuredPastBytes: null,
                IncludesDailyArchiveApproximation: hasDailyArchive), isPartial);
        }

        var (minCoveredSec, minElapsedFraction, minCoverage) = periodKind switch
        {
            BudgetPeriodKind.Daily => (15.0 * 60.0, 0.05, 0.25),
            BudgetPeriodKind.Weekly => (2.0 * 3600.0, 0.03, 0.25),
            BudgetPeriodKind.Monthly => (6.0 * 3600.0, 0.02, 0.20),
            _ => (15.0 * 60.0, 0.05, 0.25)
        };

        var elapsedFraction = elapsedSeconds / totalSeconds;
        if (eligibleBuckets.Length == 0 ||
            coveredSeconds <= 0.0 ||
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
                ReasonCode: "insufficient_data",
                IsEstimate: true,
                EstimatedUnmeasuredPastBytes: null,
                IncludesDailyArchiveApproximation: hasDailyArchive), isPartial);
        }

        // Full-period extrapolation:
        // observedRateBps = consumedBytes / coveredSeconds
        // projectedTotal = observedRateBps * totalPeriodSeconds
        //                = consumedBytes + observedRateBps * unmeasuredElapsed + observedRateBps * remaining
        // Outages never count as zero consumption; estimated unmeasured past bytes are kept strictly separate.
        var observedRateBps = consumedBytes / coveredSeconds;
        var unmeasuredPastSeconds = Math.Max(0.0, elapsedSeconds - coveredSeconds);
        var estimatedUnmeasuredPast = ClampDoubleToLong(observedRateBps * unmeasuredPastSeconds);
        var projectedBytes = ClampDoubleToLong(observedRateBps * totalSeconds);

        var confidence = coverageRatio >= 0.85 && elapsedFraction >= 0.25 && !hasPartialDailyArchive
            ? BudgetForecastConfidence.High
            : coverageRatio >= 0.50
                ? BudgetForecastConfidence.Moderate
                : BudgetForecastConfidence.Low;

        var reason = confidence switch
        {
            BudgetForecastConfidence.High => "ok_high",
            BudgetForecastConfidence.Moderate => "ok_moderate",
            _ => "ok_low"
        };

        return (new BudgetForecast(
            IsAvailable: true,
            ProjectedTotalBytes: projectedBytes,
            CoverageRatio: coverageRatio,
            ElapsedSeconds: elapsedSeconds,
            CoveredSeconds: coveredSeconds,
            TotalPeriodSeconds: totalSeconds,
            Confidence: confidence,
            ReasonCode: reason,
            IsEstimate: true,
            EstimatedUnmeasuredPastBytes: unmeasuredPastSeconds >= 60.0 ? estimatedUnmeasuredPast : null,
            IncludesDailyArchiveApproximation: hasDailyArchive), isPartial);
    }

    /// <summary>
    /// Evaluates active budgets, persists period rollovers and threshold crossings transactionally
    /// BEFORE attempting notification delivery, recovers stale Sending states as UnknownAfterRestart,
    /// retries temporary failures with exponential backoff, and collapses simultaneous thresholds
    /// into at most ONE consolidated notification per budget.
    /// </summary>
    public static int EvaluateAndNotify(
        BudgetStore budgetStore,
        OctetLedgerTrafficHistoryStore trafficStore,
        INotificationService notifier,
        AppSettings settings,
        DateTimeOffset nowUtc,
        TimeZoneInfo? timeZone = null,
        Func<BudgetEvaluation, int, NotificationMessage>? messageFormatter = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(budgetStore);
        ArgumentNullException.ThrowIfNull(trafficStore);
        ArgumentNullException.ThrowIfNull(notifier);
        ArgumentNullException.ThrowIfNull(settings);

        // Mark any Sending rows interrupted by an unexpected restart as UnknownAfterRestart
        // so we never blindly spam duplicate notifications after a crash.
        budgetStore.RecoverStaleSendingNotifications(nowUtc - StaleSendingThreshold, nowUtc);
        budgetStore.ExpireStaleNotifications(nowUtc);

        var budgets = budgetStore.GetAllBudgets();
        if (budgets.Count == 0) return 0;

        var evaluations = EvaluateAll(budgets, trafficStore, nowUtc, timeZone, settings);
        var evalByBudget = evaluations.ToDictionary(e => e.Budget.Id, StringComparer.Ordinal);
        var acceptedCount = 0;

        foreach (var eval in evaluations)
        {
            if (cancellationToken.IsCancellationRequested) break;
            var b = eval.Budget;
            if (!b.IsEnabled) continue;

            // 1. Transactionally record period rollover (idempotent) + update period state.
            budgetStore.CommitPeriodStateAndRollover(
                b.Id,
                b.Name,
                eval.Period.StartUtc,
                eval.Period.EndUtc,
                eval.ConsumedBytes,
                b.LimitBytes,
                eval.IsPartialData,
                nowUtc);

            // 2. Transactionally record newly crossed threshold events and enqueue outbox notification rows
            //    BEFORE calling the OS notification API.
            if (eval.CrossedThresholds.Count > 0)
            {
                var known = budgetStore.GetRecordedThresholds(b.Id, eval.Period.StartUtc, b.LimitRevision);
                var newlyCrossed = eval.CrossedThresholds.Where(t => !known.Contains(t)).OrderBy(t => t).ToArray();
                if (newlyCrossed.Length > 0)
                {
                    var highestNew = newlyCrossed[^1];
                    var canSend = settings.BudgetNotificationsEnabled && b.NotificationsEnabled;
                    var expiresUtc = eval.Period.EndUtc < nowUtc.Add(NotificationExpiryWindow)
                        ? eval.Period.EndUtc
                        : nowUtc.Add(NotificationExpiryWindow);

                    budgetStore.EnqueueCrossedThresholdsTransactionally(
                        b.Id,
                        b.Name,
                        eval.Period.StartUtc,
                        eval.Period.EndUtc,
                        newlyCrossed,
                        highestNew,
                        b.LimitRevision,
                        eval.ConsumedBytes,
                        b.LimitBytes,
                        eval.IsPartialData,
                        canSend,
                        notifier.BackendName,
                        expiresUtc,
                        nowUtc);
                }
            }
        }

        // 3. Dispatch due Pending / TemporaryFailure notifications.
        var dueNotifications = budgetStore.GetDueNotifications(nowUtc, MaxNotificationAttempts, limit: 16);
        foreach (var record in dueNotifications)
        {
            if (cancellationToken.IsCancellationRequested) break;

            var latestBudget = budgetStore.GetBudget(record.BudgetId);
            if (latestBudget is null || !latestBudget.IsEnabled || latestBudget.LimitRevision != record.LimitRevision)
            {
                budgetStore.UpdateNotificationOutcome(
                    record.Id, "Expired", notifier.BackendName, "budget_modified_or_deleted", null, nowUtc);
                continue;
            }

            if (!settings.BudgetNotificationsEnabled || !latestBudget.NotificationsEnabled)
            {
                budgetStore.UpdateNotificationOutcome(
                    record.Id, "SuppressedOrQuiet", notifier.BackendName, "muted_by_settings", null, nowUtc);
                continue;
            }

            if (record.ExpiresUtc.HasValue && record.ExpiresUtc.Value <= nowUtc)
            {
                budgetStore.UpdateNotificationOutcome(
                    record.Id, "Expired", notifier.BackendName, "expired_before_dispatch", null, nowUtc);
                continue;
            }

            if (!budgetStore.TryMarkNotificationSending(record.Id, nowUtc))
            {
                continue;
            }

            if (!evalByBudget.TryGetValue(record.BudgetId, out var eval))
            {
                eval = EvaluateSingle(
                    latestBudget,
                    new BudgetPeriodBounds(record.PeriodStartUtc, record.PeriodEndUtc, record.PeriodStartUtc, record.PeriodEndUtc),
                    [],
                    null,
                    nowUtc,
                    settings);
            }

            var msg = messageFormatter is not null
                ? messageFormatter(eval, record.ThresholdPercent)
                : BuildDefaultNotificationMessage(eval, record.ThresholdPercent, nowUtc, record.ExpiresUtc);

            NotificationDeliveryResult delivery;
            try
            {
                delivery = notifier.Send(msg, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                budgetStore.UpdateNotificationOutcome(
                    record.Id, "UnknownAfterRestart", notifier.BackendName, "cancelled_during_dispatch", null, nowUtc);
                break;
            }
            catch (Exception ex)
            {
                delivery = new NotificationDeliveryResult(NotificationDeliveryStatus.TemporaryFailure, notifier.BackendName, ex.Message);
            }

            var nextAttempt = ComputeNextRetryUtc(delivery.Status, record.AttemptCount + 1, nowUtc);
            var statusText = delivery.Status.ToString();
            if (delivery.Status == NotificationDeliveryStatus.TemporaryFailure && nextAttempt is null)
            {
                statusText = NotificationDeliveryStatus.Failed.ToString();
            }

            budgetStore.UpdateNotificationOutcome(
                record.Id, statusText, delivery.Channel, delivery.Detail, nextAttempt, nowUtc);

            if (delivery.Status is NotificationDeliveryStatus.AcceptedBySystem or NotificationDeliveryStatus.Displayed)
            {
                acceptedCount++;
            }
        }

        return acceptedCount;
    }

    public static DateTimeOffset? ComputeNextRetryUtc(
        NotificationDeliveryStatus status,
        int attemptCount,
        DateTimeOffset nowUtc)
    {
        if (status != NotificationDeliveryStatus.TemporaryFailure || attemptCount >= MaxNotificationAttempts)
        {
            return null;
        }

        // Exponential backoff: 30s -> 2m -> 10m -> 30m
        var delay = attemptCount switch
        {
            <= 1 => TimeSpan.FromSeconds(30),
            2 => TimeSpan.FromMinutes(2),
            3 => TimeSpan.FromMinutes(10),
            _ => TimeSpan.FromMinutes(30)
        };
        return nowUtc.Add(delay);
    }

    private static NotificationMessage BuildDefaultNotificationMessage(
        BudgetEvaluation eval,
        int thresholdPercent,
        DateTimeOffset nowUtc,
        DateTimeOffset? expiresUtc)
    {
        var isExceeded = eval.ConsumedBytes > eval.Budget.LimitBytes;
        var isReached = eval.ConsumedBytes == eval.Budget.LimitBytes || thresholdPercent >= 100;
        var severity = isExceeded || isReached ? NotificationSeverity.Critical : NotificationSeverity.Warning;
        var used = FormatBytesCompact(eval.ConsumedBytes, eval.Budget.DisplayUnit);
        var limit = FormatBytesCompact(eval.Budget.LimitBytes, eval.Budget.DisplayUnit);
        var pct = Math.Round(eval.UsagePercent, 1);

        var title = isExceeded
            ? $"Octelyo — {eval.Budget.Name} exceeded"
            : isReached
                ? $"Octelyo — {eval.Budget.Name} limit reached"
                : $"Octelyo — {eval.Budget.Name} ({thresholdPercent}%)";
        var body = $"{used} / {limit} ({pct:0.#}%)";
        var tag = $"octelyo-budget-{eval.Budget.Id}-{thresholdPercent}";
        return new NotificationMessage(tag, title, body, severity, nowUtc, expiresUtc);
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
        DateTimeOffset effectiveNowUtc,
        AppSettings? settings)
    {
        if (allBuckets.Count == 0) return [];

        // Strictly exclude buckets at or after effectiveNowUtc (no future data leakage).
        var inPeriod = allBuckets.Where(b =>
            b.MinuteUtc >= period.StartUtc &&
            b.MinuteUtc < period.EndUtc &&
            b.MinuteUtc < effectiveNowUtc);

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

    private static bool HasDailyArchiveOverlappingPeriodBoundary(
        IReadOnlyList<TrafficBucketInfo> allBuckets,
        BudgetDefinition budget,
        BudgetPeriodBounds period,
        DateTimeOffset effectiveNowUtc,
        AppSettings? settings)
    {
        if (allBuckets.Count == 0) return false;
        HashSet<string>? selectedIds = settings is { ManualInterfaceSelection: true, SelectedInterfaceIds.Count: > 0 }
            ? new HashSet<string>(settings.SelectedInterfaceIds, StringComparer.OrdinalIgnoreCase)
            : null;

        foreach (var b in allBuckets)
        {
            if (!b.IsDailyArchive) continue;
            if (budget.ScopeKind == BudgetScopeKind.SpecificInterface && !string.IsNullOrWhiteSpace(budget.InterfaceId))
            {
                if (!string.Equals(b.InterfaceId, budget.InterfaceId, StringComparison.OrdinalIgnoreCase)) continue;
            }
            else if (selectedIds is not null)
            {
                if (!selectedIds.Contains(b.InterfaceId)) continue;
            }
            else if (!OctetLedgerNetworkMonitor.IsPhysicalByEngine(b.InterfaceName, b.InterfaceDescription, b.InterfaceType))
            {
                continue;
            }

            var dur = Math.Clamp(b.IntervalSeconds, 0.0, 86400.0);
            var end = b.MinuteUtc.AddSeconds(dur > 0 ? dur : 86400.0);
            if (b.MinuteUtc < period.StartUtc && end > period.StartUtc) return true;
            if (b.MinuteUtc < effectiveNowUtc && end > effectiveNowUtc) return true;
        }
        return false;
    }

    private static CollectionHistoryInfo? ScopeHistoryForBudget(CollectionHistoryInfo? history, BudgetDefinition budget)
    {
        if (history is null) return null;
        if (budget.ScopeKind != BudgetScopeKind.SpecificInterface || string.IsNullOrWhiteSpace(budget.InterfaceId))
        {
            return history;
        }

        var relevantGaps = history.Gaps
            .Where(g => string.IsNullOrEmpty(g.InterfaceId) ||
                        string.Equals(g.InterfaceId, budget.InterfaceId, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        return new CollectionHistoryInfo(history.LastSuccessUtc, relevantGaps, history.TrackingStartedUtc, history.RawHistoryFromUtc);
    }

    /// <summary>
    /// Computes real covered duration inside [startUtc, effectiveNowUtc] using exact interval algebra:
    /// 1. Intersect every bucket interval with [startUtc, effectiveNowUtc].
    /// 2. Merge overlapping bucket intervals across simultaneous interfaces (no double counting).
    /// 3. Intersect and merge explicit collection gaps inside [startUtc, effectiveNowUtc].
    /// 4. Subtract merged gap intervals from merged bucket intervals (never falls back to bucket sum when gap covers everything).
    /// </summary>
    public static double ComputeCoveredSeconds(
        IReadOnlyList<TrafficBucketInfo> bucketsInPeriod,
        CollectionHistoryInfo? history,
        DateTimeOffset startUtc,
        DateTimeOffset effectiveNowUtc,
        double elapsedSeconds)
    {
        if (elapsedSeconds <= 0 || effectiveNowUtc <= startUtc || bucketsInPeriod.Count == 0)
            return 0.0;

        var rawIntervals = new List<(DateTimeOffset Start, DateTimeOffset End)>(bucketsInPeriod.Count);
        foreach (var b in bucketsInPeriod)
        {
            if (b.MinuteUtc >= effectiveNowUtc) continue;
            var maxDuration = b.IsDailyArchive ? 86400.0 : 3600.0;
            var dur = Math.Clamp(b.IntervalSeconds, 0.0, maxDuration);
            if (dur <= 0.0) continue;

            var s = b.MinuteUtc < startUtc ? startUtc : b.MinuteUtc;
            var candidateEnd = b.MinuteUtc.AddSeconds(dur);
            var e = candidateEnd > effectiveNowUtc ? effectiveNowUtc : candidateEnd;
            if (e > s)
            {
                rawIntervals.Add((s, e));
            }
        }

        if (rawIntervals.Count == 0) return 0.0;

        var mergedCovered = MergeIntervals(rawIntervals);

        var gapIntervals = new List<(DateTimeOffset Start, DateTimeOffset End)>();
        if (history is not null)
        {
            foreach (var gap in history.Gaps)
            {
                if (gap.Reason is not ("unknown_collection_gap" or "unknown_coverage")) continue;
                var gs = gap.StartUtc < startUtc ? startUtc : gap.StartUtc;
                var rawEnd = gap.EndUtc ?? effectiveNowUtc;
                var ge = rawEnd > effectiveNowUtc ? effectiveNowUtc : rawEnd;
                if (ge > gs)
                {
                    gapIntervals.Add((gs, ge));
                }
            }
        }

        var mergedGaps = gapIntervals.Count > 0 ? MergeIntervals(gapIntervals) : [];
        var coveredAfterGaps = SubtractIntervals(mergedCovered, mergedGaps);
        return Math.Clamp(coveredAfterGaps, 0.0, elapsedSeconds);
    }

    private static List<(DateTimeOffset Start, DateTimeOffset End)> MergeIntervals(List<(DateTimeOffset Start, DateTimeOffset End)> intervals)
    {
        if (intervals.Count <= 1) return intervals;
        intervals.Sort((a, b) => a.Start.CompareTo(b.Start));
        var merged = new List<(DateTimeOffset Start, DateTimeOffset End)>(intervals.Count);
        var cur = intervals[0];
        for (var i = 1; i < intervals.Count; i++)
        {
            var next = intervals[i];
            if (next.Start <= cur.End)
            {
                if (next.End > cur.End) cur = (cur.Start, next.End);
            }
            else
            {
                merged.Add(cur);
                cur = next;
            }
        }
        merged.Add(cur);
        return merged;
    }

    private static double SubtractIntervals(
        List<(DateTimeOffset Start, DateTimeOffset End)> covered,
        List<(DateTimeOffset Start, DateTimeOffset End)> gaps)
    {
        if (covered.Count == 0) return 0.0;
        if (gaps.Count == 0) return covered.Sum(x => (x.End - x.Start).TotalSeconds);

        double total = 0.0;
        var gIdx = 0;
        foreach (var seg in covered)
        {
            var cursor = seg.Start;
            while (gIdx < gaps.Count && gaps[gIdx].End <= cursor)
            {
                gIdx++;
            }

            var j = gIdx;
            while (j < gaps.Count && gaps[j].Start < seg.End)
            {
                var gap = gaps[j];
                if (gap.Start > cursor)
                {
                    total += (gap.Start - cursor).TotalSeconds;
                }
                if (gap.End >= seg.End)
                {
                    cursor = seg.End;
                    break;
                }
                if (gap.End > cursor)
                {
                    cursor = gap.End;
                }
                j++;
            }

            if (cursor < seg.End)
            {
                total += (seg.End - cursor).TotalSeconds;
            }
        }
        return total;
    }

    private static long ClampToLong(Int128 value)
    {
        if (value <= 0) return 0;
        if (value >= long.MaxValue) return long.MaxValue;
        return (long)value;
    }

    private static long ClampDoubleToLong(double value)
    {
        if (!double.IsFinite(value) || value <= 0) return 0;
        if (value >= long.MaxValue / 2.0) return long.MaxValue / 2;
        return (long)Math.Round(value, MidpointRounding.AwayFromZero);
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
