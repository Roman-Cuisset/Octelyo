using System.Diagnostics;
using Octelyo.Abstractions;

namespace Octelyo.Engine;

/// <summary>
/// Monotonic-clock instant traffic rate calculator suitable for live dashboard display
/// and reuse by the future M5 floating desktop widget.
/// Handles counter resets, sleep/hibernate jumps, interface disconnections, and interface switches
/// without ever returning negative values or confusing unavailable measurements with zero.
/// </summary>
public sealed class LiveTrafficRateService
{
    public const double DefaultMaxGapSeconds = 30.0;
    public const double DefaultMinSampleSeconds = 0.2;

    private readonly Lock sync = new();
    private readonly Func<long> getTimestamp;
    private readonly double maxGapSeconds;
    private readonly double minSampleSeconds;

    private readonly Dictionary<string, SampleEntry> previousByInterface = new(StringComparer.OrdinalIgnoreCase);

    public LiveTrafficRateService(
        Func<long>? monotonicTimestampProvider = null,
        double maxGapSeconds = DefaultMaxGapSeconds,
        double minSampleSeconds = DefaultMinSampleSeconds)
    {
        getTimestamp = monotonicTimestampProvider ?? Stopwatch.GetTimestamp;
        this.maxGapSeconds = Math.Max(5.0, maxGapSeconds);
        this.minSampleSeconds = Math.Max(0.05, minSampleSeconds);
    }

    public void Reset()
    {
        lock (sync)
        {
            previousByInterface.Clear();
        }
    }

    public IReadOnlyList<LiveRateSnapshot> Update(
        IReadOnlyList<NetworkInterfaceInfo> currentInterfaces,
        DateTimeOffset? wallClockUtc = null)
    {
        ArgumentNullException.ThrowIfNull(currentInterfaces);
        var nowTicks = getTimestamp();
        var nowUtc = wallClockUtc ?? DateTimeOffset.UtcNow;

        lock (sync)
        {
            var results = new List<LiveRateSnapshot>(currentInterfaces.Count);
            var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var iface in currentInterfaces)
            {
                if (!string.Equals(iface.Status, "Up", StringComparison.OrdinalIgnoreCase) ||
                    iface.Classification == InterfaceClassification.Loopback)
                {
                    continue;
                }

                seenIds.Add(iface.Id);

                if (!previousByInterface.TryGetValue(iface.Id, out var prev))
                {
                    previousByInterface[iface.Id] = new SampleEntry(iface.BytesReceived, iface.BytesSent, nowTicks);
                    results.Add(new LiveRateSnapshot(
                        iface.Id, iface.Name, 0, 0, nowUtc, 0, IsAvailable: false));
                    continue;
                }

                var elapsed = Stopwatch.GetElapsedTime(prev.Ticks, nowTicks).TotalSeconds;
                if (elapsed < minSampleSeconds)
                {
                    results.Add(new LiveRateSnapshot(
                        iface.Id, iface.Name, prev.LastDownloadBps, prev.LastUploadBps,
                        nowUtc, elapsed, IsAvailable: prev.HasValidRate));
                    continue;
                }

                if (elapsed > maxGapSeconds)
                {
                    // Sleep / hibernate / collector stall: re-baseline instead of averaging a long gap.
                    previousByInterface[iface.Id] = new SampleEntry(iface.BytesReceived, iface.BytesSent, nowTicks);
                    results.Add(new LiveRateSnapshot(
                        iface.Id, iface.Name, 0, 0, nowUtc, elapsed, IsAvailable: false, GapDetected: true));
                    continue;
                }

                if (iface.BytesReceived < prev.BytesReceived || iface.BytesSent < prev.BytesSent)
                {
                    // Driver restart or counter reset: re-baseline without negative spikes.
                    previousByInterface[iface.Id] = new SampleEntry(iface.BytesReceived, iface.BytesSent, nowTicks);
                    results.Add(new LiveRateSnapshot(
                        iface.Id, iface.Name, 0, 0, nowUtc, elapsed, IsAvailable: false, ResetDetected: true));
                    continue;
                }

                var dlBps = (iface.BytesReceived - prev.BytesReceived) / elapsed;
                var ulBps = (iface.BytesSent - prev.BytesSent) / elapsed;
                previousByInterface[iface.Id] = new SampleEntry(
                    iface.BytesReceived, iface.BytesSent, nowTicks, dlBps, ulBps, HasValidRate: true);

                results.Add(new LiveRateSnapshot(
                    iface.Id, iface.Name, Math.Max(0, dlBps), Math.Max(0, ulBps),
                    nowUtc, elapsed, IsAvailable: true));
            }

            // Drop interfaces that disappeared or went down so reconnection triggers a fresh baseline.
            var staleIds = previousByInterface.Keys.Where(id => !seenIds.Contains(id)).ToArray();
            foreach (var stale in staleIds)
            {
                previousByInterface.Remove(stale);
            }

            return results;
        }
    }

    public static (double DownloadBps, double UploadBps, bool IsAvailable) AggregateSelected(
        IReadOnlyList<LiveRateSnapshot> rates,
        IReadOnlyList<NetworkInterfaceInfo> interfaces,
        bool manualSelection,
        IReadOnlyList<string>? selectedInterfaceIds,
        string? preferredInterfaceId = null)
    {
        var eligibleIds = OctetLedgerNetworkMonitor.SelectIncludedInterfaceIds(
            interfaces, manualSelection, selectedInterfaceIds, preferredInterfaceId);

        if (eligibleIds.Count == 0)
            return (0, 0, false);

        var matching = rates.Where(r => eligibleIds.Contains(r.InterfaceId)).ToArray();
        if (matching.Length == 0 || matching.All(r => !r.IsAvailable))
            return (0, 0, false);

        var available = matching.Where(r => r.IsAvailable).ToArray();
        return (
            Math.Max(0, available.Sum(r => r.DownloadBytesPerSecond)),
            Math.Max(0, available.Sum(r => r.UploadBytesPerSecond)),
            true);
    }

    private sealed record SampleEntry(
        long BytesReceived,
        long BytesSent,
        long Ticks,
        double LastDownloadBps = 0,
        double LastUploadBps = 0,
        bool HasValidRate = false);
}
