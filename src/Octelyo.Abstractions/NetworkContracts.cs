namespace Octelyo.Abstractions;

public enum InterfaceClassification
{
    Physical,
    VirtualVpn,
    VirtualHypervisor,
    Loopback,
    VirtualOther
}

public sealed record NetworkInterfaceInfo(
    string Id,
    string Name,
    string Description,
    string Type,
    string Status,
    long SpeedBitsPerSecond,
    long BytesReceived,
    long BytesSent,
    DateTimeOffset CapturedAt,
    bool IsPhysicalByEngine,
    InterfaceClassification Classification);

public sealed record TrafficSampleResult(
    int ObservedActiveInterfaces,
    int BaselinesCreated,
    long RawBytesReceivedAcrossAllObserved,
    long RawBytesSentAcrossAllObserved,
    DateTimeOffset CapturedAtUtc);

public sealed record TrafficRateInfo(
    string InterfaceId,
    double ReceivedBytesPerSecond,
    double SentBytesPerSecond)
{
    public double TotalBytesPerSecond => ReceivedBytesPerSecond + SentBytesPerSecond;
}

public sealed record TrafficSummaryRow(
    string Period,
    string InterfaceId,
    string InterfaceName,
    long BytesReceived,
    long BytesSent,
    double AverageBytesPerSecond,
    double PeakBytesPerSecond,
    double LongestIntervalSeconds,
    string InterfaceDescription,
    string InterfaceType,
    string Precision)
{
    public long TotalBytes => BytesReceived + BytesSent;
}

public sealed record TrafficStoreSnapshot(
    string DatabasePath,
    long DatabaseBytes,
    int TrackedInterfaces,
    long StoredMinutes,
    DateTimeOffset? LastCollectionUtc);

public sealed record CollectionGapInfo(
    DateTimeOffset StartUtc,
    DateTimeOffset? EndUtc,
    string Reason,
    string? InterfaceId,
    string? InterfaceName);

public enum CollectorState
{
    NotInstalled,
    Stopped,
    Starting,
    Running,
    Delayed,
    Error
}

public sealed record CollectorStatusInfo(
    CollectorState State,
    string Summary,
    DateTimeOffset? LastSuccessUtc = null,
    int ConsecutiveErrors = 0);

public sealed record IntegrityCheckInfo(bool IsHealthy, IReadOnlyList<string> Messages);
