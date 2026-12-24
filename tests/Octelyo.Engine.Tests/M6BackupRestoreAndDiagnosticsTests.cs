using System.Globalization;
using System.IO.Compression;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Octelyo.Abstractions;
using Octelyo.Engine;

namespace Octelyo.Engine.Tests;

public sealed class M6BackupRestoreAndDiagnosticsTests : IDisposable
{
    private static readonly JsonSerializerOptions CamelJson = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private readonly string tempDir;
    private readonly OctelyoPlatformPaths paths;
    private readonly OctelyoSettingsStore settingsStore;

    public M6BackupRestoreAndDiagnosticsTests()
    {
        tempDir = Path.Combine(Path.GetTempPath(), $"octelyo-m6-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        paths = new OctelyoPlatformPaths(tempDir);
        settingsStore = new OctelyoSettingsStore(paths.SettingsPath);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true); }
        catch (IOException) { }
    }

    private void SeedAllThreeDatabases()
    {
        var now = new DateTimeOffset(2026, 12, 24, 12, 0, 0, TimeSpan.Zero);

        settingsStore.Update(_ => new AppSettings(
            LanguageCode: "fr-FR",
            ThemeMode: AppThemeMode.Dark,
            CollectionConsentGranted: true,
            AutomaticBackups: false,
            AppRetentionRawDays: 30,
            AppRetentionDailyDays: 730));

        // 1. octelyo.db (WAL active!)
        using (var t = new OctetLedgerTrafficHistoryStore(paths.DatabasePath))
        {
            t.CollectCurrent(() => [new("wifi-1", "Wi-Fi", "Intel Wi-Fi", "Wireless80211", "Up", 1_000_000_000, 1000, 500, now.AddMinutes(-5), true, InterfaceClassification.Physical)]);
            t.CollectCurrent(() => [new("wifi-1", "Wi-Fi", "Intel Wi-Fi", "Wireless80211", "Up", 1_000_000_000, 500_000_000, 100_000_000, now, true, InterfaceClassification.Physical)]);
        }

        // 2. octelyo-apps.db
        using (var apps = new AppTrafficHistoryStore(paths.AppsDatabasePath))
        {
            var id = new AppIdentityInfo("app-1", "Firefox", "firefox.exe", null, "Mozilla", "Browser", null, false, false, false);
            var batch = new AppFlushBatch([new AppTrafficBucket(id, now.AddMinutes(-2), 1000, 200, 900, 150, 100, 50, false)], [], BatchId: 1);
            apps.SaveBatch(batch);
        }

        // 3. octelyo-budgets.db
        using (var b = new BudgetStore(paths.BudgetsDatabasePath))
        {
            var def = b.SaveBudget(new BudgetDefinition(
                "", "Maison", true, 50L * 1024 * 1024 * 1024, BudgetDisplayUnit.GiB,
                BudgetPeriodKind.Monthly, 1, BudgetDirectionKind.Total, BudgetScopeKind.AllIncludedInterfaces,
                null, null, [50, 80, 100], true, 1, now, now), now);
            var period = BudgetEvaluationService.ResolvePeriodBounds(BudgetPeriodKind.Monthly, 1, now, TimeZoneInfo.Utc);
            b.EnqueueCrossedThresholdsTransactionally(def.Id, def.Name, period.StartUtc, period.EndUtc,
                [80], 80, 1, 40L * 1024 * 1024 * 1024, def.LimitBytes, false, true, "test", period.EndUtc, now);
        }
    }

    [Fact]
    public void FullBackupWithThreeDbsAndRestorePreservesAllDataAndResetsBaselines()
    {
        SeedAllThreeDatabases();
        var svc = new OctelyoBackupService(paths, settingsStore);

        // Create backup with all 3 DBs + settings.json.
        var created = svc.CreateBackup(isAutomatic: false);
        Assert.True(created.Succeeded, created.Error);
        Assert.NotNull(created.ArchivePath);
        Assert.NotNull(created.Manifest);
        Assert.Equal(4, created.Manifest!.Files.Count);
        Assert.Contains("integrity", created.Manifest.IntegrityNote, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("authenticity", created.Manifest.IntegrityNote, StringComparison.OrdinalIgnoreCase);

        // Verify SHA-256 & integrity pass.
        var valid = OctelyoBackupService.ValidateArchive(created.ArchivePath!, runSqliteIntegrityChecks: true);
        Assert.True(valid.IsValid, valid.Error);

        // Modify live state drastically.
        settingsStore.Update(s => s with { LanguageCode = "de", CollectionConsentGranted = false });
        using (var b = new BudgetStore(paths.BudgetsDatabasePath))
        {
            foreach (var x in b.GetAllBudgets()) b.DeleteBudget(x.Id);
        }

        // Restore backup (preserving current consent = false!).
        var restored = svc.RestoreBackup(created.ArchivePath!, preserveCurrentConsent: true);
        Assert.True(restored.Succeeded, restored.Error);
        Assert.NotNull(restored.SafetyBackupPath);
        Assert.True(File.Exists(restored.SafetyBackupPath!));
        Assert.Equal(4, restored.FilesRestored);

        // Settings restored (language fr-FR) while respecting current consent (false).
        var loadedSettings = settingsStore.Load();
        Assert.Equal("fr-FR", loadedSettings.LanguageCode);
        Assert.False(loadedSettings.CollectionConsentGranted);

        // Budget restored & queued pending notification suppressed to avoid stale re-alert!
        using (var b = new BudgetStore(paths.BudgetsDatabasePath))
        {
            Assert.Single(b.GetAllBudgets());
            var logs = b.GetNotificationLog();
            Assert.Single(logs);
            Assert.Equal("Expired", logs[0].DeliveryStatus);
            Assert.Equal("suppressed_after_restore", logs[0].Detail);
        }

        // adapter_state baselines reset to long.MaxValue sentinel (foreign keys preserved, no double-counting!).
        using (var conn = new SqliteConnection($"Data Source={paths.DatabasePath};Mode=ReadOnly;Pooling=false"))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT last_received, last_sent FROM adapter_state;";
            using var r = cmd.ExecuteReader();
            Assert.True(r.Read());
            Assert.Equal(long.MaxValue, r.GetInt64(0));
            Assert.Equal(long.MaxValue, r.GetInt64(1));
        }
    }

    [Fact]
    public void BackupWorksWhenOnlySomeDatabasesExist()
    {
        settingsStore.Update(_ => new AppSettings(LanguageCode: "en-US"));
        var svc = new OctelyoBackupService(paths, settingsStore);
        var res = svc.CreateBackup();
        Assert.True(res.Succeeded, res.Error);
        Assert.Single(res.Manifest!.Files);
        Assert.Equal("settings.json", res.Manifest.Files[0].Name);
    }

    [Fact]
    public void ValidatorRejectsTamperedChecksumPathTraversalFutureSchemaAndForeignDb()
    {
        SeedAllThreeDatabases();
        var svc = new OctelyoBackupService(paths, settingsStore);
        var created = svc.CreateBackup();
        Assert.True(created.Succeeded);

        // 1. Tampered file inside zip -> SHA-256 mismatch.
        var tampered = Path.Combine(tempDir, "tampered.zip");
        File.Copy(created.ArchivePath!, tampered);
        using (var z = ZipFile.Open(tampered, ZipArchiveMode.Update))
        {
            var e = z.GetEntry("settings.json")!;
            e.Delete();
            var replacement = z.CreateEntry("settings.json");
            using var sw = new StreamWriter(replacement.Open());
            sw.Write("{\"languageCode\":\"hacked\"}");
        }
        var tamperRes = OctelyoBackupService.ValidateArchive(tampered);
        Assert.False(tamperRes.IsValid);
        Assert.Contains("mismatch", tamperRes.Error ?? "", StringComparison.OrdinalIgnoreCase);

        // 2. Path traversal entry -> rejected!
        var traversal = Path.Combine(tempDir, "traversal.zip");
        using (var z = ZipFile.Open(traversal, ZipArchiveMode.Create))
        {
            var e = z.CreateEntry("../evil.txt");
            using var sw = new StreamWriter(e.Open());
            sw.Write("boom");
        }
        Assert.False(OctelyoBackupService.ValidateArchive(traversal).IsValid);

        // 3. Future incompatible format version -> rejected!
        var future = Path.Combine(tempDir, "future.zip");
        using (var z = ZipFile.Open(future, ZipArchiveMode.Create))
        {
            var e = z.CreateEntry(OctelyoBackupService.ManifestFileName);
            using var sw = new StreamWriter(e.Open());
            sw.Write(JsonSerializer.Serialize(new BackupManifest(99, "Octelyo", "9.9.9", DateTimeOffset.UtcNow, false, "n", [])));
        }
        Assert.False(OctelyoBackupService.ValidateArchive(future).IsValid);

        // 4. Foreign database masquerading as octelyo-budgets.db -> rejected!
        var foreignArchive = Path.Combine(tempDir, "foreign.zip");
        var foreignDb = Path.Combine(tempDir, "fake-budgets.db");
        using (var conn = new SqliteConnection($"Data Source={foreignDb};Pooling=false"))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "PRAGMA application_id = 12345; CREATE TABLE x(a INT);";
            cmd.ExecuteNonQuery();
        }
        var bytes = File.ReadAllBytes(foreignDb);
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)).ToLowerInvariant();
        using (var z = ZipFile.Open(foreignArchive, ZipArchiveMode.Create))
        {
            z.CreateEntryFromFile(foreignDb, OctelyoPlatformPaths.BudgetsDatabaseFileName);
            var m = z.CreateEntry(OctelyoBackupService.ManifestFileName);
            using var sw = new StreamWriter(m.Open());
            sw.Write(JsonSerializer.Serialize(new BackupManifest(
                1, "Octelyo", "0.6.0-alpha", DateTimeOffset.UtcNow, false, "n",
                [new(OctelyoPlatformPaths.BudgetsDatabaseFileName, bytes.Length, hash, 12345, 0)]),
                CamelJson));
        }
        var foreignRes = OctelyoBackupService.ValidateArchive(foreignArchive);
        Assert.False(foreignRes.IsValid);
        Assert.Contains("identity", foreignRes.Error ?? "", StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void AutomaticBackupRotationKeepsFiveAndNeverDeletesManualBackups()
    {
        var backupDir = Path.Combine(tempDir, "rot-backups");
        Directory.CreateDirectory(backupDir);
        SeedAllThreeDatabases();
        var svc = new OctelyoBackupService(paths, settingsStore);

        // Create 2 manual backups.
        var m1 = Path.Combine(backupDir, "octelyo-backup-manual-1.zip");
        var m2 = Path.Combine(backupDir, "octelyo-backup-manual-2.zip");
        Assert.True(svc.CreateBackup(m1, isAutomatic: false).Succeeded);
        Assert.True(svc.CreateBackup(m2, isAutomatic: false).Succeeded);

        // Create 7 real automatic backups with staggered timestamps (verified via manifest.json).
        for (var i = 0; i < 7; i++)
        {
            var f = Path.Combine(backupDir, $"octelyo-auto-backup-2026120{i + 1}-000000-000.zip");
            Assert.True(svc.CreateBackup(f, isAutomatic: true, nowUtc: new DateTimeOffset(2026, 12, i + 1, 0, 0, 0, TimeSpan.Zero)).Succeeded);
            File.SetLastWriteTimeUtc(f, DateTime.UtcNow.AddDays(-10 + i));
        }

        OctelyoBackupService.RotateAutomaticBackups(backupDir, maxKeep: 5);

        var remainingAutos = Directory.GetFiles(backupDir, "octelyo-auto-backup-*.zip");
        Assert.Equal(5, remainingAutos.Length);
        Assert.True(File.Exists(m1));
        Assert.True(File.Exists(m2));
    }

    [Fact]
    public void InterruptedRestoreJournalRecoveryRestoresSafetyBackup()
    {
        SeedAllThreeDatabases();
        var svc = new OctelyoBackupService(paths, settingsStore);
        var safety = svc.CreateBackup();
        Assert.True(safety.Succeeded);

        settingsStore.Update(s => s with { LanguageCode = "tr" });
        File.WriteAllText(paths.RestoreJournalPath, JsonSerializer.Serialize(new RestoreJournal(
            "in_progress",
            DateTimeOffset.UtcNow.ToString("O"),
            safety.ArchivePath,
            safety.ArchivePath,
            [OctelyoPlatformPaths.SettingsFileName],
            new Dictionary<string, bool> { [OctelyoPlatformPaths.SettingsFileName] = true }),
            CamelJson));

        Assert.True(svc.HasPendingInterruptedRestore());
        Assert.True(svc.RecoverInterruptedRestoreIfPresent());
        Assert.False(svc.HasPendingInterruptedRestore());
        Assert.Equal("fr-FR", settingsStore.Load().LanguageCode);
    }

    [Fact]
    public void DiagnosticsReportExcludesPersonalPathsUsernamesIpsAndTrafficHistory()
    {
        SeedAllThreeDatabases();
        var report = LocalDiagnosticsService.Build(paths, settingsStore.Load(), null, null, PlatformNotificationServiceFactory.Create());
        var json = LocalDiagnosticsService.ToJson(report);
        var preview = LocalDiagnosticsService.ToReadablePreview(report);

        // Must NOT leak personal temp folder path or username.
        Assert.DoesNotContain(tempDir, json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Environment.UserName, json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("192.168.", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Firefox", json, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("octelyo.db", preview, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void BudgetExportsProtectAgainstCsvFormulaInjection()
    {
        var now = DateTimeOffset.UtcNow;
        var entries = new BudgetHistoryEntry[]
        {
            new(1, "b1", "=CMD|' /C calc'!A0", "exceeded", now.AddDays(-1), now, 500, 400, 100, false, now)
        };
        var csv = TrafficExportService.ToBudgetsHistoryCsv(entries, now);
        Assert.Contains("\"'=CMD", csv, StringComparison.Ordinal);
    }
}
