using System.Globalization;
using System.Text;
using System.Text.Json;
using Octelyo.Abstractions;

namespace Octelyo.Engine;

/// <summary>
/// Exports real statistics (CSV UTF-8 BOM and JSON) from the exact same <see cref="StatsQueryResult"/>
/// displayed in KPI cards, charts, and tables.
/// Prevents spreadsheet formula injection and refuses to export synthetic demo data as real data.
/// </summary>
public static class TrafficExportService
{
    public const int FormatVersion = 1;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public static string ToJson(StatsQueryResult result, DateTimeOffset? exportedAtUtc = null)
    {
        ArgumentNullException.ThrowIfNull(result);
        EnsureNotSyntheticDemo(result);

        var payload = new
        {
            formatVersion = FormatVersion,
            product = "Octelyo",
            exportedAtUtc = (exportedAtUtc ?? DateTimeOffset.UtcNow).ToString("O", CultureInfo.InvariantCulture),
            period = result.Period.ToString(),
            granularity = result.Granularity.ToString(),
            startLocal = result.StartLocal.ToString("O", CultureInfo.InvariantCulture),
            endLocal = result.EndLocal.ToString("O", CultureInfo.InvariantCulture),
            interfaceScope = result.InterfaceScopeLabel,
            includedInterfaceIds = result.IncludedInterfaceIds,
            unit = "bytes",
            hasAnyData = result.HasAnyData,
            hasMissingData = result.HasMissingData,
            isSyntheticDemo = false,
            summary = new
            {
                totalBytes = result.TotalBytes,
                downloadBytes = result.TotalDownloadBytes,
                uploadBytes = result.TotalUploadBytes,
                peakBucketBytes = Math.Round(result.PeakBucketBytes, 2),
                averageBucketBytes = Math.Round(result.AverageBucketBytes, 2),
                activeBucketCount = result.ActiveBucketCount,
                gapBucketCount = result.GapBucketCount,
                comparisonPreviousTotalBytes = result.Comparison?.PreviousTotalBytes,
                comparisonPercentDelta = result.Comparison?.PercentDeltaTotal is double pct ? Math.Round(pct, 2) : (double?)null
            },
            series = result.Buckets.Select(b => new
            {
                timestampLocal = b.BucketStartLocal.ToString("O", CultureInfo.InvariantCulture),
                label = b.Label,
                downloadBytes = b.BytesReceived,
                uploadBytes = b.BytesSent,
                totalBytes = b.TotalBytes,
                averageBytesPerSecond = Math.Round(b.AverageBytesPerSecond, 2),
                peakBytesPerSecond = Math.Round(b.PeakBytesPerSecond, 2),
                precision = b.Precision,
                isGap = b.IsGap,
                isIncomplete = b.IsIncomplete
            }),
            gaps = result.Gaps.Select(g => new
            {
                startUtc = g.StartUtc.ToString("O", CultureInfo.InvariantCulture),
                endUtc = g.EndUtc?.ToString("O", CultureInfo.InvariantCulture),
                reason = g.Reason,
                interfaceId = g.InterfaceId,
                interfaceName = g.InterfaceName
            })
        };

        return JsonSerializer.Serialize(payload, JsonOptions);
    }

    public static string ToCsv(StatsQueryResult result, DateTimeOffset? exportedAtUtc = null)
    {
        ArgumentNullException.ThrowIfNull(result);
        EnsureNotSyntheticDemo(result);

        var sb = new StringBuilder();
        var exported = (exportedAtUtc ?? DateTimeOffset.UtcNow).ToString("O", CultureInfo.InvariantCulture);
        sb.AppendLine(CultureInfo.InvariantCulture, $"# Octelyo Export v{FormatVersion};ExportedAtUtc={exported};Period={result.Period};Granularity={result.Granularity};Start={result.StartLocal:O};End={result.EndLocal:O};Scope={SanitizeComment(result.InterfaceScopeLabel)};Unit=bytes;HasMissingData={result.HasMissingData}");
        sb.AppendLine("TimestampLocal,Label,Granularity,InterfaceScope,DownloadBytes,UploadBytes,TotalBytes,AverageBytesPerSecond,PeakBytesPerSecond,Unit,Precision,MissingData,Incomplete,FormatVersion");

        foreach (var b in result.Buckets)
        {
            sb.AppendLine(string.Join(",",
                CsvField(b.BucketStartLocal.ToString("O", CultureInfo.InvariantCulture)),
                CsvField(b.Label),
                CsvField(result.Granularity.ToString()),
                CsvField(result.InterfaceScopeLabel),
                b.IsGap ? string.Empty : b.BytesReceived.ToString(CultureInfo.InvariantCulture),
                b.IsGap ? string.Empty : b.BytesSent.ToString(CultureInfo.InvariantCulture),
                b.IsGap ? string.Empty : b.TotalBytes.ToString(CultureInfo.InvariantCulture),
                b.IsGap ? string.Empty : b.AverageBytesPerSecond.ToString("0.00", CultureInfo.InvariantCulture),
                b.IsGap ? string.Empty : b.PeakBytesPerSecond.ToString("0.00", CultureInfo.InvariantCulture),
                CsvField("bytes"),
                CsvField(b.Precision),
                b.IsGap ? "true" : "false",
                b.IsIncomplete ? "true" : "false",
                FormatVersion.ToString(CultureInfo.InvariantCulture)));
        }

        return sb.ToString();
    }

    public static void WriteJsonFile(string path, StatsQueryResult result, bool allowOverwrite = false, DateTimeOffset? exportedAtUtc = null)
    {
        var content = ToJson(result, exportedAtUtc);
        WriteAtomicUtf8(path, content, emitBom: false, allowOverwrite);
    }

    public static void WriteCsvFile(string path, StatsQueryResult result, bool allowOverwrite = false, DateTimeOffset? exportedAtUtc = null)
    {
        var content = ToCsv(result, exportedAtUtc);
        WriteAtomicUtf8(path, content, emitBom: true, allowOverwrite);
    }

    public static string ToAppJson(AppTrafficQueryResult result, DateTimeOffset? exportedAtUtc = null)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (result.IsSyntheticDemo)
        {
            throw new InvalidOperationException("Synthetic demonstration application data cannot be exported as real network statistics.");
        }

        var payload = new
        {
            formatVersion = FormatVersion,
            product = "Octelyo",
            exportKind = "applications",
            exportedAtUtc = (exportedAtUtc ?? DateTimeOffset.UtcNow).ToString("O", CultureInfo.InvariantCulture),
            period = result.Period.ToString(),
            startLocal = result.StartLocal.ToString("O", CultureInfo.InvariantCulture),
            endLocal = result.EndLocal.ToString("O", CultureInfo.InvariantCulture),
            monitoringState = result.State.ToString(),
            unit = "bytes",
            shareDenominator = "attributed_non_vpn_bytes",
            hasAnyData = result.HasAnyData,
            hasPartialData = result.HasPartialData,
            hasVpnProcessTraffic = result.HasVpnProcessTraffic,
            isSyntheticDemo = false,
            summary = new
            {
                attributedDownloadBytes = result.AttributedDownloadBytes,
                attributedUploadBytes = result.AttributedUploadBytes,
                attributedTotalBytes = result.AttributedTotalBytes,
                vpnProcessDownloadBytes = result.VpnProcessDownloadBytes,
                vpnProcessUploadBytes = result.VpnProcessUploadBytes,
                unidentifiedDownloadBytes = result.UnidentifiedDownloadBytes,
                unidentifiedUploadBytes = result.UnidentifiedUploadBytes,
                globalPhysicalReferenceBytes = result.GlobalPhysicalTotalBytes,
                activeIntervalCount = result.ActiveIntervalCount,
                partialIntervalCount = result.PartialIntervalCount
            },
            applications = result.Items.Select(a => new
            {
                appKey = a.AppKey,
                displayName = a.DisplayName,
                executableName = a.ExecutableName,
                publisher = a.Publisher,
                category = a.Category,
                downloadBytes = a.BytesReceived,
                uploadBytes = a.BytesSent,
                totalBytes = a.TotalBytes,
                tcpDownloadBytes = a.TcpBytesReceived,
                tcpUploadBytes = a.TcpBytesSent,
                udpDownloadBytes = a.UdpBytesReceived,
                udpUploadBytes = a.UdpBytesSent,
                shareOfAttributedPercent = Math.Round(a.ShareOfAttributedPercent, 2),
                isSystemProcess = a.IsSystemProcess,
                isVpnProcess = a.IsVpnProcess,
                isUnidentified = a.IsUnidentified,
                isPartial = a.IsPartial,
                isHidden = a.IsHidden
            })
        };

        return JsonSerializer.Serialize(payload, JsonOptions);
    }

    public static string ToAppCsv(AppTrafficQueryResult result, DateTimeOffset? exportedAtUtc = null)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (result.IsSyntheticDemo)
        {
            throw new InvalidOperationException("Synthetic demonstration application data cannot be exported as real network statistics.");
        }

        var sb = new StringBuilder();
        var exported = (exportedAtUtc ?? DateTimeOffset.UtcNow).ToString("O", CultureInfo.InvariantCulture);
        sb.AppendLine(CultureInfo.InvariantCulture, $"# Octelyo Applications Export v{FormatVersion};ExportedAtUtc={exported};Period={result.Period};Start={result.StartLocal:O};End={result.EndLocal:O};State={result.State};Unit=bytes;ShareDenominator=attributed_non_vpn_bytes;HasPartialData={result.HasPartialData}");
        sb.AppendLine("AppKey,DisplayName,ExecutableName,Category,DownloadBytes,UploadBytes,TotalBytes,TcpDownloadBytes,TcpUploadBytes,UdpDownloadBytes,UdpUploadBytes,ShareOfAttributedPercent,Unit,IsSystem,IsVpnProcess,IsUnidentified,IsPartial,FormatVersion");

        foreach (var a in result.Items)
        {
            sb.AppendLine(string.Join(",",
                CsvField(a.AppKey),
                CsvField(a.DisplayName),
                CsvField(a.ExecutableName),
                CsvField(a.Category),
                a.BytesReceived.ToString(CultureInfo.InvariantCulture),
                a.BytesSent.ToString(CultureInfo.InvariantCulture),
                a.TotalBytes.ToString(CultureInfo.InvariantCulture),
                a.TcpBytesReceived.ToString(CultureInfo.InvariantCulture),
                a.TcpBytesSent.ToString(CultureInfo.InvariantCulture),
                a.UdpBytesReceived.ToString(CultureInfo.InvariantCulture),
                a.UdpBytesSent.ToString(CultureInfo.InvariantCulture),
                a.ShareOfAttributedPercent.ToString("0.00", CultureInfo.InvariantCulture),
                CsvField("bytes"),
                a.IsSystemProcess ? "true" : "false",
                a.IsVpnProcess ? "true" : "false",
                a.IsUnidentified ? "true" : "false",
                a.IsPartial ? "true" : "false",
                FormatVersion.ToString(CultureInfo.InvariantCulture)));
        }

        return sb.ToString();
    }

    public static void WriteAppJsonFile(string path, AppTrafficQueryResult result, bool allowOverwrite = false, DateTimeOffset? exportedAtUtc = null)
    {
        var content = ToAppJson(result, exportedAtUtc);
        WriteAtomicUtf8(path, content, emitBom: false, allowOverwrite);
    }

    public static void WriteAppCsvFile(string path, AppTrafficQueryResult result, bool allowOverwrite = false, DateTimeOffset? exportedAtUtc = null)
    {
        var content = ToAppCsv(result, exportedAtUtc);
        WriteAtomicUtf8(path, content, emitBom: true, allowOverwrite);
    }

    public static string ToBudgetsJson(
        IReadOnlyList<BudgetDefinition> budgets,
        IReadOnlyList<BudgetHistoryEntry> history,
        DateTimeOffset? exportedAtUtc = null)
    {
        ArgumentNullException.ThrowIfNull(budgets);
        ArgumentNullException.ThrowIfNull(history);

        var payload = new
        {
            formatVersion = FormatVersion,
            product = "Octelyo",
            exportKind = "budgets",
            exportedAtUtc = (exportedAtUtc ?? DateTimeOffset.UtcNow).ToString("O", CultureInfo.InvariantCulture),
            unit = "bytes",
            budgets = budgets.Select(b => new
            {
                id = b.Id,
                name = b.Name,
                isEnabled = b.IsEnabled,
                limitBytes = b.LimitBytes,
                displayUnit = b.DisplayUnit.ToString(),
                period = b.PeriodKind.ToString(),
                resetDay = b.ResetDay,
                direction = b.Direction.ToString(),
                scope = b.ScopeKind.ToString(),
                interfaceName = b.InterfaceName,
                thresholdsPercent = b.ThresholdsPercent,
                notificationsEnabled = b.NotificationsEnabled,
                limitRevision = b.LimitRevision,
                createdUtc = b.CreatedUtc.ToString("O", CultureInfo.InvariantCulture),
                updatedUtc = b.UpdatedUtc.ToString("O", CultureInfo.InvariantCulture)
            }),
            history = history.Select(h => new
            {
                budgetId = h.BudgetId,
                budgetName = h.BudgetName,
                eventKind = h.EventKind,
                periodStartUtc = h.PeriodStartUtc.ToString("O", CultureInfo.InvariantCulture),
                periodEndUtc = h.PeriodEndUtc.ToString("O", CultureInfo.InvariantCulture),
                consumedBytes = h.ConsumedBytes,
                limitBytes = h.LimitBytes,
                thresholdPercent = h.ThresholdPercent,
                isPartialData = h.IsPartialData,
                createdUtc = h.CreatedUtc.ToString("O", CultureInfo.InvariantCulture)
            })
        };

        return JsonSerializer.Serialize(payload, JsonOptions);
    }

    public static string ToBudgetsHistoryCsv(IReadOnlyList<BudgetHistoryEntry> history, DateTimeOffset? exportedAtUtc = null)
    {
        ArgumentNullException.ThrowIfNull(history);
        var sb = new StringBuilder();
        var exported = (exportedAtUtc ?? DateTimeOffset.UtcNow).ToString("O", CultureInfo.InvariantCulture);
        sb.AppendLine(CultureInfo.InvariantCulture, $"# Octelyo Budgets History Export v{FormatVersion};ExportedAtUtc={exported};Unit=bytes");
        sb.AppendLine("CreatedUtc,BudgetId,BudgetName,EventKind,ThresholdPercent,ConsumedBytes,LimitBytes,PeriodStartUtc,PeriodEndUtc,IsPartialData,Unit,FormatVersion");
        foreach (var h in history)
        {
            sb.AppendLine(string.Join(",",
                CsvField(h.CreatedUtc.ToString("O", CultureInfo.InvariantCulture)),
                CsvField(h.BudgetId),
                CsvField(h.BudgetName),
                CsvField(h.EventKind),
                h.ThresholdPercent?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
                h.ConsumedBytes.ToString(CultureInfo.InvariantCulture),
                h.LimitBytes.ToString(CultureInfo.InvariantCulture),
                CsvField(h.PeriodStartUtc.ToString("O", CultureInfo.InvariantCulture)),
                CsvField(h.PeriodEndUtc.ToString("O", CultureInfo.InvariantCulture)),
                h.IsPartialData ? "true" : "false",
                CsvField("bytes"),
                FormatVersion.ToString(CultureInfo.InvariantCulture)));
        }
        return sb.ToString();
    }

    public static void WriteBudgetsJsonFile(string path, IReadOnlyList<BudgetDefinition> budgets, IReadOnlyList<BudgetHistoryEntry> history, bool allowOverwrite = false, DateTimeOffset? exportedAtUtc = null) =>
        WriteAtomicUtf8(path, ToBudgetsJson(budgets, history, exportedAtUtc), emitBom: false, allowOverwrite);

    public static void WriteBudgetsHistoryCsvFile(string path, IReadOnlyList<BudgetHistoryEntry> history, bool allowOverwrite = false, DateTimeOffset? exportedAtUtc = null) =>
        WriteAtomicUtf8(path, ToBudgetsHistoryCsv(history, exportedAtUtc), emitBom: true, allowOverwrite);

    private static void WriteAtomicUtf8(string path, string content, bool emitBom, bool allowOverwrite)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var fullPath = Path.GetFullPath(path);
        if (!allowOverwrite && File.Exists(fullPath))
        {
            throw new IOException($"Destination file '{fullPath}' already exists. Confirm overwrite before replacing it.");
        }

        var dir = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var tempPath = $"{fullPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(tempPath, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: emitBom));
            File.Move(tempPath, fullPath, overwrite: allowOverwrite);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                try { File.Delete(tempPath); }
                catch (IOException) { }
            }
        }
    }

    private static void EnsureNotSyntheticDemo(StatsQueryResult result)
    {
        if (result.IsSyntheticDemo)
        {
            throw new InvalidOperationException("Synthetic demonstration data cannot be exported as real network statistics.");
        }
    }

    private static string SanitizeComment(string value) =>
        value.Replace("\r", " ", StringComparison.Ordinal)
             .Replace("\n", " ", StringComparison.Ordinal)
             .Replace(";", ",", StringComparison.Ordinal);

    public static string NeutralizeSpreadsheetFormula(string value)
    {
        if (string.IsNullOrEmpty(value)) return value;
        return value[0] is '=' or '+' or '-' or '@' or '\t' or '\r' or '\n'
            ? $"'{value}"
            : value;
    }

    private static string CsvField(string value)
    {
        var safe = NeutralizeSpreadsheetFormula(value);
        return $"\"{safe.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";
    }
}
