using System.Diagnostics;
using Octelyo.Abstractions;

namespace Octelyo.Engine;

/// <summary>
/// Thread-safe, bounded, in-memory aggregator rolling per-app TCP/UDP events into minute buckets
/// with two-phase confirmed persistence, partial-interval inheritance, and non-destructive
/// multi-consumer live rate snapshots backed by a monotonic clock.
/// </summary>
public sealed class AppTrafficAggregator
{
    public const int DefaultMaxPendingBuckets = 8_192;
    public const int DefaultMaxPendingIntervals = 1_440;
    public const int DefaultMaxLiveRateApps = 2_048;
    public const int DefaultMaxSeenApps = 4_096;
    private const double MinRateSnapshotIntervalSeconds = 1.0;

    private readonly Lock sync = new();
    private readonly int maxPendingBuckets;
    private readonly int maxPendingIntervals;
    private readonly int maxLiveRateApps;
    private readonly int maxSeenApps;
    private readonly Func<long> monotonicTicks;

    private readonly Dictionary<(string AppKey, DateTimeOffset MinuteUtc), MutableBucket> pendingBuckets = new();
    private readonly Dictionary<DateTimeOffset, MutableInterval> pendingIntervals = new();
    private readonly HashSet<DateTimeOffset> partialMinutes = new();
    private readonly Dictionary<string, RateAccumulator> liveRateAccumulators = new(StringComparer.Ordinal);
    private readonly HashSet<string> seenApps = new(StringComparer.Ordinal);

    private readonly Dictionary<long, AppFlushBatch> inFlightBatches = new();
    private long nextBatchId = 1;

    private long totalEventsProcessed;
    private long totalEventsLost;
    private long totalBuffersLost;
    private long totalUnidentifiedBytes;
    private long overflowDroppedEvents;
    private bool hasVpnTraffic;

    private long lastRateSampleTicks;
    private IReadOnlyList<AppLiveRateSnapshot> cachedRateSnapshot = [];

    public AppTrafficAggregator(
        int maxPendingBuckets = DefaultMaxPendingBuckets,
        int maxPendingIntervals = DefaultMaxPendingIntervals,
        int maxLiveRateApps = DefaultMaxLiveRateApps,
        int maxSeenApps = DefaultMaxSeenApps,
        Func<long>? monotonicTimestampProvider = null)
    {
        this.maxPendingBuckets = Math.Max(16, maxPendingBuckets);
        this.maxPendingIntervals = Math.Max(16, maxPendingIntervals);
        this.maxLiveRateApps = Math.Max(16, maxLiveRateApps);
        this.maxSeenApps = Math.Max(16, maxSeenApps);
        monotonicTicks = monotonicTimestampProvider ?? Stopwatch.GetTimestamp;
        lastRateSampleTicks = monotonicTicks();
    }

    public int InFlightBatchCount
    {
        get { lock (sync) return inFlightBatches.Count; }
    }

    public long OverflowDroppedEvents
    {
        get { lock (sync) return overflowDroppedEvents; }
    }

    public void Record(
        AppIdentityInfo identity,
        long bytes,
        bool isSend,
        bool isUdp,
        DateTimeOffset timestampUtc)
    {
        if (bytes <= 0) return;

        var utc = timestampUtc.ToUniversalTime().UtcDateTime;
        var minuteUtc = new DateTimeOffset(utc.Year, utc.Month, utc.Day, utc.Hour, utc.Minute, 0, TimeSpan.Zero);

        lock (sync)
        {
            totalEventsProcessed++;
            if (seenApps.Count < maxSeenApps)
            {
                seenApps.Add(identity.AppKey);
            }

            var interval = GetOrCreateIntervalLocked(minuteUtc);
            var key = (identity.AppKey, minuteUtc);
            if (!pendingBuckets.TryGetValue(key, out var bucket))
            {
                if (pendingBuckets.Count >= maxPendingBuckets)
                {
                    overflowDroppedEvents++;
                    MarkMinutePartialLocked(minuteUtc, "aggregator_capacity_limit");
                    return;
                }
                bucket = new MutableBucket(identity, minuteUtc)
                {
                    IsPartial = partialMinutes.Contains(minuteUtc)
                };
                pendingBuckets[key] = bucket;
            }

            if (isSend)
            {
                bucket.BytesSent += bytes;
                if (isUdp) bucket.UdpSent += bytes;
                else bucket.TcpSent += bytes;
            }
            else
            {
                bucket.BytesReceived += bytes;
                if (isUdp) bucket.UdpReceived += bytes;
                else bucket.TcpReceived += bytes;
            }

            if (interval is not null)
            {
                if (identity.IsVpnProcess)
                {
                    hasVpnTraffic = true;
                    if (isSend) interval.VpnSent += bytes;
                    else interval.VpnReceived += bytes;
                }
                if (identity.IsUnidentified)
                {
                    totalUnidentifiedBytes += bytes;
                    if (isSend) interval.UnidentifiedSent += bytes;
                    else interval.UnidentifiedReceived += bytes;
                }
            }
            else if (identity.IsVpnProcess)
            {
                hasVpnTraffic = true;
            }
            else if (identity.IsUnidentified)
            {
                totalUnidentifiedBytes += bytes;
            }

            if (!liveRateAccumulators.TryGetValue(identity.AppKey, out var rate))
            {
                if (liveRateAccumulators.Count < maxLiveRateApps)
                {
                    rate = new RateAccumulator(identity.DisplayName);
                    liveRateAccumulators[identity.AppKey] = rate;
                }
            }
            if (rate is not null)
            {
                if (isSend) rate.BytesSent += bytes;
                else rate.BytesReceived += bytes;
            }
        }
    }

    public void RecordLossDelta(long eventsLostDelta, long buffersLostDelta, DateTimeOffset nowUtc, string? noteCode = null)
    {
        if (eventsLostDelta <= 0 && buffersLostDelta <= 0) return;

        var utc = nowUtc.ToUniversalTime().UtcDateTime;
        var minuteUtc = new DateTimeOffset(utc.Year, utc.Month, utc.Day, utc.Hour, utc.Minute, 0, TimeSpan.Zero);

        lock (sync)
        {
            if (eventsLostDelta > 0) totalEventsLost += eventsLostDelta;
            if (buffersLostDelta > 0) totalBuffersLost += buffersLostDelta;

            var interval = GetOrCreateIntervalLocked(minuteUtc);
            if (interval is not null)
            {
                if (eventsLostDelta > 0) interval.EventsLost += eventsLostDelta;
                if (buffersLostDelta > 0) interval.BuffersLost += buffersLostDelta;
                if (!string.IsNullOrWhiteSpace(noteCode)) interval.NoteCode = noteCode;
            }

            MarkMinutePartialLocked(minuteUtc, noteCode);
        }
    }

    /// <summary>
    /// Prepares a batch for transactional SQLite persistence while retaining it in memory
    /// until <see cref="ConfirmBatch"/> or <see cref="RequeueBatch"/> is called.
    /// Guarantees zero silent loss if SQLite fails or is temporarily locked.
    /// </summary>
    public AppFlushBatch Drain(DateTimeOffset nowUtc)
    {
        _ = nowUtc;
        lock (sync)
        {
            if (pendingBuckets.Count == 0 && pendingIntervals.Count == 0)
            {
                return new AppFlushBatch([], [], 0);
            }

            var batchId = nextBatchId++;
            var buckets = pendingBuckets.Values
                .Select(b => new AppTrafficBucket(
                    b.Identity,
                    b.MinuteUtc,
                    b.BytesReceived,
                    b.BytesSent,
                    b.TcpReceived,
                    b.TcpSent,
                    b.UdpReceived,
                    b.UdpSent,
                    b.IsPartial || partialMinutes.Contains(b.MinuteUtc)))
                .ToArray();

            var intervals = pendingIntervals.Values
                .Select(iv =>
                {
                    var isPartial = iv.EventsLost > 0 || iv.BuffersLost > 0 || partialMinutes.Contains(iv.MinuteUtc);
                    return new AppMonitoringIntervalInfo(
                        iv.MinuteUtc,
                        isPartial ? AppMonitoringState.Partial : AppMonitoringState.Active,
                        iv.EventsLost,
                        iv.BuffersLost,
                        iv.VpnReceived,
                        iv.VpnSent,
                        iv.UnidentifiedReceived,
                        iv.UnidentifiedSent,
                        iv.NoteCode);
                })
                .ToArray();

            var batch = new AppFlushBatch(buckets, intervals, batchId);
            pendingBuckets.Clear();
            pendingIntervals.Clear();
            inFlightBatches[batchId] = batch;
            return batch;
        }
    }

    /// <summary>
    /// Releases a previously prepared batch once SQLite persistence has committed.
    /// </summary>
    public void ConfirmBatch(long batchId)
    {
        if (batchId <= 0) return;
        lock (sync)
        {
            inFlightBatches.Remove(batchId);
            if (partialMinutes.Count > maxPendingIntervals)
            {
                var cutoff = partialMinutes.OrderBy(d => d).Take(partialMinutes.Count - maxPendingIntervals / 2).ToArray();
                foreach (var m in cutoff) partialMinutes.Remove(m);
            }
        }
    }

    /// <summary>
    /// Merges a failed batch back into pending buckets for retry on the next flush cycle.
    /// Respects bounded capacity caps and marks overflow honestly as partial.
    /// </summary>
    public void RequeueBatch(long batchId)
    {
        if (batchId <= 0) return;
        lock (sync)
        {
            if (!inFlightBatches.Remove(batchId, out var batch)) return;

            foreach (var b in batch.Buckets)
            {
                var key = (b.Identity.AppKey, b.MinuteUtc);
                if (!pendingBuckets.TryGetValue(key, out var existing))
                {
                    if (pendingBuckets.Count >= maxPendingBuckets)
                    {
                        overflowDroppedEvents++;
                        MarkMinutePartialLocked(b.MinuteUtc, "requeue_capacity_limit");
                        continue;
                    }
                    existing = new MutableBucket(b.Identity, b.MinuteUtc);
                    pendingBuckets[key] = existing;
                }

                existing.BytesReceived += b.BytesReceived;
                existing.BytesSent += b.BytesSent;
                existing.TcpReceived += b.TcpBytesReceived;
                existing.TcpSent += b.TcpBytesSent;
                existing.UdpReceived += b.UdpBytesReceived;
                existing.UdpSent += b.UdpBytesSent;
                existing.IsPartial |= b.IsPartial;
            }

            foreach (var iv in batch.Intervals)
            {
                var existingIv = GetOrCreateIntervalLocked(iv.MinuteUtc);
                if (existingIv is null) continue;
                existingIv.EventsLost += iv.EventsLost;
                existingIv.BuffersLost += iv.BuffersLost;
                existingIv.VpnReceived += iv.VpnBytesReceived;
                existingIv.VpnSent += iv.VpnBytesSent;
                existingIv.UnidentifiedReceived += iv.UnidentifiedBytesReceived;
                existingIv.UnidentifiedSent += iv.UnidentifiedBytesSent;
                existingIv.NoteCode ??= iv.NoteCode;
                if (iv.State == AppMonitoringState.Partial)
                {
                    MarkMinutePartialLocked(iv.MinuteUtc, iv.NoteCode);
                }
            }
        }
    }

    /// <summary>
    /// Returns a consistent, non-destructive live rate snapshot safe for multiple simultaneous
    /// consumers (e.g. Dashboard + future M5 Desktop Widget). Uses monotonic clock ticks and
    /// refreshes accumulators at most once per <see cref="MinRateSnapshotIntervalSeconds"/>.
    /// </summary>
    public IReadOnlyList<AppLiveRateSnapshot> GetCurrentRateSnapshot(DateTimeOffset nowUtc)
    {
        lock (sync)
        {
            var ticks = monotonicTicks();
            var elapsedSeconds = (ticks - lastRateSampleTicks) / (double)Stopwatch.Frequency;
            if (elapsedSeconds < MinRateSnapshotIntervalSeconds)
            {
                return cachedRateSnapshot;
            }

            lastRateSampleTicks = ticks;
            if (liveRateAccumulators.Count == 0)
            {
                cachedRateSnapshot = [];
                return cachedRateSnapshot;
            }

            cachedRateSnapshot = liveRateAccumulators
                .Select(kvp => new AppLiveRateSnapshot(
                    kvp.Key,
                    kvp.Value.DisplayName,
                    kvp.Value.BytesReceived / elapsedSeconds,
                    kvp.Value.BytesSent / elapsedSeconds,
                    nowUtc,
                    IsAvailable: true))
                .OrderByDescending(r => r.DownloadBytesPerSecond + r.UploadBytesPerSecond)
                .ToArray();

            liveRateAccumulators.Clear();
            return cachedRateSnapshot;
        }
    }

    public IReadOnlyList<AppLiveRateSnapshot> SnapshotAndResetRates(DateTimeOffset nowUtc) =>
        GetCurrentRateSnapshot(nowUtc);

    public (long EventsProcessed, long EventsLost, long BuffersLost, int TrackedApps, bool HasVpnTraffic, long UnidentifiedBytes) GetTotals()
    {
        lock (sync)
        {
            return (totalEventsProcessed, totalEventsLost, totalBuffersLost, seenApps.Count, hasVpnTraffic, totalUnidentifiedBytes);
        }
    }

    public void Reset()
    {
        lock (sync)
        {
            pendingBuckets.Clear();
            pendingIntervals.Clear();
            partialMinutes.Clear();
            liveRateAccumulators.Clear();
            seenApps.Clear();
            inFlightBatches.Clear();
            cachedRateSnapshot = [];
            totalEventsProcessed = 0;
            totalEventsLost = 0;
            totalBuffersLost = 0;
            totalUnidentifiedBytes = 0;
            overflowDroppedEvents = 0;
            hasVpnTraffic = false;
            lastRateSampleTicks = monotonicTicks();
        }
    }

    private MutableInterval? GetOrCreateIntervalLocked(DateTimeOffset minuteUtc)
    {
        if (pendingIntervals.TryGetValue(minuteUtc, out var interval))
        {
            return interval;
        }
        if (pendingIntervals.Count >= maxPendingIntervals)
        {
            overflowDroppedEvents++;
            return null;
        }
        interval = new MutableInterval(minuteUtc);
        pendingIntervals[minuteUtc] = interval;
        return interval;
    }

    private void MarkMinutePartialLocked(DateTimeOffset minuteUtc, string? noteCode)
    {
        partialMinutes.Add(minuteUtc);
        if (pendingIntervals.TryGetValue(minuteUtc, out var iv) && !string.IsNullOrWhiteSpace(noteCode))
        {
            iv.NoteCode ??= noteCode;
        }
        foreach (var kvp in pendingBuckets)
        {
            if (kvp.Key.MinuteUtc == minuteUtc)
            {
                kvp.Value.IsPartial = true;
            }
        }
    }

    private sealed class MutableBucket(AppIdentityInfo identity, DateTimeOffset minuteUtc)
    {
        public AppIdentityInfo Identity { get; } = identity;
        public DateTimeOffset MinuteUtc { get; } = minuteUtc;
        public long BytesReceived;
        public long BytesSent;
        public long TcpReceived;
        public long TcpSent;
        public long UdpReceived;
        public long UdpSent;
        public bool IsPartial;
    }

    private sealed class MutableInterval(DateTimeOffset minuteUtc)
    {
        public DateTimeOffset MinuteUtc { get; } = minuteUtc;
        public long EventsLost;
        public long BuffersLost;
        public long VpnReceived;
        public long VpnSent;
        public long UnidentifiedReceived;
        public long UnidentifiedSent;
        public string? NoteCode;
    }

    private sealed class RateAccumulator(string displayName)
    {
        public string DisplayName { get; } = displayName;
        public long BytesReceived;
        public long BytesSent;
    }
}
