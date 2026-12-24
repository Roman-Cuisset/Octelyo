namespace Octelyo.Abstractions;

public sealed record TrafficBucketInfo(
    string InterfaceId,
    string InterfaceName,
    DateTimeOffset MinuteUtc,
    long BytesReceived,
    long BytesSent,
    double IntervalSeconds,
    double? PeakBytesPerSecond,
    double? LongestIntervalSeconds,
    string InterfaceDescription,
    string InterfaceType,
    bool IsDailyArchive)
{
    public string Precision => IsDailyArchive ? "daily_archives" : "raw_intervals";
}

public sealed record TrackedInterfaceInfo(
    string Id,
    string Name,
    string Description,
    string Type,
    string Status,
    long SpeedBitsPerSecond,
    InterfaceClassification Classification,
    bool IsPhysicalByEngine,
    bool IsIncludedInTotal,
    string ReasonCode);

public sealed record LiveRateSnapshot(
    string InterfaceId,
    string InterfaceName,
    double DownloadBytesPerSecond,
    double UploadBytesPerSecond,
    DateTimeOffset CapturedAtUtc,
    double ElapsedSeconds,
    bool IsAvailable,
    bool ResetDetected = false,
    bool GapDetected = false)
{
    public double TotalBytesPerSecond => DownloadBytesPerSecond + UploadBytesPerSecond;
}

public sealed record CollectionHistoryInfo(
    DateTimeOffset? LastSuccessUtc,
    IReadOnlyList<CollectionGapInfo> Gaps,
    DateTimeOffset? TrackingStartedUtc,
    DateTimeOffset? RawHistoryFromUtc);

public sealed record RetentionSummary(int RawMinutesArchived, int DailyRowsWritten);

public sealed record CollectorIpcSnapshot(
    CollectorState State,
    string Version,
    string EngineVersion,
    int ProcessId,
    string DataDirectory,
    string DatabasePath,
    long DatabaseBytes,
    int TrackedInterfaces,
    long StoredMinutes,
    DateTimeOffset? LastSuccessUtc,
    int ConsecutiveErrors,
    string? LastError,
    bool IsCollecting,
    int IntervalSeconds,
    int ActivePhysicalInterfaceCount,
    string? PrimaryInterfaceName,
    double DownloadBytesPerSecond,
    double UploadBytesPerSecond,
    bool RatesAvailable);

public sealed record WidgetIpcSnapshot(
    bool IsRunning,
    bool IsPaused,
    double DownloadBytesPerSecond,
    double UploadBytesPerSecond,
    bool RatesAvailable);

public sealed record StatsQueryRequest(
    StatsPeriod Period,
    DateTimeOffset NowUtc,
    DateTimeOffset? CustomStartLocal = null,
    DateTimeOffset? CustomEndLocal = null,
    string? SpecificInterfaceId = null,
    IReadOnlyList<string>? ManualInterfaceIds = null,
    bool IncludeAllInterfaces = false,
    TrafficDirectionFilter Direction = TrafficDirectionFilter.Total);

public sealed record StatsComparisonInfo(
    long PreviousTotalBytes,
    long PreviousDownloadBytes,
    long PreviousUploadBytes,
    double? PercentDeltaTotal);

public sealed record StatsTableBucket(
    DateTimeOffset BucketStartLocal,
    string Label,
    long BytesReceived,
    long BytesSent,
    double AverageBytesPerSecond,
    double PeakBytesPerSecond,
    string Precision,
    bool IsGap,
    bool IsIncomplete)
{
    public long TotalBytes => BytesReceived + BytesSent;
}

public sealed record StatsQueryResult(
    StatsPeriod Period,
    StatsGranularity Granularity,
    DateTimeOffset StartLocal,
    DateTimeOffset EndLocal,
    string InterfaceScopeLabel,
    long TotalDownloadBytes,
    long TotalUploadBytes,
    double PeakBucketBytes,
    double AverageBucketBytes,
    int ActiveBucketCount,
    int GapBucketCount,
    bool HasAnyData,
    bool HasMissingData,
    bool IsSyntheticDemo,
    IReadOnlyList<StatsTableBucket> Buckets,
    IReadOnlyList<TrafficChartPoint> ChartPoints,
    IReadOnlyList<CollectionGapInfo> Gaps,
    StatsComparisonInfo? Comparison,
    IReadOnlyList<string> IncludedInterfaceIds)
{
    public long TotalBytes => TotalDownloadBytes + TotalUploadBytes;
}

public sealed record OctetLedgerImportPreview(
    string SourcePath,
    bool IsValid,
    int SourceSchemaVersion,
    int SourceInterfaces,
    long SourceMinuteRows,
    long SourceDailyArchiveRows,
    long ExactDuplicateMinutes,
    long ExactDuplicateDays,
    long AmbiguousOverlappingMinutes,
    long NewMinuteRowsToImport,
    long NewDailyRowsToImport,
    DateTimeOffset? SourceEarliestUtc,
    DateTimeOffset? SourceLatestUtc,
    IReadOnlyList<string> Warnings,
    string? Error = null,
    long AmbiguousOverlappingDays = 0,
    long ConflictingMinutes = 0,
    long ConflictingDays = 0,
    long InvalidOrOrphanRows = 0,
    string? SourceFingerprint = null,
    bool SourceHasWal = false);

public sealed record OctetLedgerImportResult(
    bool Succeeded,
    string? BackupPath,
    long ImportedMinutes,
    long ImportedDailyRows,
    long SkippedDuplicates,
    long SkippedAmbiguous,
    string? Error = null,
    long SkippedConflicts = 0,
    long SkippedInvalid = 0,
    bool CommittedBeforeFailure = false,
    string? RecoveryGuidance = null);
