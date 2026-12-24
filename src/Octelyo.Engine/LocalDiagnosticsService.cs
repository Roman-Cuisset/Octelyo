using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Octelyo.Abstractions;

namespace Octelyo.Engine;

public sealed record DiagnosticDbSummary(
    string LogicalName,
    bool Exists,
    long SizeBytes,
    int? SchemaVersion,
    bool IntegrityHealthy,
    string? Issue);

public sealed record LocalDiagnosticsReport(
    int FormatVersion,
    DateTimeOffset GeneratedUtc,
    string ProductVersion,
    string EngineTag,
    string OsDescription,
    string ProcessArchitecture,
    string OsArchitecture,
    string RuntimeVersion,
    bool CollectionConsentGranted,
    bool PerAppMonitoringEnabled,
    bool AutoBackupsEnabled,
    string LanguageCode,
    string CollectorState,
    int CollectorIntervalSeconds,
    string NotificationBackend,
    bool NotificationNativeSupported,
    string? PerAppPermissionState,
    long ProcessPrivateMemoryMb,
    IReadOnlyList<DiagnosticDbSummary> Databases,
    string PrivacyNotice);

/// <summary>
/// Generates a strictly local, anonymized diagnostics summary for support.
/// Excludes usernames, personal file paths, IP addresses, SSIDs, custom interface names,
/// per-app traffic details, and detailed consumption history. Never sends anything automatically.
/// </summary>
public static class LocalDiagnosticsService
{
    public const int FormatVersion = 1;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public static LocalDiagnosticsReport Build(
        OctelyoPlatformPaths paths,
        AppSettings settings,
        CollectorIpcSnapshot? collectorStatus,
        AppMonitoringStatusSnapshot? appStatus,
        INotificationService? notifier = null,
        DateTimeOffset? nowUtc = null)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(settings);

        var dbs = new[]
        {
            ProbeDb(OctelyoPlatformPaths.DatabaseFileName, paths.DatabasePath),
            ProbeDb(OctelyoPlatformPaths.AppsDatabaseFileName, paths.AppsDatabasePath),
            ProbeDb(OctelyoPlatformPaths.BudgetsDatabaseFileName, paths.BudgetsDatabasePath)
        };

        using var proc = System.Diagnostics.Process.GetCurrentProcess();
        var privateMb = proc.PrivateMemorySize64 / (1024 * 1024);

        var permState = appStatus is null
            ? "not_queried"
            : appStatus.HasRequiredPrivileges
                ? "available"
                : "elevated_permissions_required";

        return new LocalDiagnosticsReport(
            FormatVersion: FormatVersion,
            GeneratedUtc: (nowUtc ?? DateTimeOffset.UtcNow).ToUniversalTime(),
            ProductVersion: OctetLedgerEngineInfo.ProductVersion,
            EngineTag: OctetLedgerEngineInfo.PinnedTag,
            OsDescription: RuntimeInformation.OSDescription,
            ProcessArchitecture: RuntimeInformation.ProcessArchitecture.ToString(),
            OsArchitecture: RuntimeInformation.OSArchitecture.ToString(),
            RuntimeVersion: RuntimeInformation.FrameworkDescription,
            CollectionConsentGranted: settings.CollectionConsentGranted,
            PerAppMonitoringEnabled: settings.PerAppMonitoringEnabled,
            AutoBackupsEnabled: settings.AutomaticBackups,
            LanguageCode: settings.LanguageCode ?? "auto",
            CollectorState: collectorStatus?.State.ToString() ?? "Unknown",
            CollectorIntervalSeconds: settings.CollectorIntervalSeconds,
            NotificationBackend: notifier?.BackendName ?? "unknown",
            NotificationNativeSupported: notifier?.IsNativeSupported ?? false,
            PerAppPermissionState: permState,
            ProcessPrivateMemoryMb: privateMb,
            Databases: dbs,
            PrivacyNotice: "Anonymized local report. Contains no usernames, personal paths, IP addresses, network names, or traffic history.");
    }

    public static string ToJson(LocalDiagnosticsReport report) =>
        JsonSerializer.Serialize(report, JsonOptions);

    public static string ToReadablePreview(LocalDiagnosticsReport report)
    {
        var sb = new StringBuilder();
        sb.AppendLine(CultureInfo.InvariantCulture, $"Octelyo {report.ProductVersion} (Engine {report.EngineTag})");
        sb.AppendLine(CultureInfo.InvariantCulture, $"Generated (UTC): {report.GeneratedUtc:yyyy-MM-dd HH:mm:ss}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"OS: {report.OsDescription} ({report.OsArchitecture} / process {report.ProcessArchitecture})");
        sb.AppendLine(CultureInfo.InvariantCulture, $"Runtime: {report.RuntimeVersion}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"Collector: {report.CollectorState} (interval {report.CollectorIntervalSeconds}s)");
        sb.AppendLine(CultureInfo.InvariantCulture, $"Notifications: {report.NotificationBackend} (supported={report.NotificationNativeSupported})");
        sb.AppendLine(CultureInfo.InvariantCulture, $"Per-app permissions: {report.PerAppPermissionState}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"UI private memory: {report.ProcessPrivateMemoryMb} MiB");
        sb.AppendLine(CultureInfo.InvariantCulture, $"Language: {report.LanguageCode}");
        sb.AppendLine("Databases:");
        foreach (var db in report.Databases)
        {
            var status = !db.Exists
                ? "not created"
                : db.IntegrityHealthy
                    ? $"OK ({db.SizeBytes / 1024} KiB, schema v{db.SchemaVersion})"
                    : $"ISSUE ({db.Issue})";
            sb.AppendLine(CultureInfo.InvariantCulture, $"  - {db.LogicalName}: {status}");
        }
        sb.AppendLine();
        sb.AppendLine(report.PrivacyNotice);
        return sb.ToString();
    }

    public static void WriteJsonFile(string path, LocalDiagnosticsReport report)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var full = Path.GetFullPath(path);
        var dir = Path.GetDirectoryName(full);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var tmp = $"{full}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(tmp, ToJson(report), new UTF8Encoding(false));
            File.Move(tmp, full, overwrite: true);
        }
        finally
        {
            if (File.Exists(tmp)) { try { File.Delete(tmp); } catch { } }
        }
    }

    private static DiagnosticDbSummary ProbeDb(string logicalName, string fullPath)
    {
        if (!File.Exists(fullPath))
        {
            return new DiagnosticDbSummary(logicalName, false, 0, null, true, null);
        }

        try
        {
            var len = new FileInfo(fullPath).Length;
            using var conn = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = fullPath,
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false,
                DefaultTimeout = 3
            }.ToString());
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "PRAGMA user_version;";
            var schema = Convert.ToInt32(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
            cmd.CommandText = "PRAGMA integrity_check;";
            var ic = Convert.ToString(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
            var ok = string.Equals(ic, "ok", StringComparison.OrdinalIgnoreCase);
            return new DiagnosticDbSummary(logicalName, true, len, schema, ok, ok ? null : "integrity_check_failed");
        }
        catch (Exception ex) when (ex is SqliteException or IOException or UnauthorizedAccessException)
        {
            return new DiagnosticDbSummary(logicalName, true, 0, null, false, ex.GetType().Name);
        }
    }
}
