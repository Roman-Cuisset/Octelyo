using System.Globalization;
using Octelyo.Abstractions;
using OctetLedger.Core;

namespace Octelyo.Engine;

/// <summary>
/// Single source of truth for real traffic statistics across Home, Statistics, Charts, Tables, and Exports.
/// Reuses <c>OctetLedger.Core</c> buckets and anti-double-counting classification rules,
/// while handling calendar boundaries, DST transitions, leap years, collection gaps, and period comparisons.
/// </summary>
public static class TrafficStatisticsService
{
    public static StatsQueryResult Compute(
        OctetLedgerTrafficHistoryStore store,
        StatsQueryRequest request,
        TimeZoneInfo? timeZone = null,
        CultureInfo? labelCulture = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(request);

        var tz = timeZone ?? TimeZoneInfo.Local;
        var culture = labelCulture ?? CultureInfo.CurrentUICulture;

        var earliestUtc = store.ReadEarliestBucketUtc();
        var (startLocal, endLocal, prevStartLocal, prevEndLocal, granularity) =
            ResolveRange(request, tz, earliestUtc);

        var startUtc = ToStartOfLocalDateUtc(startLocal.DateTime, tz);
        var endUtc = ToStartOfLocalDateUtc(endLocal.DateTime, tz);
        if (endUtc <= startUtc) endUtc = startUtc.AddHours(1);

        var readFromUtc = prevStartLocal.HasValue
            ? ToStartOfLocalDateUtc(prevStartLocal.Value.DateTime, tz)
            : startUtc;

        var allBuckets = store.ReadBuckets(readFromUtc);
        var history = store.ReadCollectionHistory(startUtc, endUtc, tz);

        var (selectedBuckets, includedIds, scopeLabel) = FilterBuckets(
            allBuckets, request);

        var currentBuckets = selectedBuckets
            .Where(b => b.MinuteUtc >= startUtc && b.MinuteUtc < endUtc)
            .ToArray();

        var timeline = BuildTimeline(startLocal, endLocal, granularity, tz, culture, currentBuckets, history, request.NowUtc);

        var totalDl = currentBuckets.Sum(b => b.BytesReceived);
        var totalUl = currentBuckets.Sum(b => b.BytesSent);
        var activeBuckets = timeline.Where(t => !t.IsGap).ToArray();
        var gapCount = timeline.Count(t => t.IsGap);
        var hasAnyData = currentBuckets.Length > 0;
        var hasMissingData = gapCount > 0 || history.Gaps.Any(g =>
            g.Reason is "unknown_collection_gap" or "unknown_coverage" or "counter_reset" or "no_active_interfaces");

        var peak = activeBuckets.Length > 0
            ? activeBuckets.Max(b => (double)FilterDirectionBytes(b.BytesReceived, b.BytesSent, request.Direction))
            : 0.0;
        var totalForAvg = FilterDirectionBytes(totalDl, totalUl, request.Direction);
        var avg = activeBuckets.Length > 0 ? totalForAvg / (double)activeBuckets.Length : 0.0;

        StatsComparisonInfo? comparison = null;
        if (prevStartLocal.HasValue && prevEndLocal.HasValue)
        {
            var pStartUtc = ToStartOfLocalDateUtc(prevStartLocal.Value.DateTime, tz);
            var pEndUtc = ToStartOfLocalDateUtc(prevEndLocal.Value.DateTime, tz);
            var prevBuckets = selectedBuckets
                .Where(b => b.MinuteUtc >= pStartUtc && b.MinuteUtc < pEndUtc)
                .ToArray();
            if (prevBuckets.Length > 0)
            {
                var pDl = prevBuckets.Sum(b => b.BytesReceived);
                var pUl = prevBuckets.Sum(b => b.BytesSent);
                var pTotal = pDl + pUl;
                var curTotal = totalDl + totalUl;
                double? pct = pTotal > 0 ? (curTotal - pTotal) / (double)pTotal * 100.0 : null;
                comparison = new StatsComparisonInfo(pTotal, pDl, pUl, pct);
            }
        }

        var chartPoints = timeline.Select(b => new TrafficChartPoint(
            b.BucketStartLocal,
            b.Label,
            b.BytesReceived,
            b.BytesSent,
            IsSyntheticDemo: false,
            IsGap: b.IsGap,
            Precision: b.Precision)).ToArray();

        return new StatsQueryResult(
            request.Period,
            granularity,
            startLocal,
            endLocal,
            scopeLabel,
            totalDl,
            totalUl,
            peak,
            avg,
            activeBuckets.Length,
            gapCount,
            hasAnyData,
            hasMissingData,
            IsSyntheticDemo: false,
            timeline,
            chartPoints,
            history.Gaps,
            comparison,
            includedIds);
    }

    public static (DateTimeOffset StartLocal, DateTimeOffset EndLocal, DateTimeOffset? PrevStartLocal, DateTimeOffset? PrevEndLocal, StatsGranularity Granularity)
        ResolveRange(StatsQueryRequest request, TimeZoneInfo tz, DateTimeOffset? earliestBucketUtc)
    {
        var nowLocal = TimeZoneInfo.ConvertTime(request.NowUtc, tz);
        var today = nowLocal.Date;

        DateTimeOffset LocalOffset(DateTime d) => new(DateTime.SpecifyKind(d, DateTimeKind.Unspecified), tz.GetUtcOffset(d));

        return request.Period switch
        {
            StatsPeriod.Today => (
                LocalOffset(today),
                LocalOffset(today.AddDays(1)),
                LocalOffset(today.AddDays(-1)),
                LocalOffset(today),
                StatsGranularity.Hour),

            StatsPeriod.Yesterday => (
                LocalOffset(today.AddDays(-1)),
                LocalOffset(today),
                LocalOffset(today.AddDays(-2)),
                LocalOffset(today.AddDays(-1)),
                StatsGranularity.Hour),

            StatsPeriod.Last7Days => (
                LocalOffset(today.AddDays(-6)),
                LocalOffset(today.AddDays(1)),
                LocalOffset(today.AddDays(-13)),
                LocalOffset(today.AddDays(-6)),
                StatsGranularity.Day),

            StatsPeriod.Last30Days => (
                LocalOffset(today.AddDays(-29)),
                LocalOffset(today.AddDays(1)),
                LocalOffset(today.AddDays(-59)),
                LocalOffset(today.AddDays(-29)),
                StatsGranularity.Day),

            StatsPeriod.CurrentMonth => (
                LocalOffset(new DateTime(today.Year, today.Month, 1)),
                LocalOffset(new DateTime(today.Year, today.Month, 1).AddMonths(1)),
                LocalOffset(new DateTime(today.Year, today.Month, 1).AddMonths(-1)),
                LocalOffset(new DateTime(today.Year, today.Month, 1)),
                StatsGranularity.Day),

            StatsPeriod.PreviousMonth => (
                LocalOffset(new DateTime(today.Year, today.Month, 1).AddMonths(-1)),
                LocalOffset(new DateTime(today.Year, today.Month, 1)),
                LocalOffset(new DateTime(today.Year, today.Month, 1).AddMonths(-2)),
                LocalOffset(new DateTime(today.Year, today.Month, 1).AddMonths(-1)),
                StatsGranularity.Day),

            StatsPeriod.CurrentYear => (
                LocalOffset(new DateTime(today.Year, 1, 1)),
                LocalOffset(new DateTime(today.Year + 1, 1, 1)),
                LocalOffset(new DateTime(today.Year - 1, 1, 1)),
                LocalOffset(new DateTime(today.Year, 1, 1)),
                StatsGranularity.Month),

            StatsPeriod.PreviousYear => (
                LocalOffset(new DateTime(today.Year - 1, 1, 1)),
                LocalOffset(new DateTime(today.Year, 1, 1)),
                LocalOffset(new DateTime(today.Year - 2, 1, 1)),
                LocalOffset(new DateTime(today.Year - 1, 1, 1)),
                StatsGranularity.Month),

            StatsPeriod.AllHistory => ResolveAllHistory(today, earliestBucketUtc, tz),

            StatsPeriod.Custom => ResolveCustom(request, today, tz),

            _ => (
                LocalOffset(today.AddDays(-6)),
                LocalOffset(today.AddDays(1)),
                LocalOffset(today.AddDays(-13)),
                LocalOffset(today.AddDays(-6)),
                StatsGranularity.Day)
        };
    }

    private static (DateTimeOffset, DateTimeOffset, DateTimeOffset?, DateTimeOffset?, StatsGranularity)
        ResolveAllHistory(DateTime today, DateTimeOffset? earliestBucketUtc, TimeZoneInfo tz)
    {
        DateTimeOffset LocalOffset(DateTime d) => new(DateTime.SpecifyKind(d, DateTimeKind.Unspecified), tz.GetUtcOffset(d));
        var end = LocalOffset(today.AddDays(1));
        if (earliestBucketUtc is null)
        {
            return (LocalOffset(today.AddDays(-29)), end, null, null, StatsGranularity.Day);
        }

        var startDate = TimeZoneInfo.ConvertTime(earliestBucketUtc.Value, tz).Date;
        var spanDays = Math.Max(1, (today - startDate).TotalDays + 1);
        var granularity = spanDays <= 2 ? StatsGranularity.Hour : spanDays <= 120 ? StatsGranularity.Day : StatsGranularity.Month;
        if (granularity == StatsGranularity.Month)
        {
            startDate = new DateTime(startDate.Year, startDate.Month, 1);
        }
        return (LocalOffset(startDate), end, null, null, granularity);
    }

    private static (DateTimeOffset, DateTimeOffset, DateTimeOffset?, DateTimeOffset?, StatsGranularity)
        ResolveCustom(StatsQueryRequest request, DateTime today, TimeZoneInfo tz)
    {
        DateTimeOffset LocalOffset(DateTime d) => new(DateTime.SpecifyKind(d, DateTimeKind.Unspecified), tz.GetUtcOffset(d));
        var startDate = (request.CustomStartLocal?.Date ?? today.AddDays(-6));
        var endDateInclusive = (request.CustomEndLocal?.Date ?? today);
        if (endDateInclusive < startDate)
        {
            (startDate, endDateInclusive) = (endDateInclusive, startDate);
        }

        var endExclusive = endDateInclusive.AddDays(1);
        var days = Math.Max(1, (endExclusive - startDate).Days);
        var granularity = days <= 3 ? StatsGranularity.Hour : days <= 120 ? StatsGranularity.Day : StatsGranularity.Month;

        return (
            LocalOffset(startDate),
            LocalOffset(endExclusive),
            LocalOffset(startDate.AddDays(-days)),
            LocalOffset(startDate),
            granularity);
    }

    private static (TrafficBucketInfo[] Buckets, string[] IncludedIds, string ScopeLabel) FilterBuckets(
        IReadOnlyList<TrafficBucketInfo> allBuckets,
        StatsQueryRequest request)
    {
        if (allBuckets.Count == 0)
            return ([], [], "auto");

        if (!string.IsNullOrWhiteSpace(request.SpecificInterfaceId))
        {
            var matched = allBuckets
                .Where(b => string.Equals(b.InterfaceId, request.SpecificInterfaceId, StringComparison.OrdinalIgnoreCase))
                .ToArray();
            var label = matched.FirstOrDefault()?.InterfaceName ?? request.SpecificInterfaceId;
            return (matched, matched.Select(b => b.InterfaceId).Distinct(StringComparer.OrdinalIgnoreCase).ToArray(), label);
        }

        if (request.ManualInterfaceIds is { Count: > 0 })
        {
            var set = new HashSet<string>(request.ManualInterfaceIds, StringComparer.OrdinalIgnoreCase);
            var matched = allBuckets.Where(b => set.Contains(b.InterfaceId)).ToArray();
            var ids = matched.Select(b => b.InterfaceId).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            return (matched, ids, ids.Length == 1 ? matched.First().InterfaceName : "manual");
        }

        if (request.IncludeAllInterfaces)
        {
            var ids = allBuckets.Select(b => b.InterfaceId).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            return (allBuckets.ToArray(), ids, "all");
        }

        // Default anti-double-counting mode: reuse OctetLedger.Core selector (physical interfaces only).
        var physical = allBuckets
            .Where(b => OctetLedgerNetworkMonitor.IsPhysicalByEngine(b.InterfaceName, b.InterfaceDescription, b.InterfaceType))
            .ToArray();
        var chosen = physical.Length > 0 ? physical : allBuckets.ToArray();
        var chosenIds = chosen.Select(b => b.InterfaceId).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        return (chosen, chosenIds, physical.Length > 0 ? "auto_physical" : "fallback");
    }

    private static StatsTableBucket[] BuildTimeline(
        DateTimeOffset startLocal,
        DateTimeOffset endLocal,
        StatsGranularity granularity,
        TimeZoneInfo tz,
        CultureInfo culture,
        TrafficBucketInfo[] buckets,
        CollectionHistoryInfo history,
        DateTimeOffset nowUtc)
    {
        var nowLocal = TimeZoneInfo.ConvertTime(nowUtc, tz);
        var grouped = buckets
            .GroupBy(b => FloorToGranularity(TimeZoneInfo.ConvertTime(b.MinuteUtc, tz).DateTime, granularity))
            .ToDictionary(g => g.Key, g => g.ToArray());

        var rows = new List<StatsTableBucket>();
        var cursor = FloorToGranularity(startLocal.DateTime, granularity);
        var end = endLocal.DateTime;

        while (cursor < end)
        {
            var next = AdvanceByGranularity(cursor, granularity);
            var slotStartUtc = ToStartOfLocalDateTimeUtc(cursor, tz);
            var slotEndUtc = ToStartOfLocalDateTimeUtc(next, tz);
            var isFuture = cursor > nowLocal.DateTime;
            var isIncomplete = !isFuture && next > nowLocal.DateTime;

            var label = granularity switch
            {
                StatsGranularity.Hour => cursor.ToString(startLocal.Date == endLocal.AddSeconds(-1).Date ? "HH:mm" : "dd/MM HH:mm", culture),
                StatsGranularity.Day => cursor.ToString("dd/MM", culture),
                StatsGranularity.Month => cursor.ToString("MMM yyyy", culture),
                _ => cursor.ToString("dd/MM HH:mm", culture)
            };

            if (grouped.TryGetValue(cursor, out var slotBuckets) && slotBuckets.Length > 0)
            {
                var rx = slotBuckets.Sum(b => b.BytesReceived);
                var tx = slotBuckets.Sum(b => b.BytesSent);
                var hasRaw = slotBuckets.Any(b => !b.IsDailyArchive);
                var hasArchive = slotBuckets.Any(b => b.IsDailyArchive);
                var precision = hasRaw && hasArchive ? "mixed" : hasArchive ? "daily_archives" : "raw_intervals";
                var peak = slotBuckets.Max(b => b.PeakBytesPerSecond ??
                    (b.BytesReceived + b.BytesSent) / Math.Max(1.0, b.IntervalSeconds));
                var elapsed = Math.Max(1.0, (Math.Min(slotEndUtc.UtcTicks, nowUtc.UtcTicks) - slotStartUtc.UtcTicks) / (double)TimeSpan.TicksPerSecond);

                // Hourly precision cannot be recovered from daily-only archives.
                if (granularity == StatsGranularity.Hour && !hasRaw && hasArchive)
                {
                    rows.Add(new StatsTableBucket(
                        new DateTimeOffset(cursor, tz.GetUtcOffset(cursor)),
                        label, 0, 0, 0, 0, "daily_archives_only", IsGap: true, IsIncomplete: isIncomplete));
                }
                else
                {
                    rows.Add(new StatsTableBucket(
                        new DateTimeOffset(cursor, tz.GetUtcOffset(cursor)),
                        label, rx, tx, (rx + tx) / elapsed, peak, precision, IsGap: false, IsIncomplete: isIncomplete));
                }
            }
            else
            {
                var hasGapInSlot = isFuture ||
                    history.TrackingStartedUtc is null ||
                    slotEndUtc <= history.TrackingStartedUtc.Value ||
                    history.Gaps.Any(g =>
                        g.Reason is "unknown_collection_gap" or "unknown_coverage" or "no_active_interfaces" &&
                        g.StartUtc < slotEndUtc && (g.EndUtc is null || g.EndUtc.Value > slotStartUtc));

                rows.Add(new StatsTableBucket(
                    new DateTimeOffset(cursor, tz.GetUtcOffset(cursor)),
                    label, 0, 0, 0, 0,
                    isFuture ? "future" : hasGapInSlot ? "missing" : "no_traffic",
                    IsGap: isFuture || hasGapInSlot,
                    IsIncomplete: isIncomplete));
            }

            cursor = next;
        }

        return rows.ToArray();
    }

    private static DateTime FloorToGranularity(DateTime local, StatsGranularity granularity) => granularity switch
    {
        StatsGranularity.Minute => new DateTime(local.Year, local.Month, local.Day, local.Hour, local.Minute, 0, DateTimeKind.Unspecified),
        StatsGranularity.Hour => new DateTime(local.Year, local.Month, local.Day, local.Hour, 0, 0, DateTimeKind.Unspecified),
        StatsGranularity.Day => new DateTime(local.Year, local.Month, local.Day, 0, 0, 0, DateTimeKind.Unspecified),
        StatsGranularity.Month => new DateTime(local.Year, local.Month, 1, 0, 0, 0, DateTimeKind.Unspecified),
        _ => new DateTime(local.Year, local.Month, local.Day, 0, 0, 0, DateTimeKind.Unspecified)
    };

    private static DateTime AdvanceByGranularity(DateTime local, StatsGranularity granularity) => granularity switch
    {
        StatsGranularity.Minute => local.AddMinutes(1),
        StatsGranularity.Hour => local.AddHours(1),
        StatsGranularity.Day => local.AddDays(1),
        StatsGranularity.Month => local.AddMonths(1),
        _ => local.AddDays(1)
    };

    public static DateTimeOffset ToStartOfLocalDateUtc(DateTime localDate, TimeZoneInfo timeZone) =>
        ToStartOfLocalDateTimeUtc(localDate.Date, timeZone);

    private static DateTimeOffset ToStartOfLocalDateTimeUtc(DateTime localDateTime, TimeZoneInfo timeZone)
    {
        var boundary = DateTime.SpecifyKind(localDateTime, DateTimeKind.Unspecified);
        while (timeZone.IsInvalidTime(boundary))
        {
            boundary = boundary.AddMinutes(1);
        }
        var offset = timeZone.IsAmbiguousTime(boundary)
            ? timeZone.GetAmbiguousTimeOffsets(boundary).Max()
            : timeZone.GetUtcOffset(boundary);
        return new DateTimeOffset(boundary, offset).ToUniversalTime();
    }

    private static long FilterDirectionBytes(long rx, long tx, TrafficDirectionFilter direction) => direction switch
    {
        TrafficDirectionFilter.Download => rx,
        TrafficDirectionFilter.Upload => tx,
        _ => rx + tx
    };
}
