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
