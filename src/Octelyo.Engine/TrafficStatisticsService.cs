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
    private sealed class SlotAccumulator
    {
        public long Rx;
        public long Tx;
        public double MaxPeak;
        public double MaxLongestIntervalSeconds;
        public bool HasRaw;
        public bool HasArchive;
        public int Count;
    }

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

        // Only query earliest bucket when AllHistory is requested (avoids unnecessary SQL round-trip).
        var earliestUtc = request.Period == StatsPeriod.AllHistory
            ? store.ReadEarliestBucketUtc()
            : null;
        var (startLocal, endLocal, prevStartLocal, prevEndLocal, granularity) =
            ResolveRange(request, tz, earliestUtc);

        var startUtc = ToStartOfLocalDateUtc(startLocal.DateTime, tz);
        var endUtc = ToStartOfLocalDateUtc(endLocal.DateTime, tz);
        if (endUtc <= startUtc) endUtc = startUtc.AddHours(1);

        var readFromUtc = prevStartLocal.HasValue
            ? ToStartOfLocalDateUtc(prevStartLocal.Value.DateTime, tz)
            : startUtc;

        DateTimeOffset? pStartUtc = prevStartLocal.HasValue ? ToStartOfLocalDateUtc(prevStartLocal.Value.DateTime, tz) : null;
        DateTimeOffset? pEndUtc = prevEndLocal.HasValue ? ToStartOfLocalDateUtc(prevEndLocal.Value.DateTime, tz) : null;

        var history = store.ReadCollectionHistory(startUtc, endUtc, tz);
        var adapters = store.ReadAdapters();

        var (primaryIds, fallbackIds, scopeLabel, allowFallback) = ResolveTargetAdapters(adapters, request);

        var slotMap = new Dictionary<DateTime, SlotAccumulator>();
        var matchedInterfaceIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long totalDl = 0;
        long totalUl = 0;
        int currentRowCount = 0;
        long prevDl = 0;
        long prevUl = 0;
        int prevRowCount = 0;

        void Accumulate(string ifaceId, DateTimeOffset ts, long rx, long tx, double intervalSeconds, double peakBps, double longestIntervalSeconds, bool isArchive)
        {
            matchedInterfaceIds.Add(ifaceId);
            if (ts >= startUtc && ts < endUtc)
            {
                currentRowCount++;
                totalDl += rx;
                totalUl += tx;
                var slotKey = FloorToGranularity(TimeZoneInfo.ConvertTime(ts, tz).DateTime, granularity);
                if (!slotMap.TryGetValue(slotKey, out var acc))
                {
                    acc = new SlotAccumulator();
                    slotMap.Add(slotKey, acc);
                }
                acc.Rx += rx;
                acc.Tx += tx;
                acc.Count++;
                if (isArchive) acc.HasArchive = true;
                else acc.HasRaw = true;
                var effPeak = peakBps > 0 ? peakBps : (rx + tx) / Math.Max(1.0, intervalSeconds);
                if (effPeak > acc.MaxPeak) acc.MaxPeak = effPeak;
                if (longestIntervalSeconds > acc.MaxLongestIntervalSeconds)
                    acc.MaxLongestIntervalSeconds = longestIntervalSeconds;
            }
            if (pStartUtc.HasValue && pEndUtc.HasValue && ts >= pStartUtc.Value && ts < pEndUtc.Value)
            {
                prevRowCount++;
                prevDl += rx;
                prevUl += tx;
            }
        }

        // Skip expanding zero-traffic spans inside stats sums — zero bytes never alter totals,
        // and we distinguish measured zeros from missing periods using ReadCollectionHistory / gaps!
        var includeDailyArchives = granularity != StatsGranularity.Hour;
        var streamed = store.StreamBucketsInRange(readFromUtc, endUtc, primaryIds, Accumulate, includeDailyArchives: includeDailyArchives, includeZeroTraffic: false);
        if (streamed == 0 && allowFallback && fallbackIds.Count > 0)
        {
            scopeLabel = "fallback";
            store.StreamBucketsInRange(readFromUtc, endUtc, fallbackIds, Accumulate, includeDailyArchives: includeDailyArchives, includeZeroTraffic: false);
        }

        var includedIds = matchedInterfaceIds.ToArray();
        if (!string.IsNullOrWhiteSpace(request.SpecificInterfaceId) && matchedInterfaceIds.Count > 0)
        {
            var matchedAdapter = adapters.FirstOrDefault(a =>
                string.Equals(a.InterfaceId, request.SpecificInterfaceId, StringComparison.OrdinalIgnoreCase));
            if (matchedAdapter is not null) scopeLabel = matchedAdapter.Name;
        }
        else if (request.ManualInterfaceIds is { Count: > 0 } && includedIds.Length == 1)
        {
            var matchedAdapter = adapters.FirstOrDefault(a =>
                string.Equals(a.InterfaceId, includedIds[0], StringComparison.OrdinalIgnoreCase));
            if (matchedAdapter is not null) scopeLabel = matchedAdapter.Name;
        }

        var timeline = BuildTimeline(startLocal, endLocal, granularity, tz, culture, slotMap, history, request.NowUtc);

        var activeBuckets = timeline.Where(t => !t.IsGap).ToArray();
        var gapCount = timeline.Count(t => t.IsGap);
        var hasAnyData = currentRowCount > 0;
        var hasMissingData = gapCount > 0 ||
            timeline.Any(t => string.Equals(t.Precision, "long_interval", StringComparison.Ordinal)) ||
            history.Gaps.Any(g =>
                g.Reason is "unknown_collection_gap" or "unknown_coverage" or "counter_reset" or "no_active_interfaces");

        var peak = activeBuckets.Length > 0
            ? activeBuckets.Max(b => (double)FilterDirectionBytes(b.BytesReceived, b.BytesSent, request.Direction))
            : 0.0;
        var totalForAvg = FilterDirectionBytes(totalDl, totalUl, request.Direction);
        var avg = activeBuckets.Length > 0 ? totalForAvg / (double)activeBuckets.Length : 0.0;

        StatsComparisonInfo? comparison = null;
        if (prevRowCount > 0 && pStartUtc.HasValue && pEndUtc.HasValue)
        {
            var pTotal = prevDl + prevUl;
            var curTotal = totalDl + totalUl;
            double? pct = pTotal > 0 ? (curTotal - pTotal) / (double)pTotal * 100.0 : null;
            comparison = new StatsComparisonInfo(pTotal, prevDl, prevUl, pct);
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

    private static (IReadOnlyList<string> PrimaryIds, IReadOnlyList<string> FallbackIds, string ScopeLabel, bool AllowFallback)
        ResolveTargetAdapters(
            IReadOnlyList<OctetLedgerTrafficHistoryStore.StoredAdapterMetadata> adapters,
            StatsQueryRequest request)
    {
        if (adapters.Count == 0)
            return ([], [], "auto", false);

        if (!string.IsNullOrWhiteSpace(request.SpecificInterfaceId))
        {
            var matched = adapters
                .Where(a => string.Equals(a.InterfaceId, request.SpecificInterfaceId, StringComparison.OrdinalIgnoreCase))
                .Select(a => a.InterfaceId)
                .ToArray();
            return (matched, [], request.SpecificInterfaceId, false);
        }

        if (request.ManualInterfaceIds is { Count: > 0 })
        {
            var set = new HashSet<string>(request.ManualInterfaceIds, StringComparer.OrdinalIgnoreCase);
            var matched = adapters
                .Where(a => set.Contains(a.InterfaceId))
                .Select(a => a.InterfaceId)
                .ToArray();
            return (matched, [], "manual", false);
        }

        if (request.IncludeAllInterfaces)
        {
            var allIds = adapters.Select(a => a.InterfaceId).ToArray();
            return (allIds, [], "all", false);
        }

        // Default anti-double-counting mode: reuse OctetLedger.Core selector (physical interfaces only).
        var physicalIds = adapters
            .Where(a => OctetLedgerNetworkMonitor.IsPhysicalByEngine(a.Name, a.Description, a.Type))
            .Select(a => a.InterfaceId)
            .ToArray();
        var allAdapterIds = adapters.Select(a => a.InterfaceId).ToArray();
        return physicalIds.Length > 0
            ? (physicalIds, allAdapterIds, "auto_physical", true)
            : (allAdapterIds, [], "fallback", false);
    }

    private static StatsTableBucket[] BuildTimeline(
        DateTimeOffset startLocal,
        DateTimeOffset endLocal,
        StatsGranularity granularity,
        TimeZoneInfo tz,
        CultureInfo culture,
        Dictionary<DateTime, SlotAccumulator> grouped,
        CollectionHistoryInfo history,
        DateTimeOffset nowUtc)
    {
        var nowLocal = TimeZoneInfo.ConvertTime(nowUtc, tz);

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

            if (grouped.TryGetValue(cursor, out var acc) && acc.Count > 0)
            {
                var rx = acc.Rx;
                var tx = acc.Tx;
                var hasRaw = acc.HasRaw;
                var hasArchive = acc.HasArchive;
                var isLongCatchUp = granularity == StatsGranularity.Hour && acc.MaxLongestIntervalSeconds > 3600.0;
                var precision = isLongCatchUp
                    ? "long_interval"
                    : hasRaw && hasArchive ? "mixed" : hasArchive ? "daily_archives" : "raw_intervals";
                var peak = acc.MaxPeak;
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
