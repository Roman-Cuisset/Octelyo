namespace Octelyo.Abstractions;

public interface IPlatformPaths
{
    string ProductName { get; }
    string DataDirectory { get; }
    string DatabasePath { get; }
    string AppsDatabasePath { get; }
    string BudgetsDatabasePath { get; }
    string SettingsPath { get; }
    string CollectorLogPath { get; }
    string CollectorLockPath { get; }
    string IpcEndpointName { get; }
}

public interface INetworkMonitor
{
    IReadOnlyList<NetworkInterfaceInfo> ReadInterfaces(bool includeFilterDuplicates = false);
    NetworkInterfaceInfo? SelectPrimary(IReadOnlyList<NetworkInterfaceInfo> interfaces, string? preferredInterfaceId = null);
    TrafficRateInfo CalculateRate(NetworkInterfaceInfo previous, NetworkInterfaceInfo current);
}

public interface ITrafficHistoryStore : IDisposable
{
    string DatabasePath { get; }
    TrafficSampleResult CollectCurrent(Func<IReadOnlyList<NetworkInterfaceInfo>> capture);
    IReadOnlyList<TrafficSummaryRow> ReadDailyReport(DateTimeOffset fromUtc, string? interfaceSelector = null, string? preferredInterfaceId = null, bool includeAllInterfaces = false);
    TrafficStoreSnapshot GetStatus();
    IntegrityCheckInfo CheckIntegrity();
    string Backup(string destinationPath);
}

public interface ISettingsStore
{
    AppSettings Load();
    AppSettings Update(Func<AppSettings, AppSettings> transform);
}

public interface ICollectorControl
{
    CollectorStatusInfo GetStatus();
    Task StartAsync(CancellationToken cancellationToken = default);
    Task StopAsync(CancellationToken cancellationToken = default);
}

public sealed record IpcRequest(string Command, string? PayloadJson = null, int ProtocolVersion = 1);
public sealed record IpcResponse(bool Ok, string? PayloadJson = null, string? Error = null, int ProtocolVersion = 1);

/// <summary>
/// Local-only inter-process transport contract between Octelyo.App and Octelyo.Collector.
/// Implementations must restrict access to the current OS user (Named Pipes on Windows,
/// Unix Domain Sockets with 0700 directory on Linux/macOS).
/// </summary>
public interface IIpcTransport : IAsyncDisposable
{
    string EndpointName { get; }
    Task<IpcResponse> SendAsync(IpcRequest request, CancellationToken cancellationToken = default);
}
