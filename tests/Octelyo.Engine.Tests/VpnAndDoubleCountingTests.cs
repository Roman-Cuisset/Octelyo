using Octelyo.Abstractions;
using Octelyo.Engine;
using OctetLedger.Core;

namespace Octelyo.Engine.Tests;

public sealed class VpnAndDoubleCountingTests : IDisposable
{
    private readonly string tempDir = Path.Combine(Path.GetTempPath(), $"octelyo-vpn-{Guid.NewGuid():N}");

    public VpnAndDoubleCountingTests()
    {
        Directory.CreateDirectory(tempDir);
    }

    [Theory]
    [InlineData("Ethernet", "Realtek PCIe GbE Family Controller", "Ethernet", true, InterfaceClassification.Physical)]
    [InlineData("Wi-Fi", "Intel(R) Wireless-AC 9560 160MHz", "Wireless80211", true, InterfaceClassification.Physical)]
    [InlineData("WireGuard", "WireGuard Tunnel", "Tunnel", false, InterfaceClassification.VirtualVpn)]
    [InlineData("wg-office", "WireGuard Tunnel", "Ethernet", false, InterfaceClassification.VirtualVpn)]
    [InlineData("Tailscale", "Tailscale Tunnel", "53", false, InterfaceClassification.VirtualVpn)]
    [InlineData("OpenVPN", "TAP-Windows Adapter V9", "Ethernet", false, InterfaceClassification.VirtualVpn)]
    [InlineData("OpenVPN DCO", "OpenVPN Data Channel Offload", "Ethernet", false, InterfaceClassification.VirtualVpn)]
    [InlineData("vEthernet (Default Switch)", "Hyper-V Virtual Ethernet Adapter", "Ethernet", false, InterfaceClassification.VirtualHypervisor)]
    [InlineData("vEthernet (WSL (Hyper-V firewall))", "Hyper-V Virtual Ethernet Adapter #2", "Ethernet", false, InterfaceClassification.VirtualHypervisor)]
    [InlineData("Loopback Pseudo-Interface 1", "Software Loopback Interface 1", "Loopback", false, InterfaceClassification.Loopback)]
    [InlineData("Bluetooth", "Bluetooth Device (Personal Area Network)", "Ethernet", false, InterfaceClassification.VirtualOther)]
    [InlineData("Teredo", "Microsoft Teredo Tunneling Adapter", "Tunnel", false, InterfaceClassification.VirtualVpn)]
    public void ClassifiesStandardPhysicalVpnHypervisorAndLoopbackAdapters(
        string name, string description, string type, bool expectedPhysical, InterfaceClassification expectedClass)
    {
        Assert.Equal(expectedPhysical, OctetLedgerNetworkMonitor.IsPhysicalByEngine(name, description, type));
        Assert.Equal(expectedClass, OctetLedgerNetworkMonitor.Classify(name, description, type));
    }

    [Fact]
    public void ClassifiesUnixAlphanumericVpnAndVirtualPrefixesViaV0130()
    {
        // OctetLedger.Core v0.13.0 NetworkInterfaceClassifier resolves Unix alphanumeric names
        // (tailscale0, wg0, utun3, openvpn0, docker0, veth*, br-*) even when type == "Ethernet".
        Assert.False(OctetLedgerNetworkMonitor.IsPhysicalByEngine("tailscale0", "tailscale0", "Ethernet"));
        Assert.Equal(InterfaceClassification.VirtualVpn, OctetLedgerNetworkMonitor.Classify("tailscale0", "tailscale0", "Ethernet"));
        Assert.False(OctetLedgerNetworkMonitor.IsPhysicalByEngine("wg0", "wg0", "Ethernet"));
        Assert.False(OctetLedgerNetworkMonitor.IsPhysicalByEngine("utun3", "utun3", "Ethernet"));
        Assert.False(OctetLedgerNetworkMonitor.IsPhysicalByEngine("openvpn0", "openvpn0", "Ethernet"));
        Assert.False(OctetLedgerNetworkMonitor.IsPhysicalByEngine("docker0", "docker0", "Ethernet"));
        Assert.Equal(InterfaceClassification.VirtualHypervisor, OctetLedgerNetworkMonitor.Classify("docker0", "docker0", "Ethernet"));
        Assert.False(OctetLedgerNetworkMonitor.IsPhysicalByEngine("tailscale0", "tailscale0", "53"));
        Assert.False(OctetLedgerNetworkMonitor.IsPhysicalByEngine("Tailscale", "Tailscale Tunnel", "53"));
    }

    [Fact]
    public void FullTunnelAndNestedVpnsNeverDoubleCountInDefaultReports()
    {
        var dbPath = Path.Combine(tempDir, "nested-vpn.db");
        var t0 = new DateTimeOffset(2026, 12, 24, 10, 0, 0, TimeSpan.Zero);
        var t1 = t0.AddMinutes(1);

        using var store = new OctetLedgerTrafficHistoryStore(dbPath);
        store.CollectCurrent(() =>
        [
            Adapter("wifi", "Wi-Fi", "Intel Wi-Fi 6", "Wireless80211", 0, 0, t0),
            Adapter("ovpn", "OpenVPN", "TAP-Windows Adapter V9", "Ethernet", 0, 0, t0),
            Adapter("wg", "WireGuard", "WireGuard Tunnel", "Tunnel", 0, 0, t0),
            Adapter("ts", "Tailscale", "Tailscale Tunnel", "53", 0, 0, t0),
            Adapter("hv", "vEthernet (Default Switch)", "Hyper-V Virtual Ethernet Adapter", "Ethernet", 0, 0, t0),
            Adapter("lo", "Loopback", "Software Loopback Interface 1", "Loopback", 0, 0, t0)
        ]);

        var sample = store.CollectCurrent(() =>
        [
            Adapter("wifi", "Wi-Fi", "Intel Wi-Fi 6", "Wireless80211", 110_000, 22_000, t1), // includes VPN overhead
            Adapter("ovpn", "OpenVPN", "TAP-Windows Adapter V9", "Ethernet", 104_000, 20_500, t1),
            Adapter("wg", "WireGuard", "WireGuard Tunnel", "Tunnel", 100_000, 20_000, t1),
            Adapter("ts", "Tailscale", "Tailscale Tunnel", "53", 100_000, 20_000, t1),
            Adapter("hv", "vEthernet (Default Switch)", "Hyper-V Virtual Ethernet Adapter", "Ethernet", 50_000, 50_000, t1),
            Adapter("lo", "Loopback", "Software Loopback Interface 1", "Loopback", 999_999, 999_999, t1)
        ]);

        // Important audit behavior: raw CollectionResult sums ALL observed active non-loopback adapters.
        Assert.Equal(5, sample.ObservedActiveInterfaces); // loopback excluded at collect time
        Assert.Equal(464_000, sample.RawBytesReceivedAcrossAllObserved);

        // Default report MUST include ONLY physical Wi-Fi (no double counting of VPNs or Hyper-V!).
        var defaultReport = store.ReadDailyReport(t0.AddHours(-1));
        var onlyRow = Assert.Single(defaultReport);
        Assert.Equal("wifi", onlyRow.InterfaceId);
        Assert.Equal(110_000, onlyRow.BytesReceived);
        Assert.Equal(22_000, onlyRow.BytesSent);

        // Explicit all-interfaces view keeps every stored adapter separate (never merged).
        var allRows = store.ReadDailyReport(t0.AddHours(-1), includeAllInterfaces: true);
        Assert.Equal(5, allRows.Count);
        Assert.DoesNotContain(allRows, r => r.InterfaceId == "lo");
    }

    [Fact]
    public void SimultaneousPhysicalAdaptersAreKeptSeparateAndNotLostOnSwitch()
    {
        var dbPath = Path.Combine(tempDir, "dual-physical.db");
        var t0 = new DateTimeOffset(2026, 12, 24, 11, 0, 0, TimeSpan.Zero);
        var t1 = t0.AddMinutes(1);
        var t2 = t1.AddMinutes(1);

        using var store = new OctetLedgerTrafficHistoryStore(dbPath);
        store.CollectCurrent(() =>
        [
            Adapter("wifi", "Wi-Fi", "Intel Wi-Fi", "Wireless80211", 1000, 500, t0),
            Adapter("eth", "Ethernet", "Realtek PCIe GbE Family Controller", "Ethernet", 2000, 1000, t0)
        ]);
        store.CollectCurrent(() =>
        [
            Adapter("wifi", "Wi-Fi", "Intel Wi-Fi", "Wireless80211", 6000, 1500, t1),
            Adapter("eth", "Ethernet", "Realtek PCIe GbE Family Controller", "Ethernet", 12000, 3000, t1)
        ]);
        // Wi-Fi goes down; VPN activates on Ethernet
        store.CollectCurrent(() =>
        [
            Adapter("wifi", "Wi-Fi", "Intel Wi-Fi", "Wireless80211", 6000, 1500, t2) with { Status = "Down" },
            Adapter("eth", "Ethernet", "Realtek PCIe GbE Family Controller", "Ethernet", 22000, 5000, t2),
            Adapter("wg", "WireGuard", "WireGuard Tunnel", "Tunnel", 9000, 1800, t2)
        ]);

        var report = store.ReadDailyReport(t0.AddHours(-1));
        Assert.Equal(2, report.Count);
        Assert.Equal(5000, report.Single(r => r.InterfaceId == "wifi").BytesReceived);
        Assert.Equal(20000, report.Single(r => r.InterfaceId == "eth").BytesReceived);
    }

    [Fact]
    public void CounterResetDoesNotProduceNegativeOrInflatedTraffic()
    {
        var dbPath = Path.Combine(tempDir, "counter-reset.db");
        var t0 = new DateTimeOffset(2026, 12, 24, 12, 0, 0, TimeSpan.Zero);
        var t1 = t0.AddMinutes(1);
        var t2 = t1.AddMinutes(1);

        using var store = new OctetLedgerTrafficHistoryStore(dbPath);
        store.CollectCurrent(() => [Adapter("wifi", "Wi-Fi", "Intel Wi-Fi", "Wireless80211", 50_000, 10_000, t0)]);
        // Simulated driver restart / counter reset
        var resetSample = store.CollectCurrent(() => [Adapter("wifi", "Wi-Fi", "Intel Wi-Fi", "Wireless80211", 1_000, 200, t1)]);
        Assert.Equal(0, resetSample.RawBytesReceivedAcrossAllObserved);
        Assert.Equal(0, resetSample.RawBytesSentAcrossAllObserved);

        var nextSample = store.CollectCurrent(() => [Adapter("wifi", "Wi-Fi", "Intel Wi-Fi", "Wireless80211", 3_500, 700, t2)]);
        Assert.Equal(2_500, nextSample.RawBytesReceivedAcrossAllObserved);
        Assert.Equal(500, nextSample.RawBytesSentAcrossAllObserved);
    }

    [Fact]
    public void LiveHostAdaptersReadOnlyProbeSelectsPhysicalOverVpnAndHyperV()
    {
        var monitor = new OctetLedgerNetworkMonitor();
        var interfaces = monitor.ReadInterfaces(includeFilterDuplicates: false);

        Assert.NotEmpty(interfaces);
        var primary = monitor.SelectPrimary(interfaces);
        if (primary is not null)
        {
            Assert.True(primary.IsPhysicalByEngine);
            Assert.Equal(InterfaceClassification.Physical, primary.Classification);
            Assert.DoesNotContain("Tailscale", primary.Description, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Hyper-V", primary.Description, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Loopback", primary.Description, StringComparison.OrdinalIgnoreCase);
        }

        // Verify Tailscale / Hyper-V, if present on this host, are NOT classified as physical.
        foreach (var adapter in interfaces.Where(i =>
                     i.Description.Contains("Tailscale", StringComparison.OrdinalIgnoreCase) ||
                     i.Description.Contains("Hyper-V", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(i.Type, "Loopback", StringComparison.OrdinalIgnoreCase)))
        {
            Assert.False(adapter.IsPhysicalByEngine, $"Adapter '{adapter.Name}' ({adapter.Description}, {adapter.Type}) should not be physical.");
        }
    }

    [Fact]
    public void CollapsesFilterDriverDuplicateSuffixes()
    {
        var now = DateTimeOffset.UtcNow;
        var list = new[]
        {
            Adapter("a", "Wi-Fi", "Intel Wi-Fi", "Wireless80211", 1000, 500, now),
            Adapter("b", "Wi-Fi-Npcap Packet Driver (NPCAP)-0000", "Intel Wi-Fi-Npcap", "Wireless80211", 1000, 500, now),
            Adapter("c", "Wi-Fi-QoS Packet Scheduler-0000", "Intel Wi-Fi-QoS", "Wireless80211", 1000, 500, now),
            Adapter("d", "Wi-Fi-WFP Native MAC Layer LightWeight Filter-0000", "Intel Wi-Fi-WFP", "Wireless80211", 1000, 500, now)
        };

        var distinct = OctetLedgerNetworkMonitor.CollapseFilterDuplicates(list);
        Assert.Single(distinct);
        Assert.Equal("Wi-Fi", distinct[0].Name);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
        catch (IOException) { }
    }

    private static NetworkInterfaceInfo Adapter(
        string id, string name, string description, string type, long rx, long tx, DateTimeOffset at) =>
        new(id, name, description, type, "Up", 1_000_000_000, rx, tx, at,
            OctetLedgerNetworkMonitor.IsPhysicalByEngine(name, description, type),
            OctetLedgerNetworkMonitor.Classify(name, description, type));
}
