using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Octelyo.Abstractions;

namespace Octelyo.Engine;

/// <summary>
/// Dedicated SQLite store for Octelyo budgets, persistent notification deduplication,
/// period rollover state, and historical exceedance/renewal events (<c>octelyo-budgets.db</c>).
/// Kept separate from <c>octelyo.db</c> because <c>OctetLedger.Core</c> v0.12.0 rejects unknown tables
/// during schema validation. Never shares data with OctetLedger.
/// </summary>
public sealed class BudgetStore : IDisposable
{
    public const int ApplicationId = 0x4F435442; // 'OCTB'
    public const int CurrentSchemaVersion = 1;

    private readonly SqliteConnection connection;
    private readonly Lock sync = new();

    public BudgetStore(string databasePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        DatabasePath = Path.GetFullPath(databasePath);
        var dir = Path.GetDirectoryName(DatabasePath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = DatabasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Private,
            Pooling = false,
            DefaultTimeout = 5
        }.ToString());
        connection.Open();

        EnsureInitialized();
    }

    public string DatabasePath { get; }

    private void EnsureInitialized()
    {
        using (var pragma = connection.CreateCommand())
        {
            pragma.CommandText = "PRAGMA journal_mode = WAL; PRAGMA synchronous = FULL; PRAGMA foreign_keys = ON; PRAGMA busy_timeout = 5000;";
            pragma.ExecuteNonQuery();
        }

        int appId;
        int userVersion;
        using (var probe = connection.CreateCommand())
        {
            probe.CommandText = "PRAGMA application_id;";
            appId = Convert.ToInt32(probe.ExecuteScalar(), CultureInfo.InvariantCulture);
            probe.CommandText = "PRAGMA user_version;";
            userVersion = Convert.ToInt32(probe.ExecuteScalar(), CultureInfo.InvariantCulture);
        }

        if (appId != 0 && appId != ApplicationId)
        {
            throw new InvalidDataException($"Database '{DatabasePath}' is not an Octelyo budgets database (application_id=0x{appId:X8}).");
        }

        if (userVersion > CurrentSchemaVersion)
        {
            throw new InvalidDataException($"Budgets database schema v{userVersion} is newer than supported v{CurrentSchemaVersion}.");
        }

        // Pre-migration backup when upgrading an existing schema version.
        if (userVersion > 0 && userVersion < CurrentSchemaVersion && File.Exists(DatabasePath))
        {
            CreatePreMigrationBackup(userVersion);
        }

        if (userVersion < CurrentSchemaVersion)
        {
            using var tx = connection.BeginTransaction(deferred: false);
            using var cmd = connection.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                CREATE TABLE IF NOT EXISTS budgets (
                    id TEXT PRIMARY KEY,
                    name TEXT NOT NULL,
                    is_enabled INTEGER NOT NULL DEFAULT 1,
                    limit_bytes INTEGER NOT NULL CHECK (limit_bytes > 0),
                    display_unit TEXT NOT NULL,
                    period_kind TEXT NOT NULL,
                    reset_day INTEGER NOT NULL,
                    direction TEXT NOT NULL,
                    scope_kind TEXT NOT NULL,
                    interface_id TEXT,
                    interface_name TEXT,
                    thresholds_json TEXT NOT NULL,
                    notifications_enabled INTEGER NOT NULL DEFAULT 1,
                    limit_revision INTEGER NOT NULL DEFAULT 1,
                    created_utc TEXT NOT NULL,
                    updated_utc TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS budget_notification_log (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    budget_id TEXT NOT NULL,
                    period_start_utc TEXT NOT NULL,
                    period_end_utc TEXT NOT NULL,
                    threshold_percent INTEGER NOT NULL,
                    limit_revision INTEGER NOT NULL,
                    consumed_bytes INTEGER NOT NULL,
                    limit_bytes INTEGER NOT NULL,
                    delivery_channel TEXT NOT NULL,
                    delivery_status TEXT NOT NULL,
                    detail TEXT,
                    created_utc TEXT NOT NULL,
                    FOREIGN KEY(budget_id) REFERENCES budgets(id) ON DELETE CASCADE,
                    UNIQUE(budget_id, period_start_utc, threshold_percent, limit_revision)
                );

                CREATE TABLE IF NOT EXISTS budget_history_event (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    budget_id TEXT NOT NULL,
                    budget_name TEXT NOT NULL,
                    event_kind TEXT NOT NULL,
                    period_start_utc TEXT NOT NULL,
                    period_end_utc TEXT NOT NULL,
                    consumed_bytes INTEGER NOT NULL,
                    limit_bytes INTEGER NOT NULL,
                    threshold_percent INTEGER,
                    is_partial_data INTEGER NOT NULL DEFAULT 0,
                    created_utc TEXT NOT NULL
                );

                CREATE INDEX IF NOT EXISTS idx_budget_history_created ON budget_history_event(created_utc DESC);
                CREATE INDEX IF NOT EXISTS idx_budget_history_budget ON budget_history_event(budget_id, period_start_utc);

                CREATE TABLE IF NOT EXISTS budget_period_state (
                    budget_id TEXT PRIMARY KEY,
                    last_period_start_utc TEXT NOT NULL,
                    last_period_end_utc TEXT NOT NULL,
                    last_consumed_bytes INTEGER NOT NULL,
                    last_is_partial INTEGER NOT NULL DEFAULT 0,
                    updated_utc TEXT NOT NULL,
                    FOREIGN KEY(budget_id) REFERENCES budgets(id) ON DELETE CASCADE
                );

                PRAGMA application_id = 1329812546;
                PRAGMA user_version = 1;
                """;
            cmd.ExecuteNonQuery();
            tx.Commit();
        }
    }

    private void CreatePreMigrationBackup(int fromVersion)
    {
        var dir = Path.GetDirectoryName(DatabasePath) ?? ".";
        var stamp = DateTimeOffset.UtcNow.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture);
        var backupPath = Path.Combine(dir, $"octelyo-budgets.v{fromVersion}.before-migrate-{stamp}-{Guid.NewGuid():N}.db");
        using var dst = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = backupPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Private,
            Pooling = false
        }.ToString());
        dst.Open();
        connection.BackupDatabase(dst);
    }

    public IntegrityCheckInfo CheckIntegrity()
    {
        lock (sync)
        {
            var issues = new List<string>();
            using (var cmd = connection.CreateCommand())
            {
                cmd.CommandText = "PRAGMA integrity_check;";
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    issues.Add(reader.GetString(0));
                }
            }
            using (var fk = connection.CreateCommand())
            {
                fk.CommandText = "PRAGMA foreign_key_check;";
                using var reader = fk.ExecuteReader();
                if (reader.Read())
                {
                    issues.Add($"Foreign key violation in table '{reader.GetString(0)}'.");
                }
            }
            var healthy = issues.Count == 1 && string.Equals(issues[0], "ok", StringComparison.OrdinalIgnoreCase);
            return new IntegrityCheckInfo(healthy, issues);
        }
    }

    public IReadOnlyList<BudgetDefinition> GetAllBudgets()
    {
        lock (sync)
        {
            var list = new List<BudgetDefinition>();
            using var cmd = connection.CreateCommand();
            cmd.CommandText = """
                SELECT id, name, is_enabled, limit_bytes, display_unit, period_kind, reset_day,
                       direction, scope_kind, interface_id, interface_name, thresholds_json,
                       notifications_enabled, limit_revision, created_utc, updated_utc
                FROM budgets
                ORDER BY is_enabled DESC, name COLLATE NOCASE ASC, created_utc ASC;
                """;
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                list.Add(ReadBudget(reader));
            }
            return list;
        }
    }

    public BudgetDefinition? GetBudget(string id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        lock (sync)
        {
            using var cmd = connection.CreateCommand();
            cmd.CommandText = """
                SELECT id, name, is_enabled, limit_bytes, display_unit, period_kind, reset_day,
                       direction, scope_kind, interface_id, interface_name, thresholds_json,
                       notifications_enabled, limit_revision, created_utc, updated_utc
                FROM budgets WHERE id = $id;
                """;
            cmd.Parameters.AddWithValue("$id", id);
            using var reader = cmd.ExecuteReader();
            return reader.Read() ? ReadBudget(reader) : null;
        }
    }

    public BudgetDefinition SaveBudget(BudgetDefinition input, DateTimeOffset? nowUtc = null)
    {
        ArgumentNullException.ThrowIfNull(input);
        ValidateBudget(input);

        var now = (nowUtc ?? DateTimeOffset.UtcNow).ToUniversalTime();
        var thresholds = BudgetUnitHelper.NormalizeThresholds(input.ThresholdsPercent);
        var normalizedResetDay = NormalizeResetDay(input.PeriodKind, input.ResetDay);
        var id = string.IsNullOrWhiteSpace(input.Id) ? $"budget-{Guid.NewGuid():N}" : input.Id.Trim();
        var ifaceId = input.ScopeKind == BudgetScopeKind.SpecificInterface && !string.IsNullOrWhiteSpace(input.InterfaceId)
            ? input.InterfaceId.Trim()
            : null;
        var ifaceName = ifaceId is not null ? input.InterfaceName?.Trim() : null;
        var name = input.Name.Trim().Normalize(System.Text.NormalizationForm.FormC);

        lock (sync)
        {
            using var tx = connection.BeginTransaction(deferred: false);
            var existing = GetBudgetInTx(tx, id);
            var limitRevision = existing is null
                ? 1
                : HasSemanticLimitChange(existing, input with { ResetDay = normalizedResetDay, ThresholdsPercent = thresholds, InterfaceId = ifaceId })
                    ? existing.LimitRevision + 1
                    : existing.LimitRevision;
            var createdUtc = existing?.CreatedUtc ?? now;

            using var cmd = connection.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO budgets (
                    id, name, is_enabled, limit_bytes, display_unit, period_kind, reset_day,
                    direction, scope_kind, interface_id, interface_name, thresholds_json,
                    notifications_enabled, limit_revision, created_utc, updated_utc)
                VALUES (
                    $id, $name, $enabled, $limit, $unit, $period, $resetDay,
                    $dir, $scope, $ifaceId, $ifaceName, $thresholds,
                    $notif, $rev, $created, $updated)
                ON CONFLICT(id) DO UPDATE SET
                    name = excluded.name,
                    is_enabled = excluded.is_enabled,
                    limit_bytes = excluded.limit_bytes,
                    display_unit = excluded.display_unit,
                    period_kind = excluded.period_kind,
                    reset_day = excluded.reset_day,
                    direction = excluded.direction,
                    scope_kind = excluded.scope_kind,
                    interface_id = excluded.interface_id,
                    interface_name = excluded.interface_name,
                    thresholds_json = excluded.thresholds_json,
                    notifications_enabled = excluded.notifications_enabled,
                    limit_revision = excluded.limit_revision,
                    updated_utc = excluded.updated_utc;
                """;
            cmd.Parameters.AddWithValue("$id", id);
            cmd.Parameters.AddWithValue("$name", name);
            cmd.Parameters.AddWithValue("$enabled", input.IsEnabled ? 1 : 0);
            cmd.Parameters.AddWithValue("$limit", input.LimitBytes);
            cmd.Parameters.AddWithValue("$unit", input.DisplayUnit.ToString());
            cmd.Parameters.AddWithValue("$period", input.PeriodKind.ToString());
            cmd.Parameters.AddWithValue("$resetDay", normalizedResetDay);
            cmd.Parameters.AddWithValue("$dir", input.Direction.ToString());
            cmd.Parameters.AddWithValue("$scope", input.ScopeKind.ToString());
            cmd.Parameters.AddWithValue("$ifaceId", (object?)ifaceId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$ifaceName", (object?)ifaceName ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$thresholds", JsonSerializer.Serialize(thresholds));
            cmd.Parameters.AddWithValue("$notif", input.NotificationsEnabled ? 1 : 0);
            cmd.Parameters.AddWithValue("$rev", limitRevision);
            cmd.Parameters.AddWithValue("$created", createdUtc.ToString("O", CultureInfo.InvariantCulture));
            cmd.Parameters.AddWithValue("$updated", now.ToString("O", CultureInfo.InvariantCulture));
            cmd.ExecuteNonQuery();

            tx.Commit();

            return new BudgetDefinition(
                id, name, input.IsEnabled, input.LimitBytes, input.DisplayUnit, input.PeriodKind,
                normalizedResetDay, input.Direction, input.ScopeKind, ifaceId, ifaceName,
                thresholds, input.NotificationsEnabled, limitRevision, createdUtc, now);
        }
    }

    public bool SetEnabled(string budgetId, bool isEnabled, DateTimeOffset? nowUtc = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(budgetId);
        var now = (nowUtc ?? DateTimeOffset.UtcNow).ToUniversalTime();
        lock (sync)
        {
            using var cmd = connection.CreateCommand();
            cmd.CommandText = "UPDATE budgets SET is_enabled = $enabled, updated_utc = $updated WHERE id = $id;";
            cmd.Parameters.AddWithValue("$id", budgetId);
            cmd.Parameters.AddWithValue("$enabled", isEnabled ? 1 : 0);
            cmd.Parameters.AddWithValue("$updated", now.ToString("O", CultureInfo.InvariantCulture));
            return cmd.ExecuteNonQuery() > 0;
        }
    }

    public bool DeleteBudget(string budgetId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(budgetId);
        lock (sync)
        {
            using var cmd = connection.CreateCommand();
            cmd.CommandText = "DELETE FROM budgets WHERE id = $id;";
            cmd.Parameters.AddWithValue("$id", budgetId);
            return cmd.ExecuteNonQuery() > 0;
        }
    }

    public HashSet<int> GetNotifiedThresholds(string budgetId, DateTimeOffset periodStartUtc, int limitRevision)
    {
        lock (sync)
        {
            var result = new HashSet<int>();
            using var cmd = connection.CreateCommand();
            cmd.CommandText = """
                SELECT threshold_percent FROM budget_notification_log
                WHERE budget_id = $id AND period_start_utc = $start AND limit_revision = $rev;
                """;
            cmd.Parameters.AddWithValue("$id", budgetId);
            cmd.Parameters.AddWithValue("$start", periodStartUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
            cmd.Parameters.AddWithValue("$rev", limitRevision);
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                result.Add(reader.GetInt32(0));
            }
            return result;
        }
    }

    public bool TryRecordNotification(
        string budgetId,
        DateTimeOffset periodStartUtc,
        DateTimeOffset periodEndUtc,
        int thresholdPercent,
        int limitRevision,
        long consumedBytes,
        long limitBytes,
        string deliveryChannel,
        string deliveryStatus,
        string? detail,
        DateTimeOffset createdUtc)
    {
        lock (sync)
        {
            using var cmd = connection.CreateCommand();
            cmd.CommandText = """
                INSERT OR IGNORE INTO budget_notification_log (
                    budget_id, period_start_utc, period_end_utc, threshold_percent, limit_revision,
                    consumed_bytes, limit_bytes, delivery_channel, delivery_status, detail, created_utc)
                VALUES (
                    $id, $start, $end, $thr, $rev, $consumed, $limit, $channel, $status, $detail, $created);
                """;
            cmd.Parameters.AddWithValue("$id", budgetId);
            cmd.Parameters.AddWithValue("$start", periodStartUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
            cmd.Parameters.AddWithValue("$end", periodEndUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
            cmd.Parameters.AddWithValue("$thr", thresholdPercent);
            cmd.Parameters.AddWithValue("$rev", limitRevision);
            cmd.Parameters.AddWithValue("$consumed", consumedBytes);
            cmd.Parameters.AddWithValue("$limit", limitBytes);
            cmd.Parameters.AddWithValue("$channel", deliveryChannel);
            cmd.Parameters.AddWithValue("$status", deliveryStatus);
            cmd.Parameters.AddWithValue("$detail", (object?)detail ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$created", createdUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
            return cmd.ExecuteNonQuery() > 0;
        }
    }

    public void RecordHistoryEvent(
        string budgetId,
        string budgetName,
        string eventKind,
        DateTimeOffset periodStartUtc,
        DateTimeOffset periodEndUtc,
        long consumedBytes,
        long limitBytes,
        int? thresholdPercent,
        bool isPartialData,
        DateTimeOffset createdUtc)
    {
        lock (sync)
        {
            using var cmd = connection.CreateCommand();
            cmd.CommandText = """
                INSERT INTO budget_history_event (
                    budget_id, budget_name, event_kind, period_start_utc, period_end_utc,
                    consumed_bytes, limit_bytes, threshold_percent, is_partial_data, created_utc)
                VALUES (
                    $id, $name, $kind, $start, $end, $consumed, $limit, $thr, $partial, $created);
                """;
            cmd.Parameters.AddWithValue("$id", budgetId);
            cmd.Parameters.AddWithValue("$name", budgetName);
            cmd.Parameters.AddWithValue("$kind", eventKind);
            cmd.Parameters.AddWithValue("$start", periodStartUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
            cmd.Parameters.AddWithValue("$end", periodEndUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
            cmd.Parameters.AddWithValue("$consumed", consumedBytes);
            cmd.Parameters.AddWithValue("$limit", limitBytes);
            cmd.Parameters.AddWithValue("$thr", thresholdPercent.HasValue ? thresholdPercent.Value : DBNull.Value);
            cmd.Parameters.AddWithValue("$partial", isPartialData ? 1 : 0);
            cmd.Parameters.AddWithValue("$created", createdUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
            cmd.ExecuteNonQuery();
        }
    }

    public (DateTimeOffset StartUtc, DateTimeOffset EndUtc, long ConsumedBytes, bool IsPartial)? GetPeriodState(string budgetId)
    {
        lock (sync)
        {
            using var cmd = connection.CreateCommand();
            cmd.CommandText = """
                SELECT last_period_start_utc, last_period_end_utc, last_consumed_bytes, last_is_partial
                FROM budget_period_state WHERE budget_id = $id;
                """;
            cmd.Parameters.AddWithValue("$id", budgetId);
            using var reader = cmd.ExecuteReader();
            if (!reader.Read()) return null;
            return (
                ParseUtc(reader.GetString(0)),
                ParseUtc(reader.GetString(1)),
                reader.GetInt64(2),
                reader.GetInt32(3) != 0);
        }
    }

    public void UpsertPeriodState(
        string budgetId,
        DateTimeOffset periodStartUtc,
        DateTimeOffset periodEndUtc,
        long consumedBytes,
        bool isPartialData,
        DateTimeOffset updatedUtc)
    {
        lock (sync)
        {
            using var cmd = connection.CreateCommand();
            cmd.CommandText = """
                INSERT INTO budget_period_state (
                    budget_id, last_period_start_utc, last_period_end_utc, last_consumed_bytes, last_is_partial, updated_utc)
                VALUES ($id, $start, $end, $consumed, $partial, $updated)
                ON CONFLICT(budget_id) DO UPDATE SET
                    last_period_start_utc = excluded.last_period_start_utc,
                    last_period_end_utc = excluded.last_period_end_utc,
                    last_consumed_bytes = excluded.last_consumed_bytes,
                    last_is_partial = excluded.last_is_partial,
                    updated_utc = excluded.updated_utc;
                """;
            cmd.Parameters.AddWithValue("$id", budgetId);
            cmd.Parameters.AddWithValue("$start", periodStartUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
            cmd.Parameters.AddWithValue("$end", periodEndUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
            cmd.Parameters.AddWithValue("$consumed", consumedBytes);
            cmd.Parameters.AddWithValue("$partial", isPartialData ? 1 : 0);
            cmd.Parameters.AddWithValue("$updated", updatedUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
            cmd.ExecuteNonQuery();
        }
    }

    public IReadOnlyList<BudgetHistoryEntry> GetHistory(int limit = 100)
    {
        lock (sync)
        {
            var list = new List<BudgetHistoryEntry>();
            using var cmd = connection.CreateCommand();
            cmd.CommandText = """
                SELECT id, budget_id, budget_name, event_kind, period_start_utc, period_end_utc,
                       consumed_bytes, limit_bytes, threshold_percent, is_partial_data, created_utc
                FROM budget_history_event
                ORDER BY created_utc DESC, id DESC
                LIMIT $limit;
                """;
            cmd.Parameters.AddWithValue("$limit", Math.Clamp(limit, 1, 1000));
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                list.Add(new BudgetHistoryEntry(
                    reader.GetInt64(0),
                    reader.GetString(1),
                    reader.GetString(2),
                    reader.GetString(3),
                    ParseUtc(reader.GetString(4)),
                    ParseUtc(reader.GetString(5)),
                    reader.GetInt64(6),
                    reader.GetInt64(7),
                    reader.IsDBNull(8) ? null : reader.GetInt32(8),
                    reader.GetInt32(9) != 0,
                    ParseUtc(reader.GetString(10))));
            }
            return list;
        }
    }

    public IReadOnlyList<BudgetNotificationRecord> GetNotificationLog(int limit = 100)
    {
        lock (sync)
        {
            var list = new List<BudgetNotificationRecord>();
            using var cmd = connection.CreateCommand();
            cmd.CommandText = """
                SELECT id, budget_id, period_start_utc, period_end_utc, threshold_percent, limit_revision,
                       consumed_bytes, limit_bytes, delivery_channel, delivery_status, detail, created_utc
                FROM budget_notification_log
                ORDER BY created_utc DESC, id DESC
                LIMIT $limit;
                """;
            cmd.Parameters.AddWithValue("$limit", Math.Clamp(limit, 1, 1000));
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                list.Add(new BudgetNotificationRecord(
                    reader.GetInt64(0),
                    reader.GetString(1),
                    ParseUtc(reader.GetString(2)),
                    ParseUtc(reader.GetString(3)),
                    reader.GetInt32(4),
                    reader.GetInt32(5),
                    reader.GetInt64(6),
                    reader.GetInt64(7),
                    reader.GetString(8),
                    reader.GetString(9),
                    reader.IsDBNull(10) ? null : reader.GetString(10),
                    ParseUtc(reader.GetString(11))));
            }
            return list;
        }
    }

    private BudgetDefinition? GetBudgetInTx(SqliteTransaction tx, string id)
    {
        using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT id, name, is_enabled, limit_bytes, display_unit, period_kind, reset_day,
                   direction, scope_kind, interface_id, interface_name, thresholds_json,
                   notifications_enabled, limit_revision, created_utc, updated_utc
            FROM budgets WHERE id = $id;
            """;
        cmd.Parameters.AddWithValue("$id", id);
        using var reader = cmd.ExecuteReader();
        return reader.Read() ? ReadBudget(reader) : null;
    }

    private static BudgetDefinition ReadBudget(SqliteDataReader r)
    {
        var thresholdsJson = r.GetString(11);
        int[] thresholds;
        try { thresholds = JsonSerializer.Deserialize<int[]>(thresholdsJson) ?? []; }
        catch (JsonException) { thresholds = []; }

        return new BudgetDefinition(
            Id: r.GetString(0),
            Name: r.GetString(1),
            IsEnabled: r.GetInt32(2) != 0,
            LimitBytes: r.GetInt64(3),
            DisplayUnit: Enum.TryParse<BudgetDisplayUnit>(r.GetString(4), out var unit) ? unit : BudgetDisplayUnit.GiB,
            PeriodKind: Enum.TryParse<BudgetPeriodKind>(r.GetString(5), out var period) ? period : BudgetPeriodKind.Monthly,
            ResetDay: r.GetInt32(6),
            Direction: Enum.TryParse<BudgetDirectionKind>(r.GetString(7), out var dir) ? dir : BudgetDirectionKind.Total,
            ScopeKind: Enum.TryParse<BudgetScopeKind>(r.GetString(8), out var scope) ? scope : BudgetScopeKind.AllIncludedInterfaces,
            InterfaceId: r.IsDBNull(9) ? null : r.GetString(9),
            InterfaceName: r.IsDBNull(10) ? null : r.GetString(10),
            ThresholdsPercent: BudgetUnitHelper.NormalizeThresholds(thresholds),
            NotificationsEnabled: r.GetInt32(12) != 0,
            LimitRevision: r.GetInt32(13),
            CreatedUtc: ParseUtc(r.GetString(14)),
            UpdatedUtc: ParseUtc(r.GetString(15)));
    }

    private static void ValidateBudget(BudgetDefinition b)
    {
        if (string.IsNullOrWhiteSpace(b.Name))
            throw new ArgumentException("Budget name is required.", nameof(b));
        if (b.LimitBytes <= 0)
            throw new ArgumentOutOfRangeException(nameof(b), "Budget limit must be positive.");
        if (b.ScopeKind == BudgetScopeKind.SpecificInterface && string.IsNullOrWhiteSpace(b.InterfaceId))
            throw new ArgumentException("Specific interface scope requires an interface ID.", nameof(b));
    }

    public static int NormalizeResetDay(BudgetPeriodKind period, int rawDay) => period switch
    {
        BudgetPeriodKind.Daily => 1,
        BudgetPeriodKind.Weekly => Math.Clamp(rawDay, 1, 7),
        BudgetPeriodKind.Monthly => Math.Clamp(rawDay, 1, 31),
        _ => 1
    };

    private static bool HasSemanticLimitChange(BudgetDefinition existing, BudgetDefinition updated)
    {
        if (existing.LimitBytes != updated.LimitBytes ||
            existing.PeriodKind != updated.PeriodKind ||
            existing.ResetDay != updated.ResetDay ||
            existing.Direction != updated.Direction ||
            existing.ScopeKind != updated.ScopeKind ||
            !string.Equals(existing.InterfaceId, updated.InterfaceId, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return !existing.ThresholdsPercent.SequenceEqual(updated.ThresholdsPercent);
    }

    private static DateTimeOffset ParseUtc(string raw) =>
        DateTimeOffset.Parse(raw, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind).ToUniversalTime();

    public void Dispose() => connection.Dispose();
}
