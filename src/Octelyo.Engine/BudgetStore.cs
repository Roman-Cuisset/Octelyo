using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Octelyo.Abstractions;

namespace Octelyo.Engine;

/// <summary>
/// Dedicated SQLite store for Octelyo budgets, transactional notification outbox/deduplication,
/// period rollover state, and historical exceedance/renewal events (<c>octelyo-budgets.db</c>).
/// Kept separate from <c>octelyo.db</c> because <c>OctetLedger.Core</c> v0.13.0 rejects unknown tables
/// during schema validation. Never shares data with OctetLedger.
/// </summary>
public sealed class BudgetStore : IDisposable
{
    public const int ApplicationId = 0x4F435442; // 'OCTB'
    public const int CurrentSchemaVersion = 2;

    private static readonly HashSet<string> ExpectedTables = new(StringComparer.OrdinalIgnoreCase)
    {
        "budgets",
        "budget_notification_log",
        "budget_history_event",
        "budget_period_state"
    };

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

        try
        {
            connection.Open();
            EnsureInitialized();
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    public string DatabasePath { get; }

    private void EnsureInitialized()
    {
        int appId;
        int userVersion;
        List<string> existingTables;

        // Probe identity BEFORE enabling WAL or writing anything to a potentially foreign file.
        using (var probe = connection.CreateCommand())
        {
            probe.CommandText = "PRAGMA application_id;";
            appId = Convert.ToInt32(probe.ExecuteScalar(), CultureInfo.InvariantCulture);
            probe.CommandText = "PRAGMA user_version;";
            userVersion = Convert.ToInt32(probe.ExecuteScalar(), CultureInfo.InvariantCulture);
            existingTables = ReadUserTables(probe);
        }

        if (appId != 0 && appId != ApplicationId)
        {
            throw new InvalidDataException($"Database '{DatabasePath}' is not an Octelyo budgets database (application_id=0x{appId:X8}).");
        }

        if (appId == 0 && existingTables.Count > 0)
        {
            var hasForeignTable = existingTables.Any(t => !ExpectedTables.Contains(t));
            if (hasForeignTable || userVersion == 0)
            {
                throw new InvalidDataException($"Database '{DatabasePath}' is a non-empty foreign database (application_id=0) and will not be modified.");
            }
        }

        if (userVersion > CurrentSchemaVersion)
        {
            throw new InvalidDataException($"Budgets database schema v{userVersion} is newer than supported v{CurrentSchemaVersion}.");
        }

        if (userVersion > 0 && existingTables.Count > 0 && existingTables.Any(t => !ExpectedTables.Contains(t)))
        {
            throw new InvalidDataException($"Database '{DatabasePath}' contains unexpected tables and failed Octelyo budgets identity validation.");
        }

        using (var pragma = connection.CreateCommand())
        {
            pragma.CommandText = "PRAGMA journal_mode = WAL; PRAGMA synchronous = FULL; PRAGMA foreign_keys = ON; PRAGMA busy_timeout = 5000;";
            pragma.ExecuteNonQuery();
        }

        // Pre-migration backup with integrity verification when upgrading an existing schema version.
        if (userVersion > 0 && userVersion < CurrentSchemaVersion && File.Exists(DatabasePath))
        {
            var backupPath = CreateVerifiedPreMigrationBackup(userVersion);
            if (backupPath is null)
            {
                throw new InvalidDataException($"Failed to create a verified pre-migration backup before migrating budgets database v{userVersion} -> v{CurrentSchemaVersion}.");
            }
        }

        if (userVersion == 0)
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
                    limit_revision INTEGER NOT NULL DEFAULT 1 CHECK (limit_revision >= 1),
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
                    attempt_count INTEGER NOT NULL DEFAULT 0,
                    next_attempt_utc TEXT,
                    expires_utc TEXT,
                    last_attempt_utc TEXT,
                    FOREIGN KEY(budget_id) REFERENCES budgets(id) ON DELETE CASCADE,
                    UNIQUE(budget_id, period_start_utc, threshold_percent, limit_revision)
                );

                CREATE INDEX IF NOT EXISTS idx_budget_notif_due ON budget_notification_log(delivery_status, next_attempt_utc);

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
                PRAGMA user_version = 2;
                """;
            cmd.ExecuteNonQuery();
            tx.Commit();
        }
        else if (userVersion == 1)
        {
            MigrateV1ToV2();
        }
    }

    private void MigrateV1ToV2()
    {
        using var tx = connection.BeginTransaction(deferred: false);
        var columns = ReadTableColumns(tx, "budget_notification_log");
        if (!columns.Contains("attempt_count"))
        {
            ExecInTx(tx, "ALTER TABLE budget_notification_log ADD COLUMN attempt_count INTEGER NOT NULL DEFAULT 0;");
        }
        if (!columns.Contains("next_attempt_utc"))
        {
            ExecInTx(tx, "ALTER TABLE budget_notification_log ADD COLUMN next_attempt_utc TEXT;");
        }
        if (!columns.Contains("expires_utc"))
        {
            ExecInTx(tx, "ALTER TABLE budget_notification_log ADD COLUMN expires_utc TEXT;");
        }
        if (!columns.Contains("last_attempt_utc"))
        {
            ExecInTx(tx, "ALTER TABLE budget_notification_log ADD COLUMN last_attempt_utc TEXT;");
        }
        ExecInTx(tx, "CREATE INDEX IF NOT EXISTS idx_budget_notif_due ON budget_notification_log(delivery_status, next_attempt_utc);");
        // Preserve existing v1 'Delivered' records honestly as 'AcceptedBySystem' (since v1 could not verify visual display).
        ExecInTx(tx, "UPDATE budget_notification_log SET delivery_status = 'AcceptedBySystem', detail = COALESCE(detail, 'migrated_from_v1_delivered') WHERE delivery_status = 'Delivered';");
        ExecInTx(tx, "PRAGMA application_id = 1329812546; PRAGMA user_version = 2;");
        tx.Commit();
    }

    private string? CreateVerifiedPreMigrationBackup(int fromVersion)
    {
        var dir = Path.GetDirectoryName(DatabasePath) ?? ".";
        var stamp = DateTimeOffset.UtcNow.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture);
        var backupPath = Path.Combine(dir, $"octelyo-budgets.v{fromVersion}.before-migrate-{stamp}-{Guid.NewGuid():N}.db");
        using (var dst = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = backupPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Private,
            Pooling = false
        }.ToString()))
        {
            dst.Open();
            connection.BackupDatabase(dst);
            using var check = dst.CreateCommand();
            check.CommandText = "PRAGMA integrity_check;";
            var result = Convert.ToString(check.ExecuteScalar(), CultureInfo.InvariantCulture);
            if (!string.Equals(result, "ok", StringComparison.OrdinalIgnoreCase))
            {
                dst.Close();
                try { File.Delete(backupPath); } catch (IOException) { }
                return null;
            }
        }
        return backupPath;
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

    public void BackupTo(string destinationPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);
        var fullDest = Path.GetFullPath(destinationPath);
        var dir = Path.GetDirectoryName(fullDest);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        lock (sync)
        {
            using var dst = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = fullDest,
                Mode = SqliteOpenMode.ReadWriteCreate,
                Cache = SqliteCacheMode.Private,
                Pooling = false
            }.ToString());
            dst.Open();
            connection.BackupDatabase(dst);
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

    /// <summary>
    /// Atomically checks whether the budget moved to a new period, records a single idempotent
    /// <c>period_reset</c> history event preserving the historical limit, and updates <c>budget_period_state</c>.
    /// </summary>
    public bool CommitPeriodStateAndRollover(
        string budgetId,
        string budgetName,
        DateTimeOffset newPeriodStartUtc,
        DateTimeOffset newPeriodEndUtc,
        long consumedBytes,
        long limitBytes,
        bool isPartialData,
        DateTimeOffset nowUtc)
    {
        lock (sync)
        {
            using var tx = connection.BeginTransaction(deferred: false);
            var rolledOver = false;

            DateTimeOffset? prevStart = null;
            DateTimeOffset? prevEnd = null;
            long prevConsumed = 0;
            bool prevPartial = false;

            using (var sel = connection.CreateCommand())
            {
                sel.Transaction = tx;
                sel.CommandText = """
                    SELECT last_period_start_utc, last_period_end_utc, last_consumed_bytes, last_is_partial
                    FROM budget_period_state WHERE budget_id = $id;
                    """;
                sel.Parameters.AddWithValue("$id", budgetId);
                using var reader = sel.ExecuteReader();
                if (reader.Read())
                {
                    prevStart = ParseUtc(reader.GetString(0));
                    prevEnd = ParseUtc(reader.GetString(1));
                    prevConsumed = reader.GetInt64(2);
                    prevPartial = reader.GetInt32(3) != 0;
                }
            }

            if (prevStart.HasValue && prevStart.Value < newPeriodStartUtc.ToUniversalTime())
            {
                InsertHistoryEventInTx(
                    tx, budgetId, budgetName, "period_reset",
                    prevStart.Value, prevEnd ?? newPeriodStartUtc,
                    prevConsumed, limitBytes, thresholdPercent: null,
                    prevPartial, nowUtc);
                rolledOver = true;
            }

            using (var up = connection.CreateCommand())
            {
                up.Transaction = tx;
                up.CommandText = """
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
                up.Parameters.AddWithValue("$id", budgetId);
                up.Parameters.AddWithValue("$start", FormatUtc(newPeriodStartUtc));
                up.Parameters.AddWithValue("$end", FormatUtc(newPeriodEndUtc));
                up.Parameters.AddWithValue("$consumed", consumedBytes);
                up.Parameters.AddWithValue("$partial", isPartialData ? 1 : 0);
                up.Parameters.AddWithValue("$updated", FormatUtc(nowUtc));
                up.ExecuteNonQuery();
            }

            tx.Commit();
            return rolledOver;
        }
    }

    public HashSet<int> GetRecordedThresholds(string budgetId, DateTimeOffset periodStartUtc, int limitRevision)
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
            cmd.Parameters.AddWithValue("$start", FormatUtc(periodStartUtc));
            cmd.Parameters.AddWithValue("$rev", limitRevision);
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                result.Add(reader.GetInt32(0));
            }
            return result;
        }
    }

    public HashSet<int> GetNotifiedThresholds(string budgetId, DateTimeOffset periodStartUtc, int limitRevision) =>
        GetRecordedThresholds(budgetId, periodStartUtc, limitRevision);

    /// <summary>
    /// Atomically persists threshold-crossing history event(s) and outbox notification records BEFORE
    /// any external shell notification call. Prevents both crash-induced duplicate notifications and
    /// lost events.
    /// </summary>
    public bool EnqueueCrossedThresholdsTransactionally(
        string budgetId,
        string budgetName,
        DateTimeOffset periodStartUtc,
        DateTimeOffset periodEndUtc,
        IReadOnlyList<int> newlyCrossedThresholds,
        int highestThreshold,
        int limitRevision,
        long consumedBytes,
        long limitBytes,
        bool isPartialData,
        bool notificationsEnabled,
        string deliveryChannel,
        DateTimeOffset expiresUtc,
        DateTimeOffset createdUtc)
    {
        if (newlyCrossedThresholds.Count == 0) return false;
        lock (sync)
        {
            using var tx = connection.BeginTransaction(deferred: false);
            var insertedPrimary = false;

            foreach (var thr in newlyCrossedThresholds)
            {
                var isPrimary = thr == highestThreshold;
                var status = isPrimary
                    ? (notificationsEnabled ? "Pending" : "SuppressedOrQuiet")
                    : "CollapsedIntoHigherThreshold";
                var detail = isPrimary
                    ? (notificationsEnabled ? null : "muted_by_settings")
                    : $"collapsed_into_{highestThreshold}";

                using var cmd = connection.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = """
                    INSERT OR IGNORE INTO budget_notification_log (
                        budget_id, period_start_utc, period_end_utc, threshold_percent, limit_revision,
                        consumed_bytes, limit_bytes, delivery_channel, delivery_status, detail, created_utc,
                        attempt_count, next_attempt_utc, expires_utc, last_attempt_utc)
                    VALUES (
                        $id, $start, $end, $thr, $rev, $consumed, $limit, $channel, $status, $detail, $created,
                        0, $nextAttempt, $expires, NULL);
                    """;
                cmd.Parameters.AddWithValue("$id", budgetId);
                cmd.Parameters.AddWithValue("$start", FormatUtc(periodStartUtc));
                cmd.Parameters.AddWithValue("$end", FormatUtc(periodEndUtc));
                cmd.Parameters.AddWithValue("$thr", thr);
                cmd.Parameters.AddWithValue("$rev", limitRevision);
                cmd.Parameters.AddWithValue("$consumed", consumedBytes);
                cmd.Parameters.AddWithValue("$limit", limitBytes);
                cmd.Parameters.AddWithValue("$channel", deliveryChannel);
                cmd.Parameters.AddWithValue("$status", status);
                cmd.Parameters.AddWithValue("$detail", (object?)detail ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$created", FormatUtc(createdUtc));
                cmd.Parameters.AddWithValue("$nextAttempt", isPrimary && notificationsEnabled ? FormatUtc(createdUtc) : DBNull.Value);
                cmd.Parameters.AddWithValue("$expires", FormatUtc(expiresUtc));

                var affected = cmd.ExecuteNonQuery();
                if (affected > 0 && isPrimary)
                {
                    insertedPrimary = true;
                    var kind = thr >= 100 || consumedBytes > limitBytes ? "exceeded" : "threshold_reached";
                    InsertHistoryEventInTx(
                        tx, budgetId, budgetName, kind, periodStartUtc, periodEndUtc,
                        consumedBytes, limitBytes, thr, isPartialData, createdUtc);
                }
            }

            tx.Commit();
            return insertedPrimary;
        }
    }

    public IReadOnlyList<BudgetNotificationRecord> GetDueNotifications(DateTimeOffset nowUtc, int maxAttempts, int limit = 16)
    {
        lock (sync)
        {
            var list = new List<BudgetNotificationRecord>();
            using var cmd = connection.CreateCommand();
            cmd.CommandText = """
                SELECT id, budget_id, period_start_utc, period_end_utc, threshold_percent, limit_revision,
                       consumed_bytes, limit_bytes, delivery_channel, delivery_status, detail, created_utc,
                       attempt_count, next_attempt_utc, expires_utc, last_attempt_utc
                FROM budget_notification_log
                WHERE delivery_status IN ('Pending', 'TemporaryFailure')
                  AND attempt_count < $maxAttempts
                  AND (next_attempt_utc IS NULL OR next_attempt_utc <= $now)
                ORDER BY created_utc ASC, id ASC
                LIMIT $limit;
                """;
            cmd.Parameters.AddWithValue("$maxAttempts", Math.Clamp(maxAttempts, 1, 20));
            cmd.Parameters.AddWithValue("$now", FormatUtc(nowUtc));
            cmd.Parameters.AddWithValue("$limit", Math.Clamp(limit, 1, 100));
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                list.Add(ReadNotificationRecord(reader));
            }
            return list;
        }
    }

    public bool TryMarkNotificationSending(long notificationId, DateTimeOffset nowUtc)
    {
        lock (sync)
        {
            using var cmd = connection.CreateCommand();
            cmd.CommandText = """
                UPDATE budget_notification_log
                SET delivery_status = 'Sending',
                    attempt_count = attempt_count + 1,
                    last_attempt_utc = $now
                WHERE id = $id
                  AND delivery_status IN ('Pending', 'TemporaryFailure');
                """;
            cmd.Parameters.AddWithValue("$id", notificationId);
            cmd.Parameters.AddWithValue("$now", FormatUtc(nowUtc));
            return cmd.ExecuteNonQuery() > 0;
        }
    }

    public void UpdateNotificationOutcome(
        long notificationId,
        string deliveryStatus,
        string deliveryChannel,
        string? detail,
        DateTimeOffset? nextAttemptUtc,
        DateTimeOffset updatedUtc)
    {
        lock (sync)
        {
            using var cmd = connection.CreateCommand();
            cmd.CommandText = """
                UPDATE budget_notification_log
                SET delivery_status = $status,
                    delivery_channel = $channel,
                    detail = $detail,
                    next_attempt_utc = $nextAttempt,
                    last_attempt_utc = $updated
                WHERE id = $id;
                """;
            cmd.Parameters.AddWithValue("$id", notificationId);
            cmd.Parameters.AddWithValue("$status", deliveryStatus);
            cmd.Parameters.AddWithValue("$channel", deliveryChannel);
            cmd.Parameters.AddWithValue("$detail", (object?)detail ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$nextAttempt", nextAttemptUtc.HasValue ? FormatUtc(nextAttemptUtc.Value) : DBNull.Value);
            cmd.Parameters.AddWithValue("$updated", FormatUtc(updatedUtc));
            cmd.ExecuteNonQuery();
        }
    }

    public int RecoverStaleSendingNotifications(DateTimeOffset olderThanUtc, DateTimeOffset nowUtc)
    {
        lock (sync)
        {
            using var cmd = connection.CreateCommand();
            cmd.CommandText = """
                UPDATE budget_notification_log
                SET delivery_status = 'UnknownAfterRestart',
                    detail = 'interrupted_during_dispatch',
                    next_attempt_utc = NULL,
                    last_attempt_utc = $now
                WHERE delivery_status = 'Sending'
                  AND (last_attempt_utc IS NULL OR last_attempt_utc <= $cutoff);
                """;
            cmd.Parameters.AddWithValue("$cutoff", FormatUtc(olderThanUtc));
            cmd.Parameters.AddWithValue("$now", FormatUtc(nowUtc));
            return cmd.ExecuteNonQuery();
        }
    }

    public int ExpireStaleNotifications(DateTimeOffset nowUtc)
    {
        lock (sync)
        {
            using var cmd = connection.CreateCommand();
            cmd.CommandText = """
                UPDATE budget_notification_log
                SET delivery_status = 'Expired',
                    detail = 'expired_before_dispatch',
                    next_attempt_utc = NULL
                WHERE delivery_status IN ('Pending', 'TemporaryFailure')
                  AND expires_utc IS NOT NULL
                  AND expires_utc <= $now;
                """;
            cmd.Parameters.AddWithValue("$now", FormatUtc(nowUtc));
            return cmd.ExecuteNonQuery();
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
                    consumed_bytes, limit_bytes, delivery_channel, delivery_status, detail, created_utc,
                    attempt_count, next_attempt_utc, expires_utc, last_attempt_utc)
                VALUES (
                    $id, $start, $end, $thr, $rev, $consumed, $limit, $channel, $status, $detail, $created,
                    1, NULL, NULL, $created);
                """;
            cmd.Parameters.AddWithValue("$id", budgetId);
            cmd.Parameters.AddWithValue("$start", FormatUtc(periodStartUtc));
            cmd.Parameters.AddWithValue("$end", FormatUtc(periodEndUtc));
            cmd.Parameters.AddWithValue("$thr", thresholdPercent);
            cmd.Parameters.AddWithValue("$rev", limitRevision);
            cmd.Parameters.AddWithValue("$consumed", consumedBytes);
            cmd.Parameters.AddWithValue("$limit", limitBytes);
            cmd.Parameters.AddWithValue("$channel", deliveryChannel);
            cmd.Parameters.AddWithValue("$status", deliveryStatus);
            cmd.Parameters.AddWithValue("$detail", (object?)detail ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$created", FormatUtc(createdUtc));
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
            using var tx = connection.BeginTransaction(deferred: false);
            InsertHistoryEventInTx(
                tx, budgetId, budgetName, eventKind, periodStartUtc, periodEndUtc,
                consumedBytes, limitBytes, thresholdPercent, isPartialData, createdUtc);
            tx.Commit();
        }
    }

    private void InsertHistoryEventInTx(
        SqliteTransaction tx,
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
        using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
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
        cmd.Parameters.AddWithValue("$start", FormatUtc(periodStartUtc));
        cmd.Parameters.AddWithValue("$end", FormatUtc(periodEndUtc));
        cmd.Parameters.AddWithValue("$consumed", consumedBytes);
        cmd.Parameters.AddWithValue("$limit", limitBytes);
        cmd.Parameters.AddWithValue("$thr", thresholdPercent.HasValue ? thresholdPercent.Value : DBNull.Value);
        cmd.Parameters.AddWithValue("$partial", isPartialData ? 1 : 0);
        cmd.Parameters.AddWithValue("$created", FormatUtc(createdUtc));
        cmd.ExecuteNonQuery();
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
            cmd.Parameters.AddWithValue("$start", FormatUtc(periodStartUtc));
            cmd.Parameters.AddWithValue("$end", FormatUtc(periodEndUtc));
            cmd.Parameters.AddWithValue("$consumed", consumedBytes);
            cmd.Parameters.AddWithValue("$partial", isPartialData ? 1 : 0);
            cmd.Parameters.AddWithValue("$updated", FormatUtc(updatedUtc));
            cmd.ExecuteNonQuery();
        }
    }

    /// <summary>Clears historical exceedance events and notification logs while preserving budget definitions.</summary>
    public void ClearHistoryAndNotifications()
    {
        lock (sync)
        {
            using var tx = connection.BeginTransaction(deferred: false);
            ExecInTx(tx, "DELETE FROM budget_notification_log; DELETE FROM budget_history_event; DELETE FROM budget_period_state;");
            tx.Commit();
        }
    }

    /// <summary>Marks any queued pending notifications as Expired (used after backup restore to avoid stale re-alerts).</summary>
    public int SuppressPendingNotificationsAfterRestore(DateTimeOffset nowUtc)
    {
        lock (sync)
        {
            using var cmd = connection.CreateCommand();
            cmd.CommandText = """
                UPDATE budget_notification_log
                SET delivery_status = 'Expired',
                    detail = 'suppressed_after_restore',
                    next_attempt_utc = NULL,
                    last_attempt_utc = $now
                WHERE delivery_status IN ('Pending', 'Sending', 'TemporaryFailure');
                """;
            cmd.Parameters.AddWithValue("$now", FormatUtc(nowUtc));
            return cmd.ExecuteNonQuery();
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
            cmd.Parameters.AddWithValue("$limit", Math.Clamp(limit, 1, 10000));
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
                       consumed_bytes, limit_bytes, delivery_channel, delivery_status, detail, created_utc,
                       attempt_count, next_attempt_utc, expires_utc, last_attempt_utc
                FROM budget_notification_log
                ORDER BY created_utc DESC, id DESC
                LIMIT $limit;
                """;
            cmd.Parameters.AddWithValue("$limit", Math.Clamp(limit, 1, 10000));
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                list.Add(ReadNotificationRecord(reader));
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

    private static BudgetNotificationRecord ReadNotificationRecord(SqliteDataReader r) =>
        new(
            r.GetInt64(0),
            r.GetString(1),
            ParseUtc(r.GetString(2)),
            ParseUtc(r.GetString(3)),
            r.GetInt32(4),
            r.GetInt32(5),
            r.GetInt64(6),
            r.GetInt64(7),
            r.GetString(8),
            r.GetString(9),
            r.IsDBNull(10) ? null : r.GetString(10),
            ParseUtc(r.GetString(11)),
            r.FieldCount > 12 ? r.GetInt32(12) : 0,
            r.FieldCount > 13 && !r.IsDBNull(13) ? ParseUtc(r.GetString(13)) : null,
            r.FieldCount > 14 && !r.IsDBNull(14) ? ParseUtc(r.GetString(14)) : null,
            r.FieldCount > 15 && !r.IsDBNull(15) ? ParseUtc(r.GetString(15)) : null);

    private static BudgetDefinition ReadBudget(SqliteDataReader r)
    {
        var id = r.GetString(0);
        var limitBytes = r.GetInt64(3);
        if (limitBytes <= 0)
            throw new InvalidDataException($"Corrupted budget '{id}': limit_bytes must be positive (found {limitBytes}).");

        var unitRaw = r.GetString(4);
        if (!Enum.TryParse<BudgetDisplayUnit>(unitRaw, ignoreCase: false, out var unit) || !Enum.IsDefined(unit))
            throw new InvalidDataException($"Corrupted budget '{id}': invalid display_unit '{unitRaw}'.");

        var periodRaw = r.GetString(5);
        if (!Enum.TryParse<BudgetPeriodKind>(periodRaw, ignoreCase: false, out var period) || !Enum.IsDefined(period))
            throw new InvalidDataException($"Corrupted budget '{id}': invalid period_kind '{periodRaw}'.");

        var resetDay = r.GetInt32(6);
        if (period == BudgetPeriodKind.Weekly && resetDay is < 1 or > 7)
            throw new InvalidDataException($"Corrupted budget '{id}': invalid weekly reset_day {resetDay}.");
        if (period == BudgetPeriodKind.Monthly && resetDay is < 1 or > 31)
            throw new InvalidDataException($"Corrupted budget '{id}': invalid monthly reset_day {resetDay}.");

        var dirRaw = r.GetString(7);
        if (!Enum.TryParse<BudgetDirectionKind>(dirRaw, ignoreCase: false, out var dir) || !Enum.IsDefined(dir))
            throw new InvalidDataException($"Corrupted budget '{id}': invalid direction '{dirRaw}'.");

        var scopeRaw = r.GetString(8);
        if (!Enum.TryParse<BudgetScopeKind>(scopeRaw, ignoreCase: false, out var scope) || !Enum.IsDefined(scope))
            throw new InvalidDataException($"Corrupted budget '{id}': invalid scope_kind '{scopeRaw}'.");

        var thresholdsJson = r.GetString(11);
        int[] thresholds;
        try
        {
            thresholds = JsonSerializer.Deserialize<int[]>(thresholdsJson)
                ?? throw new InvalidDataException($"Corrupted budget '{id}': thresholds_json is null.");
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"Corrupted budget '{id}': invalid thresholds_json '{thresholdsJson}'.", ex);
        }

        var revision = r.GetInt32(13);
        if (revision < 1)
            throw new InvalidDataException($"Corrupted budget '{id}': invalid limit_revision {revision}.");

        return new BudgetDefinition(
            Id: id,
            Name: r.GetString(1),
            IsEnabled: r.GetInt32(2) != 0,
            LimitBytes: limitBytes,
            DisplayUnit: unit,
            PeriodKind: period,
            ResetDay: resetDay,
            Direction: dir,
            ScopeKind: scope,
            InterfaceId: r.IsDBNull(9) ? null : r.GetString(9),
            InterfaceName: r.IsDBNull(10) ? null : r.GetString(10),
            ThresholdsPercent: BudgetUnitHelper.NormalizeThresholds(thresholds),
            NotificationsEnabled: r.GetInt32(12) != 0,
            LimitRevision: revision,
            CreatedUtc: ParseUtc(r.GetString(14)),
            UpdatedUtc: ParseUtc(r.GetString(15)));
    }

    private static void ValidateBudget(BudgetDefinition b)
    {
        if (string.IsNullOrWhiteSpace(b.Name))
            throw new ArgumentException("Budget name is required.", nameof(b));
        if (b.LimitBytes <= 0)
            throw new ArgumentOutOfRangeException(nameof(b), "Budget limit must be positive.");
        if (!Enum.IsDefined(b.DisplayUnit))
            throw new ArgumentOutOfRangeException(nameof(b), "Invalid display unit.");
        if (!Enum.IsDefined(b.PeriodKind))
            throw new ArgumentOutOfRangeException(nameof(b), "Invalid period kind.");
        if (!Enum.IsDefined(b.Direction))
            throw new ArgumentOutOfRangeException(nameof(b), "Invalid direction.");
        if (!Enum.IsDefined(b.ScopeKind))
            throw new ArgumentOutOfRangeException(nameof(b), "Invalid scope kind.");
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

    private static List<string> ReadUserTables(SqliteCommand cmd)
    {
        cmd.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite_%';";
        var list = new List<string>();
        using var r = cmd.ExecuteReader();
        while (r.Read()) list.Add(r.GetString(0));
        return list;
    }

    private HashSet<string> ReadTableColumns(SqliteTransaction tx, string tableName)
    {
        var cols = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = $"PRAGMA table_info({tableName});";
        using var r = cmd.ExecuteReader();
        while (r.Read()) cols.Add(r.GetString(1));
        return cols;
    }

    private void ExecInTx(SqliteTransaction tx, string sql)
    {
        using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    private static string FormatUtc(DateTimeOffset value) =>
        value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    private static DateTimeOffset ParseUtc(string raw) =>
        DateTimeOffset.Parse(raw, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind).ToUniversalTime();

    public void Dispose() => connection.Dispose();
}
