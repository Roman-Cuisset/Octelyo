using System.Diagnostics;
using Octelyo.Abstractions;
using Octelyo.Engine;

namespace Octelyo.Engine.Tests;

public sealed class LiveRateAndUnitsTests
{
    [Fact]
    public void CalculatesMonotonicRatesAndDistinguishesUnavailableFromZero()
    {
        var fakeTicks = Stopwatch.Frequency * 100L;
        var service = new LiveTrafficRateService(() => fakeTicks, maxGapSeconds: 30, minSampleSeconds: 0.2);

        // First sample establishes baseline -> unavailable (NOT zero speed!).
        var first = service.Update([Wifi("wifi", 10_000, 2_000)]);
        var s0 = Assert.Single(first);
        Assert.False(s0.IsAvailable);
        Assert.Equal(0, s0.DownloadBytesPerSecond);

        // 1 second later, zero new bytes -> AVAILABLE and genuinely 0 B/s.
        fakeTicks += Stopwatch.Frequency;
        var zero = service.Update([Wifi("wifi", 10_000, 2_000)]);
        var s1 = Assert.Single(zero);
        Assert.True(s1.IsAvailable);
        Assert.Equal(0, s1.DownloadBytesPerSecond);
        Assert.Equal(0, s1.UploadBytesPerSecond);

        // 2 seconds later, +4000 rx, +1000 tx -> 2000 B/s down, 500 B/s up.
        fakeTicks += Stopwatch.Frequency * 2;
        var measured = service.Update([Wifi("wifi", 14_000, 3_000)]);
        var s2 = Assert.Single(measured);
        Assert.True(s2.IsAvailable);
        Assert.Equal(2_000, s2.DownloadBytesPerSecond, precision: 2);
        Assert.Equal(500, s2.UploadBytesPerSecond, precision: 2);
    }

    [Fact]
    public void CounterResetAndSleepGapRebaselineWithoutNegativeOrSpikedRates()
    {
        var fakeTicks = Stopwatch.Frequency * 10L;
        var service = new LiveTrafficRateService(() => fakeTicks, maxGapSeconds: 30, minSampleSeconds: 0.2);

        service.Update([Wifi("wifi", 500_000, 100_000)]);

        // Driver reset: counters dropped -> ResetDetected, unavailable, never negative.
        fakeTicks += Stopwatch.Frequency;
        var reset = Assert.Single(service.Update([Wifi("wifi", 1_000, 200)]));
        Assert.False(reset.IsAvailable);
        Assert.True(reset.ResetDetected);
        Assert.Equal(0, reset.DownloadBytesPerSecond);
        Assert.Equal(0, reset.UploadBytesPerSecond);

        // Normal sample after reset works cleanly.
        fakeTicks += Stopwatch.Frequency;
        var afterReset = Assert.Single(service.Update([Wifi("wifi", 6_000, 1_200)]));
        Assert.True(afterReset.IsAvailable);
        Assert.Equal(5_000, afterReset.DownloadBytesPerSecond, precision: 2);

        // Simulated sleep/hibernate (120s jump > 30s max gap) -> GapDetected, re-baseline.
        fakeTicks += Stopwatch.Frequency * 120;
        var afterSleep = Assert.Single(service.Update([Wifi("wifi", 50_000_000, 10_000_000)]));
        Assert.False(afterSleep.IsAvailable);
        Assert.True(afterSleep.GapDetected);
        Assert.Equal(0, afterSleep.DownloadBytesPerSecond);
    }

    [Fact]
    public void DisconnectedAdapterRebaselinesCleanlyOnReconnect()
    {
        var fakeTicks = Stopwatch.Frequency * 10L;
        var service = new LiveTrafficRateService(() => fakeTicks);

        service.Update([Wifi("wifi", 10_000, 5_000)]);
        fakeTicks += Stopwatch.Frequency;
        Assert.Empty(service.Update([Wifi("wifi", 10_000, 5_000) with { Status = "Down" }]));

        fakeTicks += Stopwatch.Frequency;
        var reconnected = Assert.Single(service.Update([Wifi("wifi", 99_000, 40_000)]));
        Assert.False(reconnected.IsAvailable);
    }

    [Fact]
    public void AggregateSelectedExcludesVpnAndHypervisorInAutoMode()
    {
        var now = DateTimeOffset.UtcNow;
        NetworkInterfaceInfo[] ifaces =
        [
            Wifi("wifi", 1000, 500),
            new("wg", "WireGuard", "WireGuard Tunnel", "Tunnel", "Up", 1_000_000_000, 900, 400, now, false, InterfaceClassification.VirtualVpn),
            new("hv", "vEthernet (WSL)", "Hyper-V Virtual Ethernet Adapter", "Ethernet", "Up", 1_000_000_000, 500, 500, now, false, InterfaceClassification.VirtualHypervisor)
        ];
        LiveRateSnapshot[] rates =
        [
            new("wifi", "Wi-Fi", 10_000, 2_000, now, 1, true),
            new("wg", "WireGuard", 9_500, 1_900, now, 1, true),
            new("hv", "vEthernet (WSL)", 3_000, 3_000, now, 1, true)
        ];

        var auto = LiveTrafficRateService.AggregateSelected(rates, ifaces, manualSelection: false, selectedInterfaceIds: null);
        Assert.True(auto.IsAvailable);
        Assert.Equal(10_000, auto.DownloadBps);
        Assert.Equal(2_000, auto.UploadBps);

        var manual = LiveTrafficRateService.AggregateSelected(rates, ifaces, manualSelection: true, selectedInterfaceIds: ["wg"]);
        Assert.True(manual.IsAvailable);
        Assert.Equal(9_500, manual.DownloadBps);
        Assert.Equal(1_900, manual.UploadBps);
    }

    private static NetworkInterfaceInfo Wifi(string id, long rx, long tx) =>
        new(id, "Wi-Fi", "Intel(R) Wi-Fi 6", "Wireless80211", "Up", 866_000_000, rx, tx,
            DateTimeOffset.UtcNow, true, InterfaceClassification.Physical);
}
