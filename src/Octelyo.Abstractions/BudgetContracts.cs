namespace Octelyo.Abstractions;

public sealed record BudgetDefinition(
    string Id,
    string Name,
    bool IsEnabled,
    long LimitBytes,
    BudgetDisplayUnit DisplayUnit,
    BudgetPeriodKind PeriodKind,
    int ResetDay,
    BudgetDirectionKind Direction,
    BudgetScopeKind ScopeKind,
    string? InterfaceId,
    string? InterfaceName,
    IReadOnlyList<int> ThresholdsPercent,
    bool NotificationsEnabled,
    int LimitRevision,
    DateTimeOffset CreatedUtc,
    DateTimeOffset UpdatedUtc);

public sealed record BudgetPeriodBounds(
    DateTimeOffset StartLocal,
    DateTimeOffset EndLocal,
    DateTimeOffset StartUtc,
    DateTimeOffset EndUtc);

public sealed record BudgetForecast(
    bool IsAvailable,
    long? ProjectedTotalBytes,
    double CoverageRatio,
    double ElapsedSeconds,
    double CoveredSeconds,
    double TotalPeriodSeconds,
    BudgetForecastConfidence Confidence,
    string ReasonCode,
    bool IsEstimate = true,
    long? EstimatedUnmeasuredPastBytes = null,
    bool IncludesDailyArchiveApproximation = false);

public sealed record BudgetEvaluation(
    BudgetDefinition Budget,
    BudgetPeriodBounds Period,
    long ConsumedBytes,
    long DownloadBytes,
    long UploadBytes,
    double UsagePercent,
    long RemainingBytes,
    long ExceededBytes,
    BudgetStatusKind Status,
    int? HighestCrossedThreshold,
    IReadOnlyList<int> CrossedThresholds,
    BudgetForecast Forecast,
    bool HasTrafficData,
    bool IsPartialData,
    DateTimeOffset EvaluatedAtUtc,
    bool IsSyntheticDemo = false,
    bool IsLimitExactlyReached = false,
    bool IsIndicativeRemaining = false);

public sealed record BudgetHistoryEntry(
    long Id,
    string BudgetId,
    string BudgetName,
    string EventKind,
    DateTimeOffset PeriodStartUtc,
    DateTimeOffset PeriodEndUtc,
    long ConsumedBytes,
    long LimitBytes,
    int? ThresholdPercent,
    bool IsPartialData,
    DateTimeOffset CreatedUtc);

public sealed record BudgetNotificationRecord(
    long Id,
    string BudgetId,
    DateTimeOffset PeriodStartUtc,
    DateTimeOffset PeriodEndUtc,
    int ThresholdPercent,
    int LimitRevision,
    long ConsumedBytes,
    long LimitBytes,
    string DeliveryChannel,
    string DeliveryStatus,
    string? Detail,
    DateTimeOffset CreatedUtc,
    int AttemptCount = 0,
    DateTimeOffset? NextAttemptUtc = null,
    DateTimeOffset? ExpiresUtc = null,
    DateTimeOffset? LastAttemptUtc = null);

public enum NotificationSeverity
{
    Info,
    Warning,
    Critical
}

public sealed record NotificationMessage(
    string Tag,
    string Title,
    string Body,
    NotificationSeverity Severity,
    DateTimeOffset TimestampUtc,
    DateTimeOffset? ExpiresAtUtc = null);

/// <summary>
/// Honest delivery states reflecting what the host OS actually confirms.
/// Acceptance by a shell API does NOT guarantee the user saw or read the notification.
/// </summary>
public enum NotificationDeliveryStatus
{
    /// <summary>OS API accepted the notification request; visual display and reading are not guaranteed.</summary>
    AcceptedBySystem,
    /// <summary>Native callback confirmed the notification was displayed on screen (does not prove reading).</summary>
    Displayed,
    /// <summary>Suppressed by user/app settings or OS focus/quiet mode (when detectable).</summary>
    SuppressedOrQuiet,
    /// <summary>Transient error eligible for bounded retry with backoff.</summary>
    TemporaryFailure,
    /// <summary>Notifications are unavailable on this OS or session (e.g. non-interactive Session 0).</summary>
    Unavailable,
    /// <summary>Permanent or non-retryable delivery failure.</summary>
    Failed,
    /// <summary>State cannot be confirmed (e.g. process interrupted between dispatch and acknowledgement).</summary>
    Unknown,
    /// <summary>Notification was intentionally dropped because it became obsolete or expired.</summary>
    Expired
}

public sealed record NotificationDeliveryResult(
    NotificationDeliveryStatus Status,
    string Channel,
    string? Detail = null);

public interface INotificationService
{
    string BackendName { get; }
    bool IsNativeSupported { get; }
    NotificationDeliveryResult Send(NotificationMessage message);
    NotificationDeliveryResult Send(NotificationMessage message, CancellationToken cancellationToken) => Send(message);
}

public static class BudgetUnitHelper
{
    public static double GetMultiplier(BudgetDisplayUnit unit) => unit switch
    {
        BudgetDisplayUnit.MiB => 1024.0 * 1024.0,
        BudgetDisplayUnit.GiB => 1024.0 * 1024.0 * 1024.0,
        BudgetDisplayUnit.TiB => 1024.0 * 1024.0 * 1024.0 * 1024.0,
        BudgetDisplayUnit.MB => 1_000_000.0,
        BudgetDisplayUnit.GB => 1_000_000_000.0,
        BudgetDisplayUnit.TB => 1_000_000_000_000.0,
        _ => 1024.0 * 1024.0 * 1024.0
    };

    public static bool TryConvertToBytes(double value, BudgetDisplayUnit unit, out long bytes)
    {
        bytes = 0;
        if (!double.IsFinite(value) || value <= 0) return false;
        var raw = value * GetMultiplier(unit);
        if (!double.IsFinite(raw) || raw < 1 || raw > 1e16) return false;
        bytes = (long)Math.Round(raw, MidpointRounding.AwayFromZero);
        return bytes > 0;
    }

    public static double ConvertFromBytes(long bytes, BudgetDisplayUnit unit) =>
        bytes / GetMultiplier(unit);

    public static IReadOnlyList<BudgetDisplayUnit> GetUnitsForSystem(UnitSystem system) =>
        system == UnitSystem.DecimalSi
            ? [BudgetDisplayUnit.MB, BudgetDisplayUnit.GB, BudgetDisplayUnit.TB]
            : [BudgetDisplayUnit.MiB, BudgetDisplayUnit.GiB, BudgetDisplayUnit.TiB];

    public static IReadOnlyList<int> NormalizeThresholds(IEnumerable<int>? raw)
    {
        if (raw is null) return [];
        return raw
            .Where(t => t is >= 1 and <= 1000)
            .Distinct()
            .OrderBy(t => t)
            .ToArray();
    }
}
