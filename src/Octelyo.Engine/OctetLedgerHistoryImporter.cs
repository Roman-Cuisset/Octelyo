using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;
using Octelyo.Abstractions;
using OctetLedger.Core;

namespace Octelyo.Engine;

/// <summary>
/// Read-only inspector and atomic importer for OctetLedger SQLite databases (schema v6 or earlier).
/// Guarantees:
/// - Explicit source file path required; never reads or alters the owner's production OctetLedger database automatically.
/// - Source remains untouched (read-only access, WAL-aware fingerprinting to detect changes between preview and import).
/// - Strict deduplication and conflict classification across minute rows AND daily archive rows:
///   * Exact duplicate (same normalized key and identical payload) -> skipped as duplicate.
///   * Conflict (same normalized key, different bytes or stats) -> existing row preserved, source row skipped.
///   * Ambiguous overlap (same minute/day across different interface IDs, or minute-vs-day overlap in either direction,
///     including re-imports after retention archiving) -> existing data preserved, ambiguous row skipped.
/// - Never fabricates time distribution for daily archives and never double counts.
/// - Protects active collector baselines (never overwrites existing <c>adapter_state</c> rows; inserts historical-only
///   adapters with <c>last_observed_active = 0</c> and sentinel baselines so first local observation triggers a clean reset gap
///   instead of a fabricated delta).
/// - Collision-free backup naming and transaction-consistent integrity check (<c>PRAGMA integrity_check</c> and
///   <c>PRAGMA foreign_key_check</c>) executed BEFORE committing.
/// </summary>
public static class OctetLedgerHistoryImporter
{
    private const int ExpectedApplicationId = 0x4F4C4447; // OLDG
    private const double StatTolerance = 1e-6;

    public static OctetLedgerImportPreview Preview(
        string sourceDatabasePath,
        string targetDatabasePath,
        TimeZoneInfo? timeZone = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceDatabasePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetDatabasePath);

        var tz = timeZone ?? TimeZoneInfo.Local;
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

        var sourceHasWal = HasNonEmptyFile(sourceFull + "-wal");
        string sourceFingerprint;
        try
        {
            sourceFingerprint = ComputeSourceFingerprint(sourceFull);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return InvalidPreview(sourceFull, $"Unable to read source database fingerprint: {ex.Message}");
        }

        var check = TrafficStore.CheckIntegrity(sourceFull);
        if (!check.IsHealthy)
        {
            return InvalidPreview(sourceFull, $"Source integrity check failed: {string.Join("; ", check.Messages)}");
        }

        try
        {
            using var src = OpenReadOnly(sourceFull);
            var plan = AnalyzeImport(src, targetFull, targetTx: null, tz, sourceFull, sourceFingerprint, sourceHasWal);
            return plan.Preview;
        }
        catch (Exception ex) when (ex is SqliteException or IOException or InvalidDataException or UnauthorizedAccessException)
        {
            return InvalidPreview(sourceFull, ex.Message);
        }
    }

    public static OctetLedgerImportResult Import(
        string sourceDatabasePath,
        string targetDatabasePath,
        string? backupDirectory = null,
        string? expectedSourceFingerprint = null,
        TimeZoneInfo? timeZone = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceDatabasePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetDatabasePath);

        var tz = timeZone ?? TimeZoneInfo.Local;
        var sourceFull = Path.GetFullPath(sourceDatabasePath);
        var targetFull = Path.GetFullPath(targetDatabasePath);

        if (!File.Exists(sourceFull))
        {
            return new OctetLedgerImportResult(false, null, 0, 0, 0, 0, "Source database file does not exist.");
        }
        if (string.Equals(sourceFull, targetFull, StringComparison.OrdinalIgnoreCase))
        {
            return new OctetLedgerImportResult(false, null, 0, 0, 0, 0, "Source database must differ from the active Octelyo database.");
        }

        string currentFingerprint;
        try
        {
            currentFingerprint = ComputeSourceFingerprint(sourceFull);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new OctetLedgerImportResult(false, null, 0, 0, 0, 0, $"Unable to verify source database fingerprint: {ex.Message}");
        }

        if (!string.IsNullOrWhiteSpace(expectedSourceFingerprint) &&
            !string.Equals(expectedSourceFingerprint, currentFingerprint, StringComparison.Ordinal))
        {
            return new OctetLedgerImportResult(
                false,
                null,
                0,
                0,
                0,
                0,
                "Source database changed since preview. Refresh the preview before importing.");
        }

        var check = TrafficStore.CheckIntegrity(sourceFull);
        if (!check.IsHealthy)
        {
            return new OctetLedgerImportResult(
                false,
                null,
                0,
                0,
                0,
                0,
                $"Source integrity check failed: {string.Join("; ", check.Messages)}");
        }

        string? backupPath = null;
        bool committed = false;

        try
        {
            var targetExisted = File.Exists(targetFull) && new FileInfo(targetFull).Length > 0;
            // Ensure target schema exists using the shared engine without altering existing rows.
            using (var targetStore = new OctetLedgerTrafficHistoryStore(targetFull))
            {
                _ = targetStore.DatabasePath;
            }

            // Re-verify source wasn't mutated before opening read/write transaction.
            var preTxFingerprint = ComputeSourceFingerprint(sourceFull);
            if (!string.Equals(currentFingerprint, preTxFingerprint, StringComparison.Ordinal))
            {
                return new OctetLedgerImportResult(
                    false,
                    null,
                    0,
                    0,
                    0,
                    0,
                    "Source database changed during import preparation. Import aborted safely.");
            }

            using var src = OpenReadOnly(sourceFull);
            using var dst = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = targetFull,
                Mode = SqliteOpenMode.ReadWrite,
                Cache = SqliteCacheMode.Private,
                Pooling = false,
                DefaultTimeout = 10
            }.ToString());
            dst.Open();

            using (var pragmas = dst.CreateCommand())
            {
                pragmas.CommandText = "PRAGMA foreign_keys = ON; PRAGMA busy_timeout = 10000;";
                pragmas.ExecuteNonQuery();
            }

            // Create a collision-free, integrity-verified backup BEFORE writing.
            // Taking the backup immediately before acquiring BEGIN IMMEDIATE (or right inside if supported)
            // keeps it consistent even with an active collector; SQLite's online BackupDatabase API
            // always produces a transactionally consistent snapshot.
            if (targetExisted)
            {
                var dir = backupDirectory ?? Path.GetDirectoryName(targetFull) ?? ".";
                Directory.CreateDirectory(dir);
                backupPath = CreateUniqueBackupPath(dir);
                using (var backupConn = new SqliteConnection(new SqliteConnectionStringBuilder
                {
                    DataSource = backupPath,
                    Mode = SqliteOpenMode.ReadWriteCreate,
                    Cache = SqliteCacheMode.Private,
                    Pooling = false
                }.ToString()))
                {
                    backupConn.Open();
                    dst.BackupDatabase(backupConn);
                }

                var backupCheck = TrafficStore.CheckIntegrity(backupPath);
                if (!backupCheck.IsHealthy)
                {
                    TryDeleteFile(backupPath);
                    return new OctetLedgerImportResult(
                        false,
                        null,
                        0,
                        0,
                        0,
                        0,
                        $"Safety backup integrity check failed: {string.Join("; ", backupCheck.Messages)}");
                }
            }

            using var tx = dst.BeginTransaction(deferred: false);

            var plan = AnalyzeImportInternal(
                src,
                dst,
                tx,
                tz,
                sourceFull,
                currentFingerprint,
                HasNonEmptyFile(sourceFull + "-wal"));

            if (!plan.Preview.IsValid)
            {
                tx.Rollback();
                return new OctetLedgerImportResult(false, backupPath, 0, 0, 0, 0, plan.Preview.Error);
            }

            // 1. Resolve existing adapter_key mapping and insert missing adapter_state rows
            // WITHOUT overwriting active collector baselines (schema v7 requires unique integer adapter_key).
            var adapterKeys = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            long nextAdapterKey = 1;
            using (var readKeys = dst.CreateCommand())
            {
                readKeys.Transaction = tx;
                readKeys.CommandText = "SELECT interface_id, adapter_key FROM adapter_state;";
                using var r = readKeys.ExecuteReader();
                while (r.Read())
                {
                    var id = r.GetString(0);
                    var key = r.GetInt64(1);
                    adapterKeys[id] = key;
                    if (key >= nextAdapterKey) nextAdapterKey = key + 1;
                }
            }

            if (plan.AdaptersToInsert.Count > 0)
            {
                using var ins = dst.CreateCommand();
                ins.Transaction = tx;
                ins.CommandText = """
                    INSERT OR IGNORE INTO adapter_state(
                        interface_id, adapter_key, name, description, type, last_received, last_sent, last_seen_utc, last_observed_active)
                    VALUES ($id, $key, $name, $desc, $type, $rx, $tx, $seen, 0);
                    """;
                var pId = ins.Parameters.Add("$id", SqliteType.Text);
                var pKey = ins.Parameters.Add("$key", SqliteType.Integer);
                var pName = ins.Parameters.Add("$name", SqliteType.Text);
                var pDesc = ins.Parameters.Add("$desc", SqliteType.Text);
                var pType = ins.Parameters.Add("$type", SqliteType.Text);
                var pRx = ins.Parameters.Add("$rx", SqliteType.Integer);
                var pTx = ins.Parameters.Add("$tx", SqliteType.Integer);
                var pSeen = ins.Parameters.Add("$seen", SqliteType.Text);

                foreach (var a in plan.AdaptersToInsert)
                {
                    if (adapterKeys.ContainsKey(a.InterfaceId)) continue;
                    var assignedKey = nextAdapterKey++;
                    pId.Value = a.InterfaceId;
                    pKey.Value = assignedKey;
                    pName.Value = a.Name;
                    pDesc.Value = a.Description;
                    pType.Value = a.Type;
                    pRx.Value = long.MaxValue;
                    pTx.Value = long.MaxValue;
                    pSeen.Value = a.LastSeenUtc;
                    if (ins.ExecuteNonQuery() > 0)
                    {
                        adapterKeys[a.InterfaceId] = assignedKey;
                    }
                }
            }

            // 2. Insert validated, non-duplicate, non-conflicting, non-overlapping minute rows (schema v7).
            // Positive rows go to traffic_minute; measured zero rows go to traffic_zero_span.
            long importedMinutes = 0;
            if (plan.MinutesToInsert.Count > 0)
            {
                using var insPos = dst.CreateCommand();
                insPos.Transaction = tx;
                insPos.CommandText = """
                    INSERT INTO traffic_minute(
                        adapter_key, minute_epoch, bytes_received, bytes_sent, interval_seconds, peak_bytes_per_second, longest_interval_seconds)
                    VALUES ($key, $epoch, $rx, $tx, $intSec, $peak, $longSec);
                    """;
                var pKey = insPos.Parameters.Add("$key", SqliteType.Integer);
                var pEpoch = insPos.Parameters.Add("$epoch", SqliteType.Integer);
                var pRx = insPos.Parameters.Add("$rx", SqliteType.Integer);
                var pTx = insPos.Parameters.Add("$tx", SqliteType.Integer);
                var pInt = insPos.Parameters.Add("$intSec", SqliteType.Real);
                var pPeak = insPos.Parameters.Add("$peak", SqliteType.Real);
                var pLong = insPos.Parameters.Add("$longSec", SqliteType.Real);

                using var insZero = dst.CreateCommand();
                insZero.Transaction = tx;
                insZero.CommandText = """
                    INSERT OR IGNORE INTO traffic_zero_span(
                        adapter_key, start_minute_epoch, end_minute_epoch, interval_count, total_interval_seconds, longest_interval_seconds)
                    VALUES ($key, $epoch, $epoch, 1, $intSec, $longSec);
                    """;
                var zKey = insZero.Parameters.Add("$key", SqliteType.Integer);
                var zEpoch = insZero.Parameters.Add("$epoch", SqliteType.Integer);
                var zInt = insZero.Parameters.Add("$intSec", SqliteType.Real);
                var zLong = insZero.Parameters.Add("$longSec", SqliteType.Real);

                foreach (var m in plan.MinutesToInsert)
                {
                    if (!adapterKeys.TryGetValue(m.InterfaceId, out var aKey)) continue;
                    var epoch = m.Utc.ToUnixTimeSeconds();
                    if (m.BytesReceived == 0 && m.BytesSent == 0)
                    {
                        zKey.Value = aKey;
                        zEpoch.Value = epoch;
                        zInt.Value = m.IntervalSeconds;
                        zLong.Value = m.LongestIntervalSeconds;
                        insZero.ExecuteNonQuery();
                    }
                    else
                    {
                        pKey.Value = aKey;
                        pEpoch.Value = epoch;
                        pRx.Value = m.BytesReceived;
                        pTx.Value = m.BytesSent;
                        pInt.Value = m.IntervalSeconds;
                        pPeak.Value = m.PeakBytesPerSecond;
                        pLong.Value = m.LongestIntervalSeconds;
                        insPos.ExecuteNonQuery();
                    }
                    importedMinutes++;
                }
            }

            // 3. Insert validated, non-duplicate, non-conflicting, non-overlapping daily archive rows (schema v7).
            long importedDays = 0;
            if (plan.DaysToInsert.Count > 0)
            {
                using var ins = dst.CreateCommand();
                ins.Transaction = tx;
                ins.CommandText = """
                    INSERT INTO traffic_archive_day(
                        adapter_key, day_epoch, bytes_received, bytes_sent, interval_seconds, peak_bytes_per_second, longest_interval_seconds)
                    VALUES ($key, $epoch, $rx, $tx, $intSec, $peak, $longSec);
                    """;
                var pKey = ins.Parameters.Add("$key", SqliteType.Integer);
                var pEpoch = ins.Parameters.Add("$epoch", SqliteType.Integer);
                var pRx = ins.Parameters.Add("$rx", SqliteType.Integer);
                var pTx = ins.Parameters.Add("$tx", SqliteType.Integer);
                var pInt = ins.Parameters.Add("$intSec", SqliteType.Real);
                var pPeak = ins.Parameters.Add("$peak", SqliteType.Real);
                var pLong = ins.Parameters.Add("$longSec", SqliteType.Real);

                foreach (var d in plan.DaysToInsert)
                {
                    if (!adapterKeys.TryGetValue(d.InterfaceId, out var aKey)) continue;
                    pKey.Value = aKey;
                    pEpoch.Value = d.Utc.ToUnixTimeSeconds();
                    pRx.Value = d.BytesReceived;
                    pTx.Value = d.BytesSent;
                    pInt.Value = d.IntervalSeconds;
                    pPeak.Value = d.PeakBytesPerSecond;
                    pLong.Value = d.LongestIntervalSeconds;
                    ins.ExecuteNonQuery();
                    importedDays++;
                }
            }

            // 4. Verify integrity and foreign keys BEFORE committing the transaction.
            var preCommitIssues = VerifyIntegrityInTransaction(dst, tx);
            if (preCommitIssues.Count > 0)
            {
                tx.Rollback();
                return new OctetLedgerImportResult(
                    false,
                    backupPath,
                    0,
                    0,
                    plan.Preview.ExactDuplicateMinutes + plan.Preview.ExactDuplicateDays,
                    plan.Preview.AmbiguousOverlappingMinutes + plan.Preview.AmbiguousOverlappingDays,
                    $"Pre-commit integrity check failed (transaction rolled back): {string.Join("; ", preCommitIssues)}",
                    SkippedConflicts: plan.Preview.ConflictingMinutes + plan.Preview.ConflictingDays,
                    SkippedInvalid: plan.Preview.InvalidOrOrphanRows);
            }

            tx.Commit();
            committed = true;

            // Optional post-commit sanity check. Never overwrite the live DB automatically if it fails,
            // because an active collector may already have appended newer rows after commit.
            var postCheck = TrafficStore.CheckIntegrity(targetFull);
            if (!postCheck.IsHealthy)
            {
                var guidance = backupPath is not null
                    ? $"The transaction was already committed. Do NOT blindly replace the active database if the collector is running, or newer samples will be lost. Stop the collector first, inspect both databases, and restore from '{backupPath}' only if required."
                    : "The transaction was already committed. Stop the collector and run an integrity diagnostic before taking further action.";
                return new OctetLedgerImportResult(
                    false,
                    backupPath,
                    importedMinutes,
                    importedDays,
                    plan.Preview.ExactDuplicateMinutes + plan.Preview.ExactDuplicateDays,
                    plan.Preview.AmbiguousOverlappingMinutes + plan.Preview.AmbiguousOverlappingDays,
                    $"Post-commit integrity check failed: {string.Join("; ", postCheck.Messages)}",
                    SkippedConflicts: plan.Preview.ConflictingMinutes + plan.Preview.ConflictingDays,
                    SkippedInvalid: plan.Preview.InvalidOrOrphanRows,
                    CommittedBeforeFailure: true,
                    RecoveryGuidance: guidance);
            }

            return new OctetLedgerImportResult(
                true,
                backupPath,
                importedMinutes,
                importedDays,
                plan.Preview.ExactDuplicateMinutes + plan.Preview.ExactDuplicateDays,
                plan.Preview.AmbiguousOverlappingMinutes + plan.Preview.AmbiguousOverlappingDays,
                Error: null,
                SkippedConflicts: plan.Preview.ConflictingMinutes + plan.Preview.ConflictingDays,
                SkippedInvalid: plan.Preview.InvalidOrOrphanRows);
        }
        catch (Exception ex) when (ex is SqliteException or IOException or InvalidDataException or UnauthorizedAccessException or OverflowException)
        {
            var guidance = committed && backupPath is not null
                ? $"An error occurred after commit. The pre-import backup was preserved at '{backupPath}' without overwriting the active database (to avoid losing concurrent collector writes)."
                : null;
            return new OctetLedgerImportResult(
                false,
                backupPath,
                0,
                0,
                0,
                0,
                ex.Message,
                CommittedBeforeFailure: committed,
                RecoveryGuidance: guidance);
        }
    }

    private static ImportPlan AnalyzeImport(
        SqliteConnection src,
        string targetFull,
        SqliteTransaction? targetTx,
        TimeZoneInfo tz,
        string sourceFull,
        string sourceFingerprint,
        bool sourceHasWal)
    {
        if (!File.Exists(targetFull) || new FileInfo(targetFull).Length == 0)
        {
            return AnalyzeImportInternal(src, dst: null, targetTx: null, tz, sourceFull, sourceFingerprint, sourceHasWal);
        }

        using var dst = OpenReadOnly(targetFull);
        return AnalyzeImportInternal(src, dst, targetTx, tz, sourceFull, sourceFingerprint, sourceHasWal);
    }

    private static ImportPlan AnalyzeImportInternal(
        SqliteConnection src,
        SqliteConnection? dst,
        SqliteTransaction? targetTx,
        TimeZoneInfo tz,
        string sourceFull,
        string sourceFingerprint,
        bool sourceHasWal)
    {
        var appId = ReadPragma(src, "application_id");
        var version = ReadPragma(src, "user_version");
        if (appId != 0 && appId != ExpectedApplicationId)
        {
            return InvalidPlan(sourceFull, "Source database does not belong to OctetLedger.");
        }
        if (version > TrafficStore.CurrentSchemaVersion)
        {
            return InvalidPlan(sourceFull, $"Source schema version {version} is newer than supported version {TrafficStore.CurrentSchemaVersion}.");
        }

        var srcTables = ReadUserTables(src);
        var hasMinutes = srcTables.Contains("traffic_minute");
        var hasDays = srcTables.Contains("traffic_archive_day");
        var hasAdapters = srcTables.Contains("adapter_state");
        if (!hasAdapters || (!hasMinutes && !hasDays))
        {
            return InvalidPlan(sourceFull, "Source database is missing required OctetLedger traffic tables.");
        }

        var warnings = new List<string>();
        long invalidRows = 0;

        // Read source adapters with validation.
        var srcAdapters = new Dictionary<string, AdapterRow>(StringComparer.OrdinalIgnoreCase);
        using (var cmd = src.CreateCommand())
        {
            cmd.CommandText = "SELECT interface_id, name, description, type, last_received, last_sent, last_seen_utc FROM adapter_state;";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                if (reader.IsDBNull(0) || reader.IsDBNull(1) || reader.IsDBNull(2) || reader.IsDBNull(3) ||
                    reader.IsDBNull(4) || reader.IsDBNull(5) || reader.IsDBNull(6))
                {
                    invalidRows++;
                    continue;
                }

                var id = reader.GetString(0).Trim();
                var rx = reader.GetInt64(4);
                var txBytes = reader.GetInt64(5);
                var seenRaw = reader.GetString(6);
                if (string.IsNullOrWhiteSpace(id) || rx < 0 || txBytes < 0 || !TryNormalizeUtcTimestamp(seenRaw, out _, out var seenNorm))
                {
                    invalidRows++;
                    continue;
                }

                srcAdapters[id] = new AdapterRow(id, reader.GetString(1), reader.GetString(2), reader.GetString(3), rx, txBytes, seenNorm);
            }
        }

        // Read existing target state (inside tx if importing).
        var existingAdapterIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var existingMinutes = new Dictionary<(string InterfaceId, DateTimeOffset MinuteUtc), TrafficRow>(AdapterTimeKeyComparer.Instance);
        var existingMinuteTimes = new HashSet<DateTimeOffset>();
        var existingDays = new Dictionary<(string InterfaceId, DateTimeOffset DayUtc), TrafficRow>(AdapterTimeKeyComparer.Instance);
        var existingDayIntervals = new List<DayInterval>();

        if (dst is not null)
        {
            var dstTables = ReadUserTables(dst, targetTx);
            if (dstTables.Contains("adapter_state"))
            {
                using var cmd = dst.CreateCommand();
                cmd.Transaction = targetTx;
                cmd.CommandText = "SELECT interface_id FROM adapter_state;";
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    if (!reader.IsDBNull(0)) existingAdapterIds.Add(reader.GetString(0).Trim());
                }
            }

            if (dstTables.Contains("traffic_minute"))
            {
                var dstIsV7 = ColumnExists(dst, "traffic_minute", "adapter_key", targetTx);
                var dstHasMinStats = HasMinuteStatsColumns(dst, targetTx);
                using var cmd = dst.CreateCommand();
                cmd.Transaction = targetTx;
                cmd.CommandText = dstIsV7
                    ? """
                      SELECT s.interface_id, m.minute_epoch, m.bytes_received, m.bytes_sent,
                             m.interval_seconds, m.peak_bytes_per_second, m.longest_interval_seconds
                      FROM traffic_minute m
                      JOIN adapter_state s ON s.adapter_key = m.adapter_key;
                      """
                    : dstHasMinStats
                        ? "SELECT interface_id, minute_utc, bytes_received, bytes_sent, interval_seconds, peak_bytes_per_second, longest_interval_seconds FROM traffic_minute;"
                        : "SELECT interface_id, minute_utc, bytes_received, bytes_sent FROM traffic_minute;";
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    if (reader.IsDBNull(0) || reader.IsDBNull(1) || reader.IsDBNull(2) || reader.IsDBNull(3)) continue;
                    var id = reader.GetString(0).Trim();
                    DateTimeOffset utc;
                    string norm;
                    if (dstIsV7)
                    {
                        utc = DateTimeOffset.FromUnixTimeSeconds(reader.GetInt64(1));
                        norm = FormatUtc(utc);
                    }
                    else if (!TryNormalizeUtcTimestamp(reader.GetString(1), out utc, out norm))
                    {
                        continue;
                    }
                    var minuteUtc = TruncateToUtcMinute(utc);
                    var rx = reader.GetInt64(2);
                    var txBytes = reader.GetInt64(3);
                    var intSec = (dstIsV7 || dstHasMinStats) && !reader.IsDBNull(4) ? reader.GetDouble(4) : 60.0;
                    var peak = (dstIsV7 || dstHasMinStats) && !reader.IsDBNull(5) ? reader.GetDouble(5) : SafeRate(rx, txBytes, intSec);
                    var longSec = (dstIsV7 || dstHasMinStats) && !reader.IsDBNull(6) ? reader.GetDouble(6) : intSec;

                    existingMinutes[(id, minuteUtc)] = new TrafficRow(id, minuteUtc, norm, rx, txBytes, intSec, peak, longSec, dstIsV7 || dstHasMinStats);
                    existingMinuteTimes.Add(minuteUtc);
                }
            }

            if (dstTables.Contains("traffic_zero_span"))
            {
                using var cmd = dst.CreateCommand();
                cmd.Transaction = targetTx;
                cmd.CommandText = """
                    SELECT s.interface_id, z.start_minute_epoch, z.end_minute_epoch,
                           z.interval_count, z.total_interval_seconds, z.longest_interval_seconds
                    FROM traffic_zero_span z
                    JOIN adapter_state s ON s.adapter_key = z.adapter_key;
                    """;
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    var id = reader.GetString(0).Trim();
                    var startEpoch = reader.GetInt64(1);
                    var endEpoch = reader.GetInt64(2);
                    var count = Math.Max(1, reader.GetInt64(3));
                    var avgSec = reader.GetDouble(4) / count;
                    var longSec = reader.GetDouble(5);
                    for (var ep = startEpoch; ep <= endEpoch; ep += 60)
                    {
                        var minuteUtc = DateTimeOffset.FromUnixTimeSeconds(ep);
                        existingMinutes[(id, minuteUtc)] = new TrafficRow(id, minuteUtc, FormatUtc(minuteUtc), 0, 0, avgSec, 0, longSec, true);
                        existingMinuteTimes.Add(minuteUtc);
                    }
                }
            }

            if (dstTables.Contains("traffic_archive_day"))
            {
                var dstIsV7 = ColumnExists(dst, "traffic_archive_day", "adapter_key", targetTx);
                var dstHasDayStats = HasDayStatsColumns(dst, targetTx);
                using var cmd = dst.CreateCommand();
                cmd.Transaction = targetTx;
                cmd.CommandText = dstIsV7
                    ? """
                      SELECT s.interface_id, d.day_epoch, d.bytes_received, d.bytes_sent,
                             d.interval_seconds, d.peak_bytes_per_second, d.longest_interval_seconds
                      FROM traffic_archive_day d
                      JOIN adapter_state s ON s.adapter_key = d.adapter_key;
                      """
                    : dstHasDayStats
                        ? "SELECT interface_id, day_utc, bytes_received, bytes_sent, interval_seconds, peak_bytes_per_second, longest_interval_seconds FROM traffic_archive_day;"
                        : "SELECT interface_id, day_utc, bytes_received, bytes_sent FROM traffic_archive_day;";
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    if (reader.IsDBNull(0) || reader.IsDBNull(1) || reader.IsDBNull(2) || reader.IsDBNull(3)) continue;
                    var id = reader.GetString(0).Trim();
                    DateTimeOffset utc;
                    string norm;
                    if (dstIsV7)
                    {
                        utc = DateTimeOffset.FromUnixTimeSeconds(reader.GetInt64(1));
                        norm = FormatUtc(utc);
                    }
                    else if (!TryNormalizeUtcTimestamp(reader.GetString(1), out utc, out norm))
                    {
                        continue;
                    }
                    var rx = reader.GetInt64(2);
                    var txBytes = reader.GetInt64(3);
                    var intSec = (dstIsV7 || dstHasDayStats) && !reader.IsDBNull(4) ? reader.GetDouble(4) : 86400.0;
                    var peak = (dstIsV7 || dstHasDayStats) && !reader.IsDBNull(5) ? reader.GetDouble(5) : SafeRate(rx, txBytes, intSec);
                    var longSec = (dstIsV7 || dstHasDayStats) && !reader.IsDBNull(6) ? reader.GetDouble(6) : intSec;

                    existingDays[(id, utc)] = new TrafficRow(id, utc, norm, rx, txBytes, intSec, peak, longSec, dstIsV7 || dstHasDayStats);
                    existingDayIntervals.Add(ComputeDayInterval(id, utc, tz));
                }
            }
        }

        // Read & validate source minute rows.
        long srcMinuteTotal = 0, dupMinutes = 0, conflictMinutes = 0, ambigMinutes = 0;
        var srcMinutesValid = new List<TrafficRow>();
        var srcMinuteTimes = new HashSet<DateTimeOffset>();
        var seenSrcMinutes = new HashSet<(string InterfaceId, DateTimeOffset MinuteUtc)>(AdapterTimeKeyComparer.Instance);
        DateTimeOffset? earliest = null, latest = null;

        if (hasMinutes)
        {
            var srcIsV7 = ColumnExists(src, "traffic_minute", "adapter_key", null);
            var srcHasMinStats = HasMinuteStatsColumns(src, null);
            using var cmd = src.CreateCommand();
            cmd.CommandText = srcIsV7
                ? """
                  SELECT s.interface_id, m.minute_epoch, m.bytes_received, m.bytes_sent,
                         m.interval_seconds, m.peak_bytes_per_second, m.longest_interval_seconds
                  FROM traffic_minute m
                  JOIN adapter_state s ON s.adapter_key = m.adapter_key;
                  """
                : srcHasMinStats
                    ? "SELECT interface_id, minute_utc, bytes_received, bytes_sent, interval_seconds, peak_bytes_per_second, longest_interval_seconds FROM traffic_minute;"
                    : "SELECT interface_id, minute_utc, bytes_received, bytes_sent FROM traffic_minute;";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                srcMinuteTotal++;
                if (!TryReadValidatedTrafficRow(reader, srcIsV7 || srcHasMinStats, defaultInterval: 60.0, truncateToMinute: true, out var row, isEpochTimestamp: srcIsV7) ||
                    !srcAdapters.ContainsKey(row.InterfaceId))
                {
                    invalidRows++;
                    continue;
                }

                earliest = earliest is null || row.Utc < earliest ? row.Utc : earliest;
                latest = latest is null || row.Utc > latest ? row.Utc : latest;

                if (!seenSrcMinutes.Add((row.InterfaceId, row.Utc)))
                {
                    ambigMinutes++;
                    continue;
                }

                srcMinutesValid.Add(row);
                srcMinuteTimes.Add(row.Utc);
            }
        }

        if (srcTables.Contains("traffic_zero_span"))
        {
            using var cmd = src.CreateCommand();
            cmd.CommandText = """
                SELECT s.interface_id, z.start_minute_epoch, z.end_minute_epoch,
                       z.interval_count, z.total_interval_seconds, z.longest_interval_seconds
                FROM traffic_zero_span z
                JOIN adapter_state s ON s.adapter_key = z.adapter_key;
                """;
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                var id = reader.GetString(0).Trim();
                if (!srcAdapters.ContainsKey(id)) { invalidRows++; continue; }
                var startEpoch = reader.GetInt64(1);
                var endEpoch = reader.GetInt64(2);
                var count = Math.Max(1, reader.GetInt64(3));
                var avgSec = reader.GetDouble(4) / count;
                var longSec = reader.GetDouble(5);
                for (var ep = startEpoch; ep <= endEpoch; ep += 60)
                {
                    srcMinuteTotal++;
                    var utc = DateTimeOffset.FromUnixTimeSeconds(ep);
                    var row = new TrafficRow(id, utc, FormatUtc(utc), 0, 0, avgSec, 0, longSec, true);
                    earliest = earliest is null || utc < earliest ? utc : earliest;
                    latest = latest is null || utc > latest ? utc : latest;
                    if (!seenSrcMinutes.Add((id, utc))) { ambigMinutes++; continue; }
                    srcMinutesValid.Add(row);
                    srcMinuteTimes.Add(utc);
                }
            }
        }

        // Read & validate source daily archive rows.
        long srcDayTotal = 0, dupDays = 0, conflictDays = 0, ambigDays = 0;
        var srcDaysValid = new List<TrafficRow>();
        var seenSrcDays = new HashSet<(string InterfaceId, DateTimeOffset DayUtc)>(AdapterTimeKeyComparer.Instance);
        var srcDayIntervals = new List<DayInterval>();

        if (hasDays)
        {
            var srcIsV7 = ColumnExists(src, "traffic_archive_day", "adapter_key", null);
            var srcHasDayStats = HasDayStatsColumns(src, null);
            using var cmd = src.CreateCommand();
            cmd.CommandText = srcIsV7
                ? """
                  SELECT s.interface_id, d.day_epoch, d.bytes_received, d.bytes_sent,
                         d.interval_seconds, d.peak_bytes_per_second, d.longest_interval_seconds
                  FROM traffic_archive_day d
                  JOIN adapter_state s ON s.adapter_key = d.adapter_key;
                  """
                : srcHasDayStats
                    ? "SELECT interface_id, day_utc, bytes_received, bytes_sent, interval_seconds, peak_bytes_per_second, longest_interval_seconds FROM traffic_archive_day;"
                    : "SELECT interface_id, day_utc, bytes_received, bytes_sent FROM traffic_archive_day;";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                srcDayTotal++;
                if (!TryReadValidatedTrafficRow(reader, srcIsV7 || srcHasDayStats, defaultInterval: 86400.0, truncateToMinute: false, out var row, isEpochTimestamp: srcIsV7) ||
                    !srcAdapters.ContainsKey(row.InterfaceId))
                {
                    invalidRows++;
                    continue;
                }

                earliest = earliest is null || row.Utc < earliest ? row.Utc : earliest;
                latest = latest is null || row.Utc > latest ? row.Utc : latest;

                if (!seenSrcDays.Add((row.InterfaceId, row.Utc)))
                {
                    ambigDays++;
                    continue;
                }

                srcDaysValid.Add(row);
                srcDayIntervals.Add(ComputeDayInterval(row.InterfaceId, row.Utc, tz));
            }
        }

        // Classify source minute rows against existing target minutes, target daily archives, and source daily archives.
        var minutesToInsert = new List<TrafficRow>();
        var referencedAdapters = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var row in srcMinutesValid)
        {
            if (existingMinutes.TryGetValue((row.InterfaceId, row.Utc), out var existing))
            {
                if (RowsMatch(existing, row)) dupMinutes++;
                else conflictMinutes++;
                continue;
            }

            // Same minute timestamp under a different interface ID -> ambiguous (avoid double count).
            if (existingMinuteTimes.Contains(row.Utc))
            {
                ambigMinutes++;
                continue;
            }

            // Minute falls inside an already-archived target day (covers re-import after retention archiving!).
            if (existingDayIntervals.Any(iv => iv.Contains(row.Utc)))
            {
                ambigMinutes++;
                continue;
            }

            // Minute overlaps a daily archive inside the same source DB -> ambiguous; do not double count.
            if (srcDayIntervals.Any(iv => iv.Contains(row.Utc)))
            {
                ambigMinutes++;
                continue;
            }

            minutesToInsert.Add(row);
            referencedAdapters.Add(row.InterfaceId);
        }

        // Classify source daily archive rows against existing target days, target minutes, source minutes, and overlapping days.
        var daysToInsert = new List<TrafficRow>();
        var acceptedDayIntervals = new List<DayInterval>(existingDayIntervals);

        foreach (var row in srcDaysValid)
        {
            if (existingDays.TryGetValue((row.InterfaceId, row.Utc), out var existing))
            {
                if (RowsMatch(existing, row)) dupDays++;
                else conflictDays++;
                continue;
            }

            var interval = ComputeDayInterval(row.InterfaceId, row.Utc, tz);

            // Daily archive overlaps any existing or already-accepted daily archive (different interface ID or timezone offset).
            if (acceptedDayIntervals.Any(iv => iv.Overlaps(interval)))
            {
                ambigDays++;
                continue;
            }

            // Daily archive overlaps any existing minute row in target -> ambiguous; never double count or split artificially.
            if (existingMinuteTimes.Any(interval.Contains))
            {
                ambigDays++;
                continue;
            }

            // Daily archive overlaps any minute row inside the source DB itself -> ambiguous.
            if (srcMinuteTimes.Any(interval.Contains))
            {
                ambigDays++;
                continue;
            }

            daysToInsert.Add(row);
            acceptedDayIntervals.Add(interval);
            referencedAdapters.Add(row.InterfaceId);
        }

        // Determine missing adapter_state rows needed to satisfy FK constraints for rows being imported.
        var adaptersToInsert = referencedAdapters
            .Where(id => !existingAdapterIds.Contains(id))
            .Select(id => srcAdapters[id])
            .OrderBy(a => a.InterfaceId, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        if (dupMinutes > 0 || dupDays > 0)
        {
            warnings.Add($"Exact duplicate rows will be skipped ({dupMinutes} minute(s), {dupDays} day(s)).");
        }
        if (conflictMinutes > 0 || conflictDays > 0)
        {
            warnings.Add($"Conflicting rows with identical keys but different values will be skipped to preserve existing data ({conflictMinutes} minute(s), {conflictDays} day(s)).");
        }
        if (ambigMinutes > 0 || ambigDays > 0)
        {
            warnings.Add($"Ambiguous overlapping rows detected ({ambigMinutes} minute(s), {ambigDays} day(s)) across interfaces or minute/day boundaries; they will be skipped to prevent double counting.");
        }
        if (invalidRows > 0)
        {
            warnings.Add($"Invalid or orphan source rows ignored ({invalidRows}).");
        }
        if (sourceHasWal)
        {
            warnings.Add("Source database has an active WAL file; read-only import reads committed WAL frames without modifying the source.");
        }
        if (version < TrafficStore.CurrentSchemaVersion)
        {
            warnings.Add($"Legacy schema v{version} detected; missing statistics columns will use conservative defaults.");
        }

        var preview = new OctetLedgerImportPreview(
            sourceFull,
            IsValid: true,
            version,
            srcAdapters.Count,
            srcMinuteTotal,
            srcDayTotal,
            dupMinutes,
            dupDays,
            ambigMinutes,
            minutesToInsert.Count,
            daysToInsert.Count,
            earliest,
            latest,
            warnings,
            Error: null,
            AmbiguousOverlappingDays: ambigDays,
            ConflictingMinutes: conflictMinutes,
            ConflictingDays: conflictDays,
            InvalidOrOrphanRows: invalidRows,
            SourceFingerprint: sourceFingerprint,
            SourceHasWal: sourceHasWal);

        return new ImportPlan(preview, adaptersToInsert, minutesToInsert, daysToInsert);
    }

    private static bool TryReadValidatedTrafficRow(
        SqliteDataReader reader,
        bool hasStats,
        double defaultInterval,
        bool truncateToMinute,
        out TrafficRow row,
        bool isEpochTimestamp = false)
    {
        row = default!;
        if (reader.IsDBNull(0) || reader.IsDBNull(1) || reader.IsDBNull(2) || reader.IsDBNull(3))
        {
            return false;
        }

        var id = reader.GetString(0).Trim();
        if (string.IsNullOrWhiteSpace(id)) return false;

        DateTimeOffset utc;
        string norm;
        if (isEpochTimestamp)
        {
            utc = DateTimeOffset.FromUnixTimeSeconds(reader.GetInt64(1));
            norm = FormatUtc(utc);
        }
        else if (!TryNormalizeUtcTimestamp(reader.GetString(1), out utc, out norm))
        {
            return false;
        }

        if (truncateToMinute)
        {
            utc = TruncateToUtcMinute(utc);
            norm = FormatUtc(utc);
        }

        var rx = reader.GetInt64(2);
        var txBytes = reader.GetInt64(3);
        if (rx < 0 || txBytes < 0) return false;

        double totalBytesDouble;
        try
        {
            totalBytesDouble = checked(rx + txBytes);
        }
        catch (OverflowException)
        {
            return false;
        }

        double intSec = defaultInterval;
        double peak;
        double longSec = defaultInterval;

        if (hasStats)
        {
            if (reader.IsDBNull(4) || reader.IsDBNull(5) || reader.IsDBNull(6)) return false;
            intSec = reader.GetDouble(4);
            peak = reader.GetDouble(5);
            longSec = reader.GetDouble(6);
            if (!double.IsFinite(intSec) || intSec < 0 ||
                !double.IsFinite(peak) || peak < 0 ||
                !double.IsFinite(longSec) || longSec < 0)
            {
                return false;
            }
        }
        else
        {
            peak = totalBytesDouble / Math.Max(1.0, intSec);
        }

        row = new TrafficRow(id, utc, norm, rx, txBytes, intSec, peak, longSec, hasStats);
        return true;
    }

    private static bool RowsMatch(TrafficRow existing, TrafficRow candidate)
    {
        if (existing.BytesReceived != candidate.BytesReceived ||
            existing.BytesSent != candidate.BytesSent)
        {
            return false;
        }

        // If either side lacks stats columns (legacy schema v4 or earlier), exact byte match is treated as duplicate.
        if (!existing.HasStatsColumns || !candidate.HasStatsColumns)
        {
            return true;
        }

        return Math.Abs(existing.IntervalSeconds - candidate.IntervalSeconds) <= StatTolerance &&
               Math.Abs(existing.PeakBytesPerSecond - candidate.PeakBytesPerSecond) <= StatTolerance &&
               Math.Abs(existing.LongestIntervalSeconds - candidate.LongestIntervalSeconds) <= StatTolerance;
    }

    private static List<string> VerifyIntegrityInTransaction(SqliteConnection conn, SqliteTransaction tx)
    {
        var issues = new List<string>();
        using (var cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = "PRAGMA integrity_check;";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                var msg = reader.GetString(0);
                if (!string.Equals(msg, "ok", StringComparison.OrdinalIgnoreCase))
                {
                    issues.Add(msg);
                }
            }
        }

        using (var fk = conn.CreateCommand())
        {
            fk.Transaction = tx;
            fk.CommandText = "PRAGMA foreign_key_check;";
            using var reader = fk.ExecuteReader();
            if (reader.Read())
            {
                issues.Add($"Foreign key violation in table '{reader.GetString(0)}'.");
            }
        }

        return issues;
    }

    private static DayInterval ComputeDayInterval(string interfaceId, DateTimeOffset dayStartUtc, TimeZoneInfo tz)
    {
        var local = TimeZoneInfo.ConvertTime(dayStartUtc, tz);
        // Align to local calendar day when day_utc matches local midnight (OctetLedger.Core ApplyRetention convention);
        // otherwise use a conservative 24-hour UTC window starting at dayStartUtc.
        DateTimeOffset start = dayStartUtc;
        DateTimeOffset end;
        if (local.TimeOfDay == TimeSpan.Zero)
        {
            var nextLocalDate = local.Date.AddDays(1);
            var nextLocal = new DateTime(nextLocalDate.Year, nextLocalDate.Month, nextLocalDate.Day, 0, 0, 0, DateTimeKind.Unspecified);
            var nextOffset = tz.IsInvalidTime(nextLocal)
                ? tz.GetUtcOffset(nextLocal.AddHours(1))
                : tz.GetUtcOffset(nextLocal);
            end = new DateTimeOffset(nextLocal, nextOffset).ToUniversalTime();
            if (end <= start) end = start.AddHours(24);
        }
        else
        {
            end = start.AddHours(24);
        }
        return new DayInterval(interfaceId, start, end);
    }

    private static string CreateUniqueBackupPath(string directory)
    {
        while (true)
        {
            var stamp = DateTimeOffset.UtcNow.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture);
            var suffix = Guid.NewGuid().ToString("N")[..8];
            var candidate = Path.Combine(directory, $"octelyo.before-import-{stamp}-{suffix}.db");
            if (!File.Exists(candidate)) return candidate;
        }
    }

    public static string ComputeSourceFingerprint(string sourceDatabasePath)
    {
        var full = Path.GetFullPath(sourceDatabasePath);
        using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

        void HashFilePart(string label, string path)
        {
            hasher.AppendData(Encoding.UTF8.GetBytes(label));
            if (!File.Exists(path))
            {
                hasher.AppendData([0]);
                return;
            }
            var info = new FileInfo(path);
            hasher.AppendData([1]);
            hasher.AppendData(BitConverter.GetBytes(info.Length));
            hasher.AppendData(BitConverter.GetBytes(info.LastWriteTimeUtc.Ticks));
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var buffer = new byte[64 * 1024];
            int read;
            while ((read = fs.Read(buffer, 0, buffer.Length)) > 0)
            {
                hasher.AppendData(buffer.AsSpan(0, read));
            }
        }

        HashFilePart("main", full);
        HashFilePart("wal", full + "-wal");
        HashFilePart("journal", full + "-journal");
        return Convert.ToHexString(hasher.GetHashAndReset());
    }

    private static bool HasNonEmptyFile(string path) => File.Exists(path) && new FileInfo(path).Length > 0;

    private static bool TryNormalizeUtcTimestamp(string raw, out DateTimeOffset utc, out string normalized)
    {
        if (DateTimeOffset.TryParse(
                raw,
                CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind | DateTimeStyles.AssumeUniversal,
                out var parsed))
        {
            utc = parsed.ToUniversalTime();
            normalized = FormatUtc(utc);
            return true;
        }
        utc = default;
        normalized = string.Empty;
        return false;
    }

    private static DateTimeOffset TruncateToUtcMinute(DateTimeOffset utc)
    {
        var d = utc.ToUniversalTime().UtcDateTime;
        return new DateTimeOffset(d.Year, d.Month, d.Day, d.Hour, d.Minute, 0, TimeSpan.Zero);
    }

    private static string FormatUtc(DateTimeOffset utc) =>
        utc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    private static double SafeRate(long rx, long txBytes, double intervalSeconds) =>
        (rx + (double)txBytes) / Math.Max(1.0, intervalSeconds);

    private static bool HasMinuteStatsColumns(SqliteConnection conn, SqliteTransaction? tx) =>
        ColumnExists(conn, "traffic_minute", "interval_seconds", tx) &&
        ColumnExists(conn, "traffic_minute", "peak_bytes_per_second", tx) &&
        ColumnExists(conn, "traffic_minute", "longest_interval_seconds", tx);

    private static bool HasDayStatsColumns(SqliteConnection conn, SqliteTransaction? tx) =>
        ColumnExists(conn, "traffic_archive_day", "interval_seconds", tx) &&
        ColumnExists(conn, "traffic_archive_day", "peak_bytes_per_second", tx) &&
        ColumnExists(conn, "traffic_archive_day", "longest_interval_seconds", tx);

    private static OctetLedgerImportPreview InvalidPreview(string source, string error) =>
        new(source, false, 0, 0, 0, 0, 0, 0, 0, 0, 0, null, null, [], error);

    private static ImportPlan InvalidPlan(string source, string error) =>
        new(InvalidPreview(source, error), [], [], []);

    private static SqliteConnection OpenReadOnly(string path)
    {
        var conn = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadOnly,
            Cache = SqliteCacheMode.Private,
            Pooling = false,
            DefaultTimeout = 5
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

    private static HashSet<string> ReadUserTables(SqliteConnection conn, SqliteTransaction? tx = null)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT name FROM sqlite_schema WHERE type = 'table' AND name NOT LIKE 'sqlite_%';";
        using var reader = cmd.ExecuteReader();
        while (reader.Read()) set.Add(reader.GetString(0));
        return set;
    }

    private static bool ColumnExists(SqliteConnection conn, string table, string column, SqliteTransaction? tx = null)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = $"PRAGMA table_info({table});";
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            if (string.Equals(reader.GetString(1), column, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static void TryDeleteFile(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (IOException) { }
    }

    private sealed record AdapterRow(
        string InterfaceId,
        string Name,
        string Description,
        string Type,
        long LastReceived,
        long LastSent,
        string LastSeenUtc);

    private sealed record TrafficRow(
        string InterfaceId,
        DateTimeOffset Utc,
        string NormalizedTimestamp,
        long BytesReceived,
        long BytesSent,
        double IntervalSeconds,
        double PeakBytesPerSecond,
        double LongestIntervalSeconds,
        bool HasStatsColumns);

    private readonly record struct DayInterval(string InterfaceId, DateTimeOffset StartUtc, DateTimeOffset EndUtc)
    {
        public bool Contains(DateTimeOffset utc) => utc >= StartUtc && utc < EndUtc;
        public bool Overlaps(DayInterval other) => StartUtc < other.EndUtc && other.StartUtc < EndUtc;
    }

    private sealed record ImportPlan(
        OctetLedgerImportPreview Preview,
        IReadOnlyList<AdapterRow> AdaptersToInsert,
        IReadOnlyList<TrafficRow> MinutesToInsert,
        IReadOnlyList<TrafficRow> DaysToInsert);

    private sealed class AdapterTimeKeyComparer : IEqualityComparer<(string InterfaceId, DateTimeOffset Utc)>
    {
        public static readonly AdapterTimeKeyComparer Instance = new();
        public bool Equals((string InterfaceId, DateTimeOffset Utc) x, (string InterfaceId, DateTimeOffset Utc) y) =>
            string.Equals(x.InterfaceId, y.InterfaceId, StringComparison.OrdinalIgnoreCase) &&
            x.Utc == y.Utc;
        public int GetHashCode((string InterfaceId, DateTimeOffset Utc) obj) =>
            HashCode.Combine(StringComparer.OrdinalIgnoreCase.GetHashCode(obj.InterfaceId), obj.Utc);
    }
}
