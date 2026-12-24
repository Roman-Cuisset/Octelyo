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
