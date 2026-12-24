using Octelyo.Abstractions;

namespace Octelyo.Engine;

/// <summary>
/// Thread-safe, in-memory aggregator that rolls raw per-app TCP/UDP events into
/// minute-level buckets before flushing to SQLite.
/// Prevents per-event disk writes, handles VPN/unidentified byte separation honestly,
/// and tracks lost ETW events/buffers per minute interval.
/// </summary>
public sealed class AppTrafficAggregator
{
    private readonly Lock sync = new();
    private readonly Dictionary<(string AppKey, DateTimeOffset MinuteUtc), MutableBucket> pendingBuckets = new();
    private readonly Dictionary<DateTimeOffset, MutableInterval> pendingIntervals = new();
    private readonly Dictionary<string, RateAccumulator> liveRates = new(StringComparer.Ordinal);
    private readonly HashSet<string> seenApps = new(StringComparer.Ordinal);

    private long totalEventsProcessed;
    private long totalEventsLost;
    private long totalBuffersLost;
    private long totalUnidentifiedBytes;
    private bool hasVpnTraffic;
    private DateTimeOffset lastRateResetUtc = DateTimeOffset.UtcNow;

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
            seenApps.Add(identity.AppKey);

            var key = (identity.AppKey, minuteUtc);
            if (!pendingBuckets.TryGetValue(key, out var bucket))
            {
                bucket = new MutableBucket(identity, minuteUtc);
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

            if (!pendingIntervals.TryGetValue(minuteUtc, out var interval))
            {
                interval = new MutableInterval(minuteUtc);
                pendingIntervals[minuteUtc] = interval;
            }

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

            if (!liveRates.TryGetValue(identity.AppKey, out var rate))
            {
                rate = new RateAccumulator(identity.DisplayName);
                liveRates[identity.AppKey] = rate;
            }

            if (isSend) rate.BytesSent += bytes;
            else rate.BytesReceived += bytes;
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

            if (!pendingIntervals.TryGetValue(minuteUtc, out var interval))
            {
                interval = new MutableInterval(minuteUtc);
                pendingIntervals[minuteUtc] = interval;
            }

            if (eventsLostDelta > 0) interval.EventsLost += eventsLostDelta;
            if (buffersLostDelta > 0) interval.BuffersLost += buffersLostDelta;
            if (!string.IsNullOrWhiteSpace(noteCode)) interval.NoteCode = noteCode;

            foreach (var kvp in pendingBuckets)
            {
                if (kvp.Key.MinuteUtc == minuteUtc)
                {
                    kvp.Value.IsPartial = true;
                }
            }
        }
    }

    public AppFlushBatch Drain(DateTimeOffset nowUtc)
    {
        var currentUtc = nowUtc.ToUniversalTime().UtcDateTime;
        var currentMinuteUtc = new DateTimeOffset(currentUtc.Year, currentUtc.Month, currentUtc.Day, currentUtc.Hour, currentUtc.Minute, 0, TimeSpan.Zero);

        lock (sync)
        {
            if (pendingBuckets.Count == 0 && pendingIntervals.Count == 0)
            {
                return new AppFlushBatch([], []);
            }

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
                    b.IsPartial))
                .ToArray();

            var intervals = pendingIntervals.Values
                .Select(iv =>
                {
                    var state = iv.EventsLost > 0 || iv.BuffersLost > 0
                        ? AppMonitoringState.Partial
                        : AppMonitoringState.Active;
                    return new AppMonitoringIntervalInfo(
                        iv.MinuteUtc,
                        state,
                        iv.EventsLost,
                        iv.BuffersLost,
                        iv.VpnReceived,
                        iv.VpnSent,
                        iv.UnidentifiedReceived,
                        iv.UnidentifiedSent,
                        iv.NoteCode);
                })
                .ToArray();

            // Clear flushed buckets completely (DB upsert accumulates cleanly when a minute spans two flushes).
            pendingBuckets.Clear();
            pendingIntervals.Clear();
            _ = currentMinuteUtc;
            return new AppFlushBatch(buckets, intervals);
        }
    }

    public IReadOnlyList<AppLiveRateSnapshot> SnapshotAndResetRates(DateTimeOffset nowUtc)
    {
        lock (sync)
        {
            var elapsed = Math.Max(0.25, (nowUtc - lastRateResetUtc).TotalSeconds);
            lastRateResetUtc = nowUtc;
            if (liveRates.Count == 0) return [];

            var result = liveRates
                .Select(kvp => new AppLiveRateSnapshot(
                    kvp.Key,
                    kvp.Value.DisplayName,
                    kvp.Value.BytesReceived / elapsed,
                    kvp.Value.BytesSent / elapsed,
                    nowUtc,
                    IsAvailable: true))
                .OrderByDescending(r => r.DownloadBytesPerSecond + r.UploadBytesPerSecond)
                .ToArray();

            liveRates.Clear();
            return result;
        }
    }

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
            liveRates.Clear();
            seenApps.Clear();
            totalEventsProcessed = 0;
            totalEventsLost = 0;
            totalBuffersLost = 0;
            totalUnidentifiedBytes = 0;
            hasVpnTraffic = false;
            lastRateResetUtc = DateTimeOffset.UtcNow;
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
