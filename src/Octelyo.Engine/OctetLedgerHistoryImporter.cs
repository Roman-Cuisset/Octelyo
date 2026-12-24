using System.Globalization;
using Microsoft.Data.Sqlite;
using Octelyo.Abstractions;
using OctetLedger.Core;

namespace Octelyo.Engine;

/// <summary>
/// Read-only inspector and atomic importer for OctetLedger SQLite databases (schema v6 or earlier).
/// Always requires an explicit file path (never touches the owner's production OctetLedger database automatically),
/// validates integrity, previews duplicates and ambiguous overlaps, backs up the target Octelyo database,
/// and executes inside a single atomic transaction with zero double-counting.
/// </summary>
public static class OctetLedgerHistoryImporter
{
    private const int ExpectedApplicationId = 0x4F4C4447; // OLDG

    public static OctetLedgerImportPreview Preview(string sourceDatabasePath, string targetDatabasePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceDatabasePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetDatabasePath);

        var sourceFull = Path.GetFullPath(sourceDatabasePath);
        var targetFull = Path.GetFullPath(targetDatabasePath);

        if (!File.Exists(sourceFull))
        {
            return InvalidPreview(sourceFull, "Source database file does not exist.");
        }
        if (string.Equals(sourceFull, targetFull, StringComparison.OrdinalIgnoreCase))
        {
            return InvalidPreview(sourceFull, "Source database must differ from the active Octelyo database.");
        }

        var check = TrafficStore.CheckIntegrity(sourceFull);
        if (!check.IsHealthy)
        {
            return InvalidPreview(sourceFull, $"Source integrity check failed: {string.Join("; ", check.Messages)}");
        }

        var warnings = new List<string>();
        try
        {
            using var src = OpenReadOnly(sourceFull);
            var appId = ReadPragma(src, "application_id");
            var version = ReadPragma(src, "user_version");
            if (appId != 0 && appId != ExpectedApplicationId)
            {
                return InvalidPreview(sourceFull, "Source database does not belong to OctetLedger.");
            }
            if (version > TrafficStore.CurrentSchemaVersion)
            {
                return InvalidPreview(sourceFull, $"Source schema version {version} is newer than supported version {TrafficStore.CurrentSchemaVersion}.");
            }

            var tables = ReadUserTables(src);
            var hasMinutes = tables.Contains("traffic_minute");
            var hasDays = tables.Contains("traffic_archive_day");
            var hasAdapters = tables.Contains("adapter_state");
            if (!hasAdapters || (!hasMinutes && !hasDays))
            {
                return InvalidPreview(sourceFull, "Source database is missing required OctetLedger traffic tables.");
            }

            var srcInterfaces = ScalarLong(src, "SELECT COUNT(*) FROM adapter_state;");
            var srcMinutes = hasMinutes ? ScalarLong(src, "SELECT COUNT(*) FROM traffic_minute;") : 0;
            var srcDays = hasDays ? ScalarLong(src, "SELECT COUNT(*) FROM traffic_archive_day;") : 0;
            var (earliest, latest) = ReadDateRange(src, hasMinutes, hasDays);

            long dupMinutes = 0, dupDays = 0, ambigMinutes = 0;
            if (File.Exists(targetFull))
            {
                using var dst = OpenReadOnly(targetFull);
                var dstTables = ReadUserTables(dst);
                if (dstTables.Contains("traffic_minute") && hasMinutes)
                {
                    var dstMinuteKeys = ReadCompositeKeys(dst, "SELECT interface_id, minute_utc FROM traffic_minute;");
                    var dstMinuteTimes = ReadTimeKeys(dst, "SELECT DISTINCT minute_utc FROM traffic_minute;");
                    using var cmd = src.CreateCommand();
                    cmd.CommandText = "SELECT interface_id, minute_utc FROM traffic_minute;";
                    using var reader = cmd.ExecuteReader();
                    while (reader.Read())
                    {
                        var ifaceId = reader.GetString(0);
                        var ts = reader.GetString(1);
                        if (dstMinuteKeys.Contains((ifaceId, ts)))
                            dupMinutes++;
                        else if (dstMinuteTimes.Contains(ts))
                            ambigMinutes++;
                    }
                }
                if (dstTables.Contains("traffic_archive_day") && hasDays)
                {
                    var dstDayKeys = ReadCompositeKeys(dst, "SELECT interface_id, day_utc FROM traffic_archive_day;");
                    using var cmd = src.CreateCommand();
                    cmd.CommandText = "SELECT interface_id, day_utc FROM traffic_archive_day;";
                    using var reader = cmd.ExecuteReader();
                    while (reader.Read())
                    {
                        if (dstDayKeys.Contains((reader.GetString(0), reader.GetString(1))))
                            dupDays++;
                    }
                }
            }

            if (dupMinutes > 0 || dupDays > 0)
            {
                warnings.Add($"Exact duplicate rows will be skipped ({dupMinutes} minute(s), {dupDays} day(s)).");
            }
            if (ambigMinutes > 0)
            {
                warnings.Add($"Overlapping timestamps with different interface IDs detected ({ambigMinutes} minute(s)); they will be skipped to prevent double counting.");
            }
            if (version < TrafficStore.CurrentSchemaVersion)
            {
                warnings.Add($"Legacy schema v{version} detected; missing statistics columns will use conservative defaults.");
            }

            return new OctetLedgerImportPreview(
                sourceFull,
                IsValid: true,
                version,
                (int)srcInterfaces,
                srcMinutes,
                srcDays,
                dupMinutes,
                dupDays,
                ambigMinutes,
                Math.Max(0, srcMinutes - dupMinutes - ambigMinutes),
                Math.Max(0, srcDays - dupDays),
                earliest,
                latest,
                warnings);
        }
        catch (Exception ex) when (ex is SqliteException or IOException or InvalidDataException)
        {
            return InvalidPreview(sourceFull, ex.Message);
        }
    }

    public static OctetLedgerImportResult Import(
        string sourceDatabasePath,
        string targetDatabasePath,
        string? backupDirectory = null)
    {
        var preview = Preview(sourceDatabasePath, targetDatabasePath);
        if (!preview.IsValid)
        {
            return new OctetLedgerImportResult(false, null, 0, 0, 0, 0, preview.Error);
        }

        var sourceFull = Path.GetFullPath(sourceDatabasePath);
        var targetFull = Path.GetFullPath(targetDatabasePath);
        string? backupPath = null;

        try
        {
            // Ensure target schema exists & take a safety backup before touching any data.
            using (var targetStore = new OctetLedgerTrafficHistoryStore(targetFull))
            {
                if (File.Exists(targetFull) && new FileInfo(targetFull).Length > 0)
                {
                    var dir = backupDirectory ?? Path.GetDirectoryName(targetFull) ?? ".";
                    var stamp = DateTimeOffset.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
                    backupPath = Path.Combine(dir, $"octelyo.before-import-{stamp}.db");
                    targetStore.Backup(backupPath);
                }
            }

            long importedMinutes = 0, importedDays = 0, skippedDup = 0, skippedAmbig = 0;

            using var src = OpenReadOnly(sourceFull);
            var srcTables = ReadUserTables(src);
            var srcHasMinuteStats = ColumnExists(src, "traffic_minute", "interval_seconds") &&
                                    ColumnExists(src, "traffic_minute", "peak_bytes_per_second") &&
                                    ColumnExists(src, "traffic_minute", "longest_interval_seconds");
            var srcHasLastActive = ColumnExists(src, "adapter_state", "last_observed_active");

            using var dst = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = targetFull,
                Mode = SqliteOpenMode.ReadWrite,
                Cache = SqliteCacheMode.Private,
                Pooling = false,
                DefaultTimeout = 5
            }.ToString());
            dst.Open();

            using var tx = dst.BeginTransaction(deferred: false);
            var existingMinuteTimes = ReadTimeKeys(dst, "SELECT DISTINCT minute_utc FROM traffic_minute;", tx);
            var existingMinuteKeys = ReadCompositeKeys(dst, "SELECT interface_id, minute_utc FROM traffic_minute;", tx);
            var existingDayKeys = ReadCompositeKeys(dst, "SELECT interface_id, day_utc FROM traffic_archive_day;", tx);

            // 1. Copy missing adapter_state metadata without overwriting active Octelyo baselines.
            using (var srcCmd = src.CreateCommand())
            {
                srcCmd.CommandText = srcHasLastActive
                    ? "SELECT interface_id, name, description, type, last_received, last_sent, last_seen_utc FROM adapter_state;"
                    : "SELECT interface_id, name, description, type, last_received, last_sent, last_seen_utc FROM adapter_state;";
                using var reader = srcCmd.ExecuteReader();
                using var ins = dst.CreateCommand();
                ins.Transaction = tx;
                ins.CommandText = """
                    INSERT OR IGNORE INTO adapter_state(
                        interface_id, name, description, type, last_received, last_sent, last_seen_utc, last_observed_active)
                    VALUES ($id, $name, $desc, $type, $rx, $tx, $seen, 0);
                    """;
                var pId = ins.Parameters.Add("$id", SqliteType.Text);
                var pName = ins.Parameters.Add("$name", SqliteType.Text);
                var pDesc = ins.Parameters.Add("$desc", SqliteType.Text);
                var pType = ins.Parameters.Add("$type", SqliteType.Text);
                var pRx = ins.Parameters.Add("$rx", SqliteType.Integer);
                var pTx = ins.Parameters.Add("$tx", SqliteType.Integer);
                var pSeen = ins.Parameters.Add("$seen", SqliteType.Text);

                while (reader.Read())
                {
                    pId.Value = reader.GetString(0);
                    pName.Value = reader.GetString(1);
                    pDesc.Value = reader.GetString(2);
                    pType.Value = reader.GetString(3);
                    pRx.Value = reader.GetInt64(4);
                    pTx.Value = reader.GetInt64(5);
                    pSeen.Value = reader.GetString(6);
                    ins.ExecuteNonQuery();
                }
            }

            // 2. Import non-duplicate, non-ambiguous minute buckets.
            if (srcTables.Contains("traffic_minute"))
            {
                using var srcCmd = src.CreateCommand();
                srcCmd.CommandText = srcHasMinuteStats
                    ? "SELECT interface_id, minute_utc, bytes_received, bytes_sent, interval_seconds, peak_bytes_per_second, longest_interval_seconds FROM traffic_minute;"
                    : "SELECT interface_id, minute_utc, bytes_received, bytes_sent FROM traffic_minute;";
                using var reader = srcCmd.ExecuteReader();
                using var ins = dst.CreateCommand();
                ins.Transaction = tx;
                ins.CommandText = """
                    INSERT INTO traffic_minute(
                        interface_id, minute_utc, bytes_received, bytes_sent, interval_seconds, peak_bytes_per_second, longest_interval_seconds)
                    VALUES ($id, $min, $rx, $tx, $intSec, $peak, $longSec);
                    """;
                var pId = ins.Parameters.Add("$id", SqliteType.Text);
                var pMin = ins.Parameters.Add("$min", SqliteType.Text);
                var pRx = ins.Parameters.Add("$rx", SqliteType.Integer);
                var pTx = ins.Parameters.Add("$tx", SqliteType.Integer);
                var pInt = ins.Parameters.Add("$intSec", SqliteType.Real);
                var pPeak = ins.Parameters.Add("$peak", SqliteType.Real);
                var pLong = ins.Parameters.Add("$longSec", SqliteType.Real);

                while (reader.Read())
                {
                    var id = reader.GetString(0);
                    var min = reader.GetString(1);
                    if (existingMinuteKeys.Contains((id, min)))
                    {
                        skippedDup++;
                        continue;
                    }
                    if (existingMinuteTimes.Contains(min))
                    {
                        skippedAmbig++;
                        continue;
                    }

                    var rx = reader.GetInt64(2);
                    var txBytes = reader.GetInt64(3);
                    var intSec = srcHasMinuteStats ? reader.GetDouble(4) : 60.0;
                    var peak = srcHasMinuteStats ? reader.GetDouble(5) : (rx + txBytes) / Math.Max(1.0, intSec);
                    var longSec = srcHasMinuteStats ? reader.GetDouble(6) : intSec;

                    pId.Value = id;
                    pMin.Value = min;
                    pRx.Value = rx;
                    pTx.Value = txBytes;
                    pInt.Value = intSec;
                    pPeak.Value = peak;
                    pLong.Value = longSec;
                    ins.ExecuteNonQuery();
                    existingMinuteKeys.Add((id, min));
                    importedMinutes++;
                }
            }

            // 3. Import non-duplicate daily archive rows.
            if (srcTables.Contains("traffic_archive_day"))
            {
                using var srcCmd = src.CreateCommand();
                srcCmd.CommandText = "SELECT interface_id, day_utc, bytes_received, bytes_sent, interval_seconds, peak_bytes_per_second, longest_interval_seconds FROM traffic_archive_day;";
                using var reader = srcCmd.ExecuteReader();
                using var ins = dst.CreateCommand();
                ins.Transaction = tx;
                ins.CommandText = """
                    INSERT INTO traffic_archive_day(
                        interface_id, day_utc, bytes_received, bytes_sent, interval_seconds, peak_bytes_per_second, longest_interval_seconds)
                    VALUES ($id, $day, $rx, $tx, $intSec, $peak, $longSec);
                    """;
                var pId = ins.Parameters.Add("$id", SqliteType.Text);
                var pDay = ins.Parameters.Add("$day", SqliteType.Text);
                var pRx = ins.Parameters.Add("$rx", SqliteType.Integer);
                var pTx = ins.Parameters.Add("$tx", SqliteType.Integer);
                var pInt = ins.Parameters.Add("$intSec", SqliteType.Real);
                var pPeak = ins.Parameters.Add("$peak", SqliteType.Real);
                var pLong = ins.Parameters.Add("$longSec", SqliteType.Real);

                while (reader.Read())
                {
                    var id = reader.GetString(0);
                    var day = reader.GetString(1);
                    if (existingDayKeys.Contains((id, day)))
                    {
                        skippedDup++;
                        continue;
                    }

                    pId.Value = id;
                    pDay.Value = day;
                    pRx.Value = reader.GetInt64(2);
                    pTx.Value = reader.GetInt64(3);
                    pInt.Value = reader.GetDouble(4);
                    pPeak.Value = reader.GetDouble(5);
                    pLong.Value = reader.GetDouble(6);
                    ins.ExecuteNonQuery();
                    existingDayKeys.Add((id, day));
                    importedDays++;
                }
            }

            tx.Commit();

            var postCheck = TrafficStore.CheckIntegrity(targetFull);
            if (!postCheck.IsHealthy)
            {
                return new OctetLedgerImportResult(false, backupPath, 0, 0, skippedDup, skippedAmbig,
                    $"Post-import integrity check failed: {string.Join("; ", postCheck.Messages)}");
            }

            return new OctetLedgerImportResult(true, backupPath, importedMinutes, importedDays, skippedDup, skippedAmbig);
        }
        catch (Exception ex) when (ex is SqliteException or IOException or InvalidDataException or UnauthorizedAccessException)
        {
            return new OctetLedgerImportResult(false, backupPath, 0, 0, 0, 0, ex.Message);
        }
    }

    private static OctetLedgerImportPreview InvalidPreview(string source, string error) =>
        new(source, false, 0, 0, 0, 0, 0, 0, 0, 0, 0, null, null, [], error);

    private static SqliteConnection OpenReadOnly(string path)
    {
        var conn = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadOnly,
            Cache = SqliteCacheMode.Private,
            Pooling = false
        }.ToString());
        conn.Open();
        return conn;
    }

    private static int ReadPragma(SqliteConnection conn, string pragma)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"PRAGMA {pragma};";
        return Convert.ToInt32(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    private static long ScalarLong(SqliteConnection conn, string sql)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        return Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    private static HashSet<string> ReadUserTables(SqliteConnection conn)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT name FROM sqlite_schema WHERE type = 'table' AND name NOT LIKE 'sqlite_%';";
        using var reader = cmd.ExecuteReader();
        while (reader.Read()) set.Add(reader.GetString(0));
        return set;
    }

    private static bool ColumnExists(SqliteConnection conn, string table, string column)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"PRAGMA table_info({table});";
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            if (string.Equals(reader.GetString(1), column, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static HashSet<(string, string)> ReadCompositeKeys(SqliteConnection conn, string sql, SqliteTransaction? tx = null)
    {
        var set = new HashSet<(string, string)>(StringPairOrdinalComparer.Instance);
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        using var reader = cmd.ExecuteReader();
        while (reader.Read()) set.Add((reader.GetString(0), reader.GetString(1)));
        return set;
    }

    private static HashSet<string> ReadTimeKeys(SqliteConnection conn, string sql, SqliteTransaction? tx = null)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        using var reader = cmd.ExecuteReader();
        while (reader.Read()) set.Add(reader.GetString(0));
        return set;
    }

    private static (DateTimeOffset? Earliest, DateTimeOffset? Latest) ReadDateRange(SqliteConnection conn, bool hasMinutes, bool hasDays)
    {
        DateTimeOffset? earliest = null, latest = null;
        void Merge(string sql)
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = sql;
            using var reader = cmd.ExecuteReader();
            if (!reader.Read()) return;
            if (!reader.IsDBNull(0) && DateTimeOffset.TryParse(reader.GetString(0), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var min))
                earliest = earliest is null || min < earliest ? min : earliest;
            if (!reader.IsDBNull(1) && DateTimeOffset.TryParse(reader.GetString(1), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var max))
                latest = latest is null || max > latest ? max : latest;
        }

        if (hasMinutes) Merge("SELECT MIN(minute_utc), MAX(minute_utc) FROM traffic_minute;");
        if (hasDays) Merge("SELECT MIN(day_utc), MAX(day_utc) FROM traffic_archive_day;");
        return (earliest, latest);
    }

    private sealed class StringPairOrdinalComparer : IEqualityComparer<(string, string)>
    {
        public static readonly StringPairOrdinalComparer Instance = new();
        public bool Equals((string, string) x, (string, string) y) =>
            string.Equals(x.Item1, y.Item1, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(x.Item2, y.Item2, StringComparison.Ordinal);
        public int GetHashCode((string, string) obj) =>
            HashCode.Combine(
                StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Item1),
                StringComparer.Ordinal.GetHashCode(obj.Item2));
    }
}
