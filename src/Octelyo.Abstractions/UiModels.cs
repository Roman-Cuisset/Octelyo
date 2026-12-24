namespace Octelyo.Abstractions;

/// <summary>
/// Single time-bucketed data point used by charts and summary tables.
/// Always tagged with IsSyntheticDemo so UI layers can never confuse demo values with real measurements.
/// </summary>
public sealed record TrafficChartPoint(
    DateTimeOffset Timestamp,
    string Label,
    double DownloadBytes,
    double UploadBytes,
    bool IsSyntheticDemo = false,
    bool IsGap = false,
    string? Precision = null)
{
    public double TotalBytes => DownloadBytes + UploadBytes;
}

public sealed record ApplicationTrafficItem(
    string AppId,
    string DisplayName,
    string Category,
    double DownloadBytes,
    double UploadBytes,
    double SharePercent,
    IReadOnlyList<double> SparklineSamples,
    bool IsSyntheticDemo = false)
{
    public double TotalBytes => DownloadBytes + UploadBytes;
}

public sealed record BudgetItemModel(
    string BudgetId,
    string Name,
    BudgetPeriodKind Period,
    double LimitBytes,
    double UsedBytes,
    double AlertThresholdPercent,
    double ForecastBytes,
    bool IsSyntheticDemo = false)
{
    public double RemainingBytes => Math.Max(0, LimitBytes - UsedBytes);
    public double UsagePercent => LimitBytes <= 0 ? 0 : Math.Min(100, UsedBytes / LimitBytes * 100.0);
    public bool IsWarning => LimitBytes > 0 && (UsedBytes / LimitBytes * 100.0) >= AlertThresholdPercent;
    public bool IsExceeded => LimitBytes > 0 && UsedBytes > LimitBytes;
}
