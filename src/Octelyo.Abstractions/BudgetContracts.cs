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
    bool IsEstimate = true);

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
    bool IsSyntheticDemo = false);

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
    DateTimeOffset CreatedUtc);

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
    DateTimeOffset TimestampUtc);

public enum NotificationDeliveryStatus
{
    Delivered,
    SuppressedOrQuiet,
    Unavailable,
    Failed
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
