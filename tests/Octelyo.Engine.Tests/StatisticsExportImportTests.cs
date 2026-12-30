using System.Globalization;
using System.Text;
using System.Text.Json;
using Octelyo.Abstractions;
using Octelyo.Engine;
using OctetLedger.Core;

namespace Octelyo.Engine.Tests;

public sealed class StatisticsExportImportTests : IDisposable
{
    private readonly string tempDir = Path.Combine(Path.GetTempPath(), $"octelyo-stats-{Guid.NewGuid():N}");

    public StatisticsExportImportTests()
    {
        Directory.CreateDirectory(tempDir);
    }

    [Fact]
    public void ComputesAll10PeriodsWithAdaptiveGranularityAndConsistentTotals()
    {
        var dbPath = Path.Combine(tempDir, "all-periods.db");
        var tz = TimeZoneInfo.Utc;
        var nowUtc = new DateTimeOffset(2026, 12, 24, 15, 30, 0, TimeSpan.Zero);

        using var store = new OctetLedgerTrafficHistoryStore(dbPath);
        // Baseline + traffic across yesterday and today
        store.CollectCurrent(() => [Wifi("wifi", 0, 0, new DateTimeOffset(2026, 12, 23, 10, 0, 0, TimeSpan.Zero))]);
        store.CollectCurrent(() => [Wifi("wifi", 10_000, 2_000, new DateTimeOffset(2026, 12, 23, 10, 1, 0, TimeSpan.Zero))]);
        store.CollectCurrent(() => [Wifi("wifi", 35_000, 7_000, new DateTimeOffset(2026, 12, 24, 14, 0, 0, TimeSpan.Zero))]);
        store.CollectCurrent(() => [Wifi("wifi", 55_000, 12_000, new DateTimeOffset(2026, 12, 24, 15, 0, 0, TimeSpan.Zero))]);

        foreach (var period in Enum.GetValues<StatsPeriod>())
        {
            var req = new StatsQueryRequest(
                period,
                nowUtc,
                CustomStartLocal: new DateTimeOffset(2026, 12, 23, 0, 0, 0, TimeSpan.Zero),
                CustomEndLocal: new DateTimeOffset(2026, 12, 24, 0, 0, 0, TimeSpan.Zero));
            var res = TrafficStatisticsService.Compute(store, req, tz, CultureInfo.InvariantCulture);

            // Chart points and table buckets come from the exact same source.
            Assert.Equal(res.Buckets.Count, res.ChartPoints.Count);
            Assert.Equal(res.TotalDownloadBytes, res.Buckets.Where(b => !b.IsGap).Sum(b => b.BytesReceived));
            Assert.Equal(res.TotalUploadBytes, res.Buckets.Where(b => !b.IsGap).Sum(b => b.BytesSent));
        }

        var today = TrafficStatisticsService.Compute(store, new StatsQueryRequest(StatsPeriod.Today, nowUtc), tz, CultureInfo.InvariantCulture);
        Assert.Equal(StatsGranularity.Hour, today.Granularity);
        Assert.Equal(45_000, today.TotalDownloadBytes);
        Assert.Equal(10_000, today.TotalUploadBytes);
        Assert.NotNull(today.Comparison);
        Assert.Equal(12_000, today.Comparison.PreviousTotalBytes);

        var year = TrafficStatisticsService.Compute(store, new StatsQueryRequest(StatsPeriod.CurrentYear, nowUtc), tz, CultureInfo.InvariantCulture);
        Assert.Equal(StatsGranularity.Month, year.Granularity);
        Assert.Equal(55_000, year.TotalDownloadBytes);
        Assert.Equal(12_000, year.TotalUploadBytes);
    }

    [Fact]
    public void HandlesLeapYearAndYearBoundariesAndRetentionPreservesTotals()
    {
        var dbPath = Path.Combine(tempDir, "leap-retention.db");
        var tz = TimeZoneInfo.Utc;

        using var store = new OctetLedgerTrafficHistoryStore(dbPath);
        // Leap day 2024-02-29 and rollover to 2024-03-01 and 2025-01-01
        store.CollectCurrent(() => [Wifi("wifi", 0, 0, new DateTimeOffset(2024, 2, 28, 23, 59, 0, TimeSpan.Zero))]);
        store.CollectCurrent(() => [Wifi("wifi", 10_000, 1_000, new DateTimeOffset(2024, 2, 29, 0, 1, 0, TimeSpan.Zero))]);
        store.CollectCurrent(() => [Wifi("wifi", 25_000, 3_000, new DateTimeOffset(2024, 3, 1, 0, 1, 0, TimeSpan.Zero))]);
        store.CollectCurrent(() => [Wifi("wifi", 45_000, 8_000, new DateTimeOffset(2025, 1, 1, 0, 1, 0, TimeSpan.Zero))]);

        var before = TrafficStatisticsService.Compute(
            store,
            new StatsQueryRequest(StatsPeriod.AllHistory, new DateTimeOffset(2026, 12, 24, 12, 0, 0, TimeSpan.Zero)),
            tz,
            CultureInfo.InvariantCulture);

        // Archive minutes older than 90 days into daily aggregates.
        var retention = store.ApplyRetention(90, new DateTimeOffset(2026, 12, 24, 12, 0, 0, TimeSpan.Zero));
        Assert.True(retention.RawMinutesArchived > 0);
        Assert.True(retention.DailyRowsWritten > 0);

        var after = TrafficStatisticsService.Compute(
            store,
            new StatsQueryRequest(StatsPeriod.AllHistory, new DateTimeOffset(2026, 12, 24, 12, 0, 0, TimeSpan.Zero)),
            tz,
            CultureInfo.InvariantCulture);

        // Totals MUST remain strictly identical after archiving!
        Assert.Equal(before.TotalDownloadBytes, after.TotalDownloadBytes);
        Assert.Equal(before.TotalUploadBytes, after.TotalUploadBytes);
        Assert.True(store.CheckIntegrity().IsHealthy);
    }

    [Fact]
    public void ExportsCsvAndJsonSafelyNeutralizesFormulasAndBlocksDemoData()
    {
        var dbPath = Path.Combine(tempDir, "export.db");
        var nowUtc = new DateTimeOffset(2026, 12, 24, 16, 0, 0, TimeSpan.Zero);

        using var store = new OctetLedgerTrafficHistoryStore(dbPath);
        store.CollectCurrent(() => [new("evil", "=CMD|' /C calc'!A0", "Intel Wi-Fi", "Wireless80211", "Up", 866_000_000, 0, 0, nowUtc.AddMinutes(-2), true, InterfaceClassification.Physical)]);
        store.CollectCurrent(() => [new("evil", "=CMD|' /C calc'!A0", "Intel Wi-Fi", "Wireless80211", "Up", 866_000_000, 42_000, 8_000, nowUtc.AddMinutes(-1), true, InterfaceClassification.Physical)]);

        var stats = TrafficStatisticsService.Compute(
            store,
            new StatsQueryRequest(StatsPeriod.Today, nowUtc, SpecificInterfaceId: "evil"),
            TimeZoneInfo.Utc,
            CultureInfo.InvariantCulture);

        var csvPath = Path.Combine(tempDir, "stats.csv");
        var jsonPath = Path.Combine(tempDir, "stats.json");

        TrafficExportService.WriteCsvFile(csvPath, stats, allowOverwrite: false, nowUtc);
        TrafficExportService.WriteJsonFile(jsonPath, stats, allowOverwrite: false, nowUtc);

        // Overwrite protection rejects when allowOverwrite = false
        Assert.Throws<IOException>(() => TrafficExportService.WriteCsvFile(csvPath, stats, allowOverwrite: false, nowUtc));

        // CSV starts with UTF-8 BOM and neutralizes spreadsheet formulas
        var rawBytes = File.ReadAllBytes(csvPath);
        Assert.True(rawBytes.Length > 3 && rawBytes[0] == 0xEF && rawBytes[1] == 0xBB && rawBytes[2] == 0xBF);
        var csv = File.ReadAllText(csvPath, Encoding.UTF8);
        Assert.Contains("'=CMD|", csv, StringComparison.Ordinal);
        Assert.Contains("42000", csv, StringComparison.Ordinal);

        // JSON parses cleanly with metadata & summary
        using var doc = JsonDocument.Parse(File.ReadAllText(jsonPath, Encoding.UTF8));
        Assert.Equal(TrafficExportService.FormatVersion, doc.RootElement.GetProperty("formatVersion").GetInt32());
        Assert.Equal("bytes", doc.RootElement.GetProperty("unit").GetString());
        Assert.False(doc.RootElement.GetProperty("isSyntheticDemo").GetBoolean());
        Assert.Equal(50_000, doc.RootElement.GetProperty("summary").GetProperty("totalBytes").GetInt64());

        // Refuses to export synthetic demo data as real statistics.
        var demoStats = stats with { IsSyntheticDemo = true };
        Assert.Throws<InvalidOperationException>(() => TrafficExportService.ToCsv(demoStats));
        Assert.Throws<InvalidOperationException>(() => TrafficExportService.ToJson(demoStats));
    }

    [Fact]
    public void OctetLedgerImporterPreviewsDetectsDuplicatesAndAmbiguityAndImportsAtomically()
    {
        var sourceFixture = Path.Combine(tempDir, "octetledger-fixture.db");
        var targetDb = Path.Combine(tempDir, "octelyo.db");

        var t0 = new DateTimeOffset(2026, 12, 20, 10, 0, 0, TimeSpan.Zero);
        var t1 = t0.AddMinutes(1);
        var t2 = t0.AddMinutes(2);
        var t3 = t0.AddMinutes(3);

        // Create isolated OctetLedger fixture database (NEVER touches owner's real DB!)
        using (var src = new TrafficStore(sourceFixture))
        {
            src.CollectCurrent(() => [new("wifi-a", "Wi-Fi", "Intel Wi-Fi", "Wireless80211", "Up", 866_000_000, 0, 0, t0)]);
            src.CollectCurrent(() => [new("wifi-a", "Wi-Fi", "Intel Wi-Fi", "Wireless80211", "Up", 866_000_000, 10_000, 1_000, t1)]); // exact dup
            src.CollectCurrent(() => [new("wifi-a", "Wi-Fi", "Intel Wi-Fi", "Wireless80211", "Up", 866_000_000, 30_000, 3_000, t2)]); // ambiguous ts
            src.CollectCurrent(() => [new("wifi-a", "Wi-Fi", "Intel Wi-Fi", "Wireless80211", "Up", 866_000_000, 60_000, 6_000, t3)]); // unique new row
        }
        var sourceHashBefore = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(sourceFixture)));

        // Target DB already has t1 for wifi-a (exact duplicate) and t2 for wifi-b (ambiguous overlap!)
        using (var dst = new OctetLedgerTrafficHistoryStore(targetDb))
        {
            dst.CollectCurrent(() => [Wifi("wifi-a", 0, 0, t0)]);
            dst.CollectCurrent(() => [Wifi("wifi-a", 10_000, 1_000, t1)]);
            dst.CollectCurrent(() => [Wifi("wifi-b", 0, 0, t1)]);
            dst.CollectCurrent(() => [Wifi("wifi-b", 5_000, 500, t2)]);
        }

        var preview = OctetLedgerHistoryImporter.Preview(sourceFixture, targetDb);
        Assert.True(preview.IsValid);
        Assert.Equal(1, preview.ExactDuplicateMinutes);
        Assert.Equal(1, preview.AmbiguousOverlappingMinutes);
        Assert.Equal(1, preview.NewMinuteRowsToImport);

        var result = OctetLedgerHistoryImporter.Import(sourceFixture, targetDb, tempDir);
        Assert.True(result.Succeeded, result.Error);
        Assert.NotNull(result.BackupPath);
        Assert.True(File.Exists(result.BackupPath));
        Assert.Equal(1, result.ImportedMinutes);
        Assert.Equal(1, result.SkippedDuplicates);
        Assert.Equal(1, result.SkippedAmbiguous);

        // Source fixture MUST remain byte-for-byte untouched (read-only guarantee).
        var sourceHashAfter = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(sourceFixture)));
        Assert.Equal(sourceHashBefore, sourceHashAfter);

        // Target DB must pass integrity check.
        Assert.True(TrafficStore.CheckIntegrity(targetDb).IsHealthy);

        // Corrupted/foreign source is rejected safely.
        var badFile = Path.Combine(tempDir, "bad.db");
        File.WriteAllText(badFile, "not a sqlite db");
        var badPreview = OctetLedgerHistoryImporter.Preview(badFile, targetDb);
        Assert.False(badPreview.IsValid);
    }

    [Fact]
    public void ImporterPreventsMinuteDayOverlapCrossInterfaceDayOverlapAndReimportAfterArchive()
    {
        var sourceDb = Path.Combine(tempDir, "src-overlap.db");
        var targetDb = Path.Combine(tempDir, "dst-overlap.db");
        var localTz = TimeZoneInfo.Local;
        var tz = localTz;

        var day1Local = new DateTime(2026, 12, 10, 0, 0, 0, DateTimeKind.Unspecified);
        var day2Local = new DateTime(2026, 12, 11, 0, 0, 0, DateTimeKind.Unspecified);
        var day3Local = new DateTime(2026, 12, 12, 0, 0, 0, DateTimeKind.Unspecified);
        var day1 = new DateTimeOffset(day1Local, localTz.GetUtcOffset(day1Local)).ToUniversalTime();
        var day2 = new DateTimeOffset(day2Local, localTz.GetUtcOffset(day2Local)).ToUniversalTime();

        using (var src = new TrafficStore(sourceDb))
        {
            src.CollectCurrent(() => [new("wifi-src", "Wi-Fi", "Intel", "Wireless80211", "Up", 1_000_000_000, 0, 0, day1.AddHours(10))]);
            src.CollectCurrent(() => [new("wifi-src", "Wi-Fi", "Intel", "Wireless80211", "Up", 1_000_000_000, 20_000, 5_000, day1.AddHours(10).AddMinutes(1))]);
            src.CollectCurrent(() => [new("wifi-src", "Wi-Fi", "Intel", "Wireless80211", "Up", 1_000_000_000, 50_000, 12_000, day2.AddHours(8).AddMinutes(1))]);
        }

        // First import into empty target DB.
        var preview1 = OctetLedgerHistoryImporter.Preview(sourceDb, targetDb, tz);
        Assert.True(preview1.IsValid);
        Assert.Equal(2, preview1.NewMinuteRowsToImport);
        var res1 = OctetLedgerHistoryImporter.Import(sourceDb, targetDb, tempDir, preview1.SourceFingerprint, tz);
        Assert.True(res1.Succeeded, res1.Error);
        Assert.Equal(2, res1.ImportedMinutes);

        // Archive target minutes into daily archive rows (simulating retention).
        using (var dst = new OctetLedgerTrafficHistoryStore(targetDb))
        {
            var archived = dst.ApplyRetention(1, day2.AddDays(5));
            Assert.True(archived.RawMinutesArchived >= 2);
        }

        // Re-importing the exact same source after archiving MUST NOT double count!
        var preview2 = OctetLedgerHistoryImporter.Preview(sourceDb, targetDb, tz);
        Assert.True(preview2.IsValid);
        Assert.Equal(0, preview2.NewMinuteRowsToImport);
        Assert.Equal(2, preview2.AmbiguousOverlappingMinutes);
        var res2 = OctetLedgerHistoryImporter.Import(sourceDb, targetDb, tempDir, preview2.SourceFingerprint, tz);
        Assert.True(res2.Succeeded, res2.Error);
        Assert.Equal(0, res2.ImportedMinutes);
        Assert.Equal(2, res2.SkippedAmbiguous);

        // Cross-interface daily archive overlap MUST also be detected and skipped.
        var srcDaysDb = Path.Combine(tempDir, "src-days.db");
        using (var srcDays = new TrafficStore(srcDaysDb))
        {
            srcDays.CollectCurrent(() => [new("eth-other", "Ethernet", "Realtek", "Ethernet", "Up", 1_000_000_000, 0, 0, day1.AddHours(2))]);
            srcDays.CollectCurrent(() => [new("eth-other", "Ethernet", "Realtek", "Ethernet", "Up", 1_000_000_000, 99_000, 11_000, day1.AddHours(2).AddMinutes(1))]);
            srcDays.ApplyRetention(1, day2.AddDays(5));
        }

        var preview3 = OctetLedgerHistoryImporter.Preview(srcDaysDb, targetDb, tz);
        Assert.True(preview3.IsValid);
        Assert.Equal(0, preview3.NewDailyRowsToImport);
        Assert.Equal(1, preview3.AmbiguousOverlappingDays);

        // Reverse: target has minute row on day3, source has daily archive on day3 -> skipped as ambiguous.
        var day3 = new DateTimeOffset(day3Local, localTz.GetUtcOffset(day3Local)).ToUniversalTime();
        using (var dst = new OctetLedgerTrafficHistoryStore(targetDb))
        {
            dst.CollectCurrent(() => [Wifi("wifi-src", 100_000, 20_000, day3.AddHours(5))]);
            dst.CollectCurrent(() => [Wifi("wifi-src", 110_000, 22_000, day3.AddHours(5).AddMinutes(1))]);
        }
        var srcDay3Db = Path.Combine(tempDir, "src-day3.db");
        using (var s3 = new TrafficStore(srcDay3Db))
        {
            s3.CollectCurrent(() => [new("wifi-src", "Wi-Fi", "Intel", "Wireless80211", "Up", 1_000_000_000, 0, 0, day3.AddHours(1))]);
            s3.CollectCurrent(() => [new("wifi-src", "Wi-Fi", "Intel", "Wireless80211", "Up", 1_000_000_000, 77_000, 7_000, day3.AddHours(1).AddMinutes(1))]);
            s3.ApplyRetention(1, day3.AddDays(5));
        }
        var preview4 = OctetLedgerHistoryImporter.Preview(srcDay3Db, targetDb, tz);
        Assert.True(preview4.IsValid);
        Assert.Equal(0, preview4.NewDailyRowsToImport);
        Assert.Equal(1, preview4.AmbiguousOverlappingDays);
    }

    [Fact]
    public void ImporterDistinguishesConflictsDetectsSourceMutationProtectsBaselinesAndAvoidsBackupCollisions()
    {
        var sourceDb = Path.Combine(tempDir, "src-conflict.db");
        var targetDb = Path.Combine(tempDir, "dst-conflict.db");
        var backupDir = Path.Combine(tempDir, "backups");
        var tz = TimeZoneInfo.Utc;
        var t0 = new DateTimeOffset(2026, 12, 15, 9, 0, 0, TimeSpan.Zero);

        using (var src = new TrafficStore(sourceDb))
        {
            src.CollectCurrent(() => [new("wifi-a", "Wi-Fi", "Intel", "Wireless80211", "Up", 1_000_000_000, 0, 0, t0)]);
            src.CollectCurrent(() => [new("wifi-a", "Wi-Fi", "Intel", "Wireless80211", "Up", 1_000_000_000, 10_000, 1_000, t0.AddMinutes(1))]);
            src.CollectCurrent(() => [new("wifi-a", "Wi-Fi", "Intel", "Wireless80211", "Up", 1_000_000_000, 25_000, 2_500, t0.AddMinutes(2))]);
        }

        // Target has SAME key (wifi-a, t0+1m) with DIFFERENT volume (conflict!) AND active collector baseline (500_000).
        using (var dst = new OctetLedgerTrafficHistoryStore(targetDb))
        {
            dst.CollectCurrent(() => [Wifi("wifi-a", 495_000, 4_000, t0)]);
            dst.CollectCurrent(() => [Wifi("wifi-a", 500_000, 4_999, t0.AddMinutes(1))]); // 5000/999 != 10000/1000
        }

        var preview = OctetLedgerHistoryImporter.Preview(sourceDb, targetDb, tz);
        Assert.True(preview.IsValid);
        Assert.Equal(1, preview.ConflictingMinutes);
        Assert.Equal(0, preview.ExactDuplicateMinutes);
        Assert.Equal(1, preview.NewMinuteRowsToImport);

        // Two rapid back-to-back imports must produce DISTINCT backup files.
        var r1 = OctetLedgerHistoryImporter.Import(sourceDb, targetDb, backupDir, preview.SourceFingerprint, tz);
        var r2 = OctetLedgerHistoryImporter.Import(sourceDb, targetDb, backupDir, preview.SourceFingerprint, tz);
        Assert.True(r1.Succeeded, r1.Error);
        Assert.True(r2.Succeeded, r2.Error);
        Assert.NotEqual(r1.BackupPath, r2.BackupPath);
        Assert.True(File.Exists(r1.BackupPath));
        Assert.True(File.Exists(r2.BackupPath));
        Assert.Equal(1, r1.ImportedMinutes);
        Assert.Equal(1, r1.SkippedConflicts);

        // Existing target baseline MUST be preserved (500_000, NOT overwritten with 25_000).
        using (var conn = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={targetDb};Mode=ReadOnly;Pooling=False"))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT last_received, last_sent, last_observed_active FROM adapter_state WHERE interface_id = 'wifi-a';";
            using var reader = cmd.ExecuteReader();
            Assert.True(reader.Read());
            Assert.Equal(500_000L, reader.GetInt64(0));
            Assert.Equal(4_999L, reader.GetInt64(1));
            Assert.Equal(1L, reader.GetInt64(2));
        }

        // Source mutation between preview and import MUST be rejected!
        var staleFingerprint = preview.SourceFingerprint;
        using (var src = new TrafficStore(sourceDb))
        {
            src.CollectCurrent(() => [new("wifi-a", "Wi-Fi", "Intel", "Wireless80211", "Up", 1_000_000_000, 40_000, 4_000, t0.AddMinutes(3))]);
        }
        var mutatedRes = OctetLedgerHistoryImporter.Import(sourceDb, targetDb, backupDir, staleFingerprint, tz);
        Assert.False(mutatedRes.Succeeded);
        Assert.Contains("changed since preview", mutatedRes.Error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ImporterSupportsLegacyV4SchemaAndRejectsNegativeValuesAndReadsWalUntouched()
    {
        var legacyDb = Path.Combine(tempDir, "legacy-v4.db");
        var targetDb = Path.Combine(tempDir, "dst-legacy.db");
        var tz = TimeZoneInfo.Utc;

        // Build a minimal legacy v4-style OctetLedger schema (no stats columns, no traffic_archive_day, no collection_*).
        using (var conn = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={legacyDb};Pooling=False"))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE adapter_state (
                    interface_id TEXT PRIMARY KEY,
                    name TEXT NOT NULL,
                    description TEXT NOT NULL,
                    type TEXT NOT NULL,
                    last_received INTEGER NOT NULL,
                    last_sent INTEGER NOT NULL,
                    last_seen_utc TEXT NOT NULL
                );
                CREATE TABLE traffic_minute (
                    interface_id TEXT NOT NULL,
                    minute_utc TEXT NOT NULL,
                    bytes_received INTEGER NOT NULL,
                    bytes_sent INTEGER NOT NULL,
                    PRIMARY KEY (interface_id, minute_utc)
                );
                INSERT INTO adapter_state VALUES ('legacy-eth', 'Ethernet', 'Old NIC', 'Ethernet', 1000, 500, '2025-06-01T10:00:00+00:00');
                INSERT INTO traffic_minute VALUES ('legacy-eth', '2025-06-01T10:00:00Z', 12000, 3000);
                INSERT INTO traffic_minute VALUES ('legacy-eth', '2025-06-01T10:01:00Z', -50, 3000);
                INSERT INTO traffic_minute VALUES ('orphan-id', '2025-06-01T10:02:00Z', 1000, 1000);
                PRAGMA application_id = 1330398279;
                PRAGMA user_version = 4;
                """;
            cmd.ExecuteNonQuery();
        }

        // Remove orphan before CheckIntegrity check passes (or test legacy valid + negative rejection separately).
        using (var conn = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={legacyDb};Pooling=False"))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM traffic_minute WHERE interface_id = 'orphan-id';";
            cmd.ExecuteNonQuery();
        }

        var preview = OctetLedgerHistoryImporter.Preview(legacyDb, targetDb, tz);
        Assert.True(preview.IsValid, preview.Error);
        Assert.Equal(4, preview.SourceSchemaVersion);
        Assert.Equal(1, preview.InvalidOrOrphanRows); // negative bytes_received rejected
        Assert.Equal(1, preview.NewMinuteRowsToImport);

        var res = OctetLedgerHistoryImporter.Import(legacyDb, targetDb, tempDir, preview.SourceFingerprint, tz);
        Assert.True(res.Succeeded, res.Error);
        Assert.Equal(1, res.ImportedMinutes);
        Assert.Equal(1, res.SkippedInvalid);

        // Verify WAL-mode source DB is read cleanly without altering main or -wal contents.
        var walSource = Path.Combine(tempDir, "wal-source.db");
        using (var setup = new TrafficStore(walSource))
        {
            setup.CollectCurrent(() => [new("wal-nic", "Wi-Fi", "Intel", "Wireless80211", "Up", 1_000_000_000, 0, 0, new DateTimeOffset(2026, 12, 18, 12, 0, 0, TimeSpan.Zero))]);
        }
        using var walWriter = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={walSource};Pooling=False");
        walWriter.Open();
        using (var walCmd = walWriter.CreateCommand())
        {
            walCmd.CommandText = """
                PRAGMA journal_mode = WAL;
                INSERT INTO traffic_minute(adapter_key, minute_epoch, bytes_received, bytes_sent, interval_seconds, peak_bytes_per_second, longest_interval_seconds)
                VALUES ((SELECT adapter_key FROM adapter_state WHERE interface_id = 'wal-nic'), 1797595260, 4096, 1024, 60, 85.33, 60);
                """;
            walCmd.ExecuteNonQuery();
        }

        var walPath = walSource + "-wal";
        Assert.True(File.Exists(walPath));
        var mainHashBefore = ComputeSharedSha256(walSource);
        var walHashBefore = ComputeSharedSha256(walPath);

        var walTarget = Path.Combine(tempDir, "dst-wal.db");
        var walPreview = OctetLedgerHistoryImporter.Preview(walSource, walTarget, tz);
        Assert.True(walPreview.IsValid, walPreview.Error);
        Assert.True(walPreview.SourceHasWal);
        Assert.Equal(1, walPreview.NewMinuteRowsToImport);

        var walRes = OctetLedgerHistoryImporter.Import(walSource, walTarget, tempDir, walPreview.SourceFingerprint, tz);
        Assert.True(walRes.Succeeded, walRes.Error);
        Assert.Equal(1, walRes.ImportedMinutes);

        Assert.Equal(mainHashBefore, ComputeSharedSha256(walSource));
        Assert.Equal(walHashBefore, ComputeSharedSha256(walPath));
    }

    private static string ComputeSharedSha256(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(fs));
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
        catch (IOException) { }
    }

    private static NetworkInterfaceInfo Wifi(string id, long rx, long tx, DateTimeOffset at) =>
        new(id, "Wi-Fi", "Intel(R) Wi-Fi 6", "Wireless80211", "Up", 866_000_000, rx, tx, at, true, InterfaceClassification.Physical);
}
