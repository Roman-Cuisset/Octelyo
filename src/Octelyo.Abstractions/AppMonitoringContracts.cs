namespace Octelyo.Abstractions;

public enum AppMonitoringState
{
    Disabled,
    Active,
    ActiveNoData,
    InsufficientPrivileges,
    Partial,
    Unavailable,
    CollectorStopped,
    Error
}

public enum AppSortMode
{
    Total,
    Download,
    Upload,
    Share,
    Name
}

/// <summary>
/// Stable, non-PID-only identity for an application or system component.
/// No command lines, URLs, domains, DNS queries, or remote IP addresses are ever stored.
/// </summary>
public sealed record AppIdentityInfo(
    string AppKey,
    string DisplayName,
    string ExecutableName,
    string? ExecutablePath = null,
    string? Publisher = null,
    string Category = "Other",
    string? PackageFamilyName = null,
    bool IsSystemProcess = false,
    bool IsVpnProcess = false,
    bool IsUnidentified = false,
    bool IsHidden = false,
    bool IsVpnUncertain = false);

public sealed record AppTrafficBucket(
    AppIdentityInfo Identity,
    DateTimeOffset MinuteUtc,
    long BytesReceived,
    long BytesSent,
    long TcpBytesReceived,
    long TcpBytesSent,
    long UdpBytesReceived,
    long UdpBytesSent,
    bool IsPartial = false)
{
    public long TotalBytes => BytesReceived + BytesSent;
}

public sealed record AppMonitoringIntervalInfo(
    DateTimeOffset MinuteUtc,
    AppMonitoringState State,
    long EventsLost,
    long BuffersLost,
    long VpnBytesReceived,
    long VpnBytesSent,
    long UnidentifiedBytesReceived,
    long UnidentifiedBytesSent,
    string? NoteCode = null);

public sealed record AppFlushBatch(
    IReadOnlyList<AppTrafficBucket> Buckets,
    IReadOnlyList<AppMonitoringIntervalInfo> Intervals,
    long BatchId = 0);

public sealed record AppLiveRateSnapshot(
    string AppKey,
    string DisplayName,
    double DownloadBytesPerSecond,
    double UploadBytesPerSecond,
    DateTimeOffset CapturedAtUtc,
    bool IsAvailable);

public sealed record AppMonitoringStatusSnapshot(
    bool Enabled,
    AppMonitoringState State,
    string BackendName,
    bool HasRequiredPrivileges,
    int NativeErrorCode,
    string? StatusDetail,
    long EventsProcessed,
    long EventsLost,
    long BuffersLost,
    int TrackedApplications,
    DateTimeOffset? LastFlushUtc,
    bool HasVpnProcessTraffic,
    long UnidentifiedBytesTotal,
    long DecodeErrors = 0,
    long InvalidEvents = 0,
    long UnrecognizedEvents = 0,
    long TimestampFallbacks = 0,
    long OverflowDroppedEvents = 0);

public sealed record AppTrafficSummaryItem(
    string AppKey,
    string DisplayName,
    string ExecutableName,
    string? ExecutablePath,
    string? Publisher,
    string Category,
    long BytesReceived,
    long BytesSent,
    long TcpBytesReceived,
    long TcpBytesSent,
    long UdpBytesReceived,
    long UdpBytesSent,
    double ShareOfAttributedPercent,
    double DownloadRateBps,
    double UploadRateBps,
    bool RatesAvailable,
    bool IsSystemProcess,
    bool IsVpnProcess,
    bool IsUnidentified,
    bool IsHidden,
    bool IsPartial,
    bool IsSyntheticDemo,
    IReadOnlyList<double> SparklineSamples)
{
    public long TotalBytes => BytesReceived + BytesSent;
}

public sealed record AppTrafficQueryResult(
    StatsPeriod Period,
    DateTimeOffset StartLocal,
    DateTimeOffset EndLocal,
    AppMonitoringState State,
    bool IsSyntheticDemo,
    bool HasAnyData,
    bool HasPartialData,
    bool HasVpnProcessTraffic,
    long? GlobalPhysicalTotalBytes,
    long AttributedDownloadBytes,
    long AttributedUploadBytes,
    long VpnProcessDownloadBytes,
    long VpnProcessUploadBytes,
    long UnidentifiedDownloadBytes,
    long UnidentifiedUploadBytes,
    int ActiveIntervalCount,
    int PartialIntervalCount,
    IReadOnlyList<AppTrafficSummaryItem> Items,
    IReadOnlyList<TrafficChartPoint> TrendPoints,
    IReadOnlyList<AppMonitoringIntervalInfo> Intervals)
{
    public long AttributedTotalBytes => AttributedDownloadBytes + AttributedUploadBytes;
    public long VpnProcessTotalBytes => VpnProcessDownloadBytes + VpnProcessUploadBytes;
    public long UnidentifiedTotalBytes => UnidentifiedDownloadBytes + UnidentifiedUploadBytes;
}

public sealed record AppRetentionSummary(
    int RawMinutesArchived,
    int DailyRowsWritten,
    int DailyRowsPurged,
    int IntervalsPurged);

public sealed record AppStorageStats(
    string DatabasePath,
    long DatabaseBytes,
    int ApplicationCount,
    long MinuteRowCount,
    long DailyRowCount,
    long IntervalRowCount,
    DateTimeOffset? EarliestUtc,
    DateTimeOffset? LatestUtc);

/// <summary>
/// Cross-platform abstraction for per-application network traffic capture.
/// Implementations must be completely inactive (no capture sessions, threads, or polling) when disabled,
/// and must never record URLs, DNS queries, remote IPs, packet payloads, or command lines.
/// </summary>
public interface IAppTrafficCollector : IDisposable
{
    string BackendName { get; }
    bool IsSupported { get; }
    bool IsRunning { get; }
    bool HasRequiredPrivileges { get; }
    int NativeErrorCode { get; }
    AppMonitoringState State { get; }
    string? LastError { get; }

    bool StartCapture();
    void StopCapture();
    AppFlushBatch DrainPendingBatch(DateTimeOffset nowUtc);
    void ConfirmBatchPersisted(long batchId) { }
    void RequeueBatchAfterFailure(long batchId) { }
    AppMonitoringStatusSnapshot GetStatusSnapshot(bool enabled, DateTimeOffset? lastFlushUtc);
    IReadOnlyList<AppLiveRateSnapshot> GetCurrentRates(DateTimeOffset nowUtc);
}
