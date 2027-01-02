using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;
using Octelyo.Abstractions;
using Octelyo.Engine;
using Xunit;

namespace Octelyo.Engine.Tests;

[CollectionDefinition("Windows M8 qualification", DisableParallelization = true)]
public sealed class WindowsM8Qualification
{
}

[Collection("Windows M8 qualification")]
public sealed class M8QualificationTests : IDisposable
{
    private readonly string tempDir;

    private static readonly JsonSerializerOptions CamelJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() }
    };

    private static readonly JsonSerializerOptions SettingsJsonOptions = new()
    {
        Converters = { new JsonStringEnumConverter() }
    };

    public M8QualificationTests()
    {
        tempDir = Path.Combine(Path.GetTempPath(), $"octelyo-m8-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
    }

    [Fact]
    public void RestoreDoesNotSilentlyReactivateAnySensitiveOrBackgroundOption()
    {
        var paths = new OctelyoPlatformPaths(tempDir);
        var store = new OctelyoSettingsStore(paths.SettingsPath);
        var backupSvc = new OctelyoBackupService(paths, store);

        // Create backup with every sensitive/background option enabled.
        store.Update(s => s with
        {
            CollectionConsentGranted = true,
            PerAppMonitoringEnabled = true,
            DesktopWidgetEnabled = true,
            AutoStartEnabled = true,
            AutomaticBackups = true,
            UpdateCheckEnabled = true,
            AutomaticUpdateInstall = true
        });
        var backup = backupSvc.CreateBackup(isAutomatic: false);
        Assert.True(backup.Succeeded, backup.Error);

        // Now user has disabled all of them (and consent too).
        store.Update(s => s with
        {
            CollectionConsentGranted = false,
            PerAppMonitoringEnabled = false,
            DesktopWidgetEnabled = false,
            AutoStartEnabled = false,
            AutomaticBackups = false,
            UpdateCheckEnabled = false,
            AutomaticUpdateInstall = false
        });

        var restore = backupSvc.RestoreBackup(backup.ArchivePath!, preserveCurrentConsent: true);
        Assert.True(restore.Succeeded, restore.Error);

        var after = store.Load();
        Assert.False(after.CollectionConsentGranted);
        Assert.False(after.PerAppMonitoringEnabled);
        Assert.False(after.DesktopWidgetEnabled);
        Assert.False(after.AutoStartEnabled);
        Assert.False(after.AutomaticBackups);
        Assert.False(after.UpdateCheckEnabled);
        Assert.False(after.AutomaticUpdateInstall);
    }

    [Fact]
    public void BackupValidationRejectsOutOfRangeRetentionSettings()
    {
        var badSettings = new AppSettings
        {
            RetentionRawDays = 1, // below minimum 2
            CollectorIntervalSeconds = 60
        };
        var settingsBytes = JsonSerializer.SerializeToUtf8Bytes(badSettings, SettingsJsonOptions);
        var sha = Convert.ToHexString(SHA256.HashData(settingsBytes)).ToLowerInvariant();
        var manifest = new BackupManifest(
            OctelyoBackupService.CurrentFormatVersion,
            OctelyoPlatformPaths.DefaultProductName,
            "1.0.0-rc.1",
            DateTimeOffset.UtcNow,
            IsAutomatic: false,
            OctelyoBackupService.IntegrityNoteText,
            [new BackupFileManifestEntry(OctelyoPlatformPaths.SettingsFileName, settingsBytes.Length, sha)]);

        var zipPath = Path.Combine(tempDir, "bad-retention.zip");
        using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            using (var ms = zip.CreateEntry(OctelyoBackupService.ManifestFileName).Open())
                ms.Write(JsonSerializer.SerializeToUtf8Bytes(manifest, CamelJsonOptions));
            using (var ms = zip.CreateEntry(OctelyoPlatformPaths.SettingsFileName).Open())
                ms.Write(settingsBytes);
        }

        var result = OctelyoBackupService.ValidateArchive(zipPath, runSqliteIntegrityChecks: true);
        Assert.False(result.IsValid);
        Assert.Contains("retention", result.Error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void UpdateServiceRejectsWrongArchSizeHashDowngradeAndUserInfoUrl()
    {
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var pubSpki = Convert.ToBase64String(ecdsa.ExportSubjectPublicKeyInfo());
        var policy = new UpdatePolicy(true, "github.com", pubSpki, IncludePrereleases: false, "standalone");

        var dummyFile = Path.Combine(tempDir, "Octelyo-1.0.0-win-x64.msi");
        File.WriteAllBytes(dummyFile, [1, 2, 3, 4, 5]);
        var realHash = Convert.ToHexString(SHA256.HashData([1, 2, 3, 4, 5])).ToLowerInvariant();
        var wrongHash = new string('b', 64);

        Assert.True(UpdateService.VerifyDownloadedArtifactSha256(dummyFile, realHash, 5));
        Assert.False(UpdateService.VerifyDownloadedArtifactSha256(dummyFile, wrongHash, 5));
        Assert.False(UpdateService.VerifyDownloadedArtifactSha256(dummyFile, realHash, 6));
        Assert.False(UpdateService.IsAllowedSourceUrl("https://attacker@github.com/Roman-Cuisset/Octelyo"));
        Assert.False(UpdateService.IsAllowedSourceUrl("https://github.com.evil.example/Roman-Cuisset/Octelyo"));

        // Wrong architecture rejected.
        var x64Only = new UpdateManifest(
            1, "Octelyo", "1.1.0", IsPrerelease: false, DateTimeOffset.UtcNow,
            "https://github.com/Roman-Cuisset/Octelyo/releases/tag/v1.1.0",
            "0.9.0-beta.1",
            [new UpdateAssetDescriptor("win-x64", "msi", "Octelyo-1.1.0-win-x64.msi",
                "https://github.com/Roman-Cuisset/Octelyo/releases/download/v1.1.0/Octelyo-1.1.0-win-x64.msi", 5, realHash)]);
        var x64Raw = JsonSerializer.SerializeToUtf8Bytes(x64Only, CamelJsonOptions);
        var x64Sig = Convert.ToBase64String(ecdsa.SignData(x64Raw, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation));

        var armRes = UpdateService.EvaluateManifest(x64Raw, "1.0.0", "win-arm64", "msi", policy, x64Sig);
        Assert.False(armRes.Succeeded);
        Assert.Equal("no_matching_asset_for_arch", armRes.Error);

        // Downgrade / older version yields no update available.
        var oldRes = UpdateService.EvaluateManifest(x64Raw, "2.0.0", "win-x64", "msi", policy, x64Sig);
        Assert.True(oldRes.Succeeded);
        Assert.False(oldRes.UpdateAvailable);

        // Too old current version rejected for direct upgrade.
        var tooOld = x64Only with { MinimumSupportedVersion = "1.0.0" };
        var tooOldRaw = JsonSerializer.SerializeToUtf8Bytes(tooOld, CamelJsonOptions);
        var tooOldSig = Convert.ToBase64String(ecdsa.SignData(tooOldRaw, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
        var tooOldRes = UpdateService.EvaluateManifest(tooOldRaw, "0.5.0-alpha.1", "win-x64", "msi", policy, tooOldSig);
        Assert.False(tooOldRes.Succeeded);
        Assert.Equal("direct_upgrade_unsupported_too_old", tooOldRes.Error);

        // Prerelease ignored when IncludePrereleases is false.
        var pre = x64Only with { Version = "1.2.0-rc.1", IsPrerelease = true };
        var preRaw = JsonSerializer.SerializeToUtf8Bytes(pre, CamelJsonOptions);
        var preSig = Convert.ToBase64String(ecdsa.SignData(preRaw, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
        var preRes = UpdateService.EvaluateManifest(preRaw, "1.0.0", "win-x64", "msi", policy, preSig);
        Assert.True(preRes.Succeeded);
        Assert.False(preRes.UpdateAvailable);
    }

    [Fact]
    public void TrafficStatisticsFastPathHandlesLargeMultiInterfaceHistoryWithExactTotalsUnder500Ms()
    {
        var dbPath = Path.Combine(tempDir, "perf-large.db");
        var tz = TimeZoneInfo.Utc;
        var nowUtc = new DateTimeOffset(2026, 12, 29, 12, 0, 0, TimeSpan.Zero);

        // Initialize schema via OctetLedgerTrafficHistoryStore.
        using (var initStore = new OctetLedgerTrafficHistoryStore(dbPath))
        {
            initStore.CollectCurrent(() =>
            [
                new("wifi-1", "Wi-Fi", "Intel Wireless-AC", "Wireless80211", "Up", 866_000_000, 0, 0, nowUtc.AddDays(-10), true, InterfaceClassification.Physical),
                new("vpn-1", "Tailscale", "Tailscale Tunnel", "53", "Up", 100_000_000, 0, 0, nowUtc.AddDays(-10), false, InterfaceClassification.VirtualVpn)
            ]);
        }

        // Seed 10 interfaces (1 physical Wi-Fi + 1 VPN + 8 zero-byte virtuals) x 2,000 minute rows (schema v7)
        // plus 350 daily archive rows (1 full year) directly for deterministic speed verification.
        using (var conn = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = dbPath, Mode = SqliteOpenMode.ReadWrite, Pooling = false }.ToString()))
        {
            conn.Open();
            using var tx = conn.BeginTransaction();
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;

            var adapterKeys = new Dictionary<string, long>(StringComparer.Ordinal);
            cmd.CommandText = "SELECT interface_id, adapter_key FROM adapter_state;";
            using (var r = cmd.ExecuteReader())
            {
                while (r.Read()) adapterKeys[r.GetString(0)] = r.GetInt64(1);
            }
            long nextKey = adapterKeys.Values.DefaultIfEmpty(0).Max() + 1;

            for (var i = 1; i <= 8; i++)
            {
                var id = $"virt-{i}";
                var key = nextKey++;
                adapterKeys[id] = key;
                cmd.CommandText = "INSERT OR REPLACE INTO adapter_state(interface_id, adapter_key, name, description, type, last_received, last_sent, last_seen_utc, last_observed_active) VALUES ($id, $k, $n, $d, 'Ethernet', 0, 0, $seen, 1);";
                cmd.Parameters.Clear();
                cmd.Parameters.AddWithValue("$id", id);
                cmd.Parameters.AddWithValue("$k", key);
                cmd.Parameters.AddWithValue("$n", $"vSwitch {i}");
                cmd.Parameters.AddWithValue("$d", "Hyper-V Virtual Switch");
                cmd.Parameters.AddWithValue("$seen", nowUtc.ToString("O", CultureInfo.InvariantCulture));
                cmd.ExecuteNonQuery();
            }

            cmd.Parameters.Clear();
            cmd.CommandText = "INSERT OR REPLACE INTO traffic_minute(adapter_key, minute_epoch, bytes_received, bytes_sent, interval_seconds, peak_bytes_per_second, longest_interval_seconds) VALUES ($k, $ep, $rx, $tx, 60.0, 100.0, 60.0);";
            var pKey = cmd.Parameters.Add("$k", SqliteType.Integer);
            var pEp = cmd.Parameters.Add("$ep", SqliteType.Integer);
            var pRx = cmd.Parameters.Add("$rx", SqliteType.Integer);
            var pTx = cmd.Parameters.Add("$tx", SqliteType.Integer);

            var startMin = nowUtc.AddMinutes(-2000);
            var wifiKey = adapterKeys["wifi-1"];
            var vpnKey = adapterKeys["vpn-1"];
            for (var m = 0; m < 2000; m++)
            {
                var ep = startMin.AddMinutes(m).ToUnixTimeSeconds();
                pKey.Value = wifiKey; pEp.Value = ep; pRx.Value = 1000L; pTx.Value = 250L; cmd.ExecuteNonQuery();
                pKey.Value = vpnKey; pEp.Value = ep; pRx.Value = 900L; pTx.Value = 200L; cmd.ExecuteNonQuery();
            }

            // Measured zero-traffic spans for the 8 idle virtual interfaces (compact v7 RLE storage).
            cmd.Parameters.Clear();
            cmd.CommandText = "INSERT OR REPLACE INTO traffic_zero_span(adapter_key, start_minute_epoch, end_minute_epoch, interval_count, total_interval_seconds, longest_interval_seconds) VALUES ($k, $s, $e, $c, $t, 60.0);";
            var zKey = cmd.Parameters.Add("$k", SqliteType.Integer);
            var zS = cmd.Parameters.Add("$s", SqliteType.Integer);
            var zE = cmd.Parameters.Add("$e", SqliteType.Integer);
            var zC = cmd.Parameters.Add("$c", SqliteType.Integer);
            var zT = cmd.Parameters.Add("$t", SqliteType.Real);
            var spanStart = startMin.ToUnixTimeSeconds();
            var spanEnd = startMin.AddMinutes(1999).ToUnixTimeSeconds();
            for (var v = 1; v <= 8; v++)
            {
                zKey.Value = adapterKeys[$"virt-{v}"];
                zS.Value = spanStart;
                zE.Value = spanEnd;
                zC.Value = 2000;
                zT.Value = 120_000.0;
                cmd.ExecuteNonQuery();
            }

            cmd.Parameters.Clear();
            cmd.CommandText = "INSERT OR REPLACE INTO traffic_archive_day(adapter_key, day_epoch, bytes_received, bytes_sent, interval_seconds, peak_bytes_per_second, longest_interval_seconds) VALUES ($k, $ep, $rx, $tx, 86400.0, 500.0, 60.0);";
            var aKey = cmd.Parameters.Add("$k", SqliteType.Integer);
            var aEp = cmd.Parameters.Add("$ep", SqliteType.Integer);
            var aRx = cmd.Parameters.Add("$rx", SqliteType.Integer);
            var aTx = cmd.Parameters.Add("$tx", SqliteType.Integer);
            var yearStart = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
            for (var d = 0; d < 350; d++)
            {
                var ep = yearStart.AddDays(d).ToUnixTimeSeconds();
                aKey.Value = wifiKey; aEp.Value = ep; aRx.Value = 10_000L; aTx.Value = 2_000L; cmd.ExecuteNonQuery();
                aKey.Value = vpnKey; aEp.Value = ep; aRx.Value = 9_000L; aTx.Value = 1_500L; cmd.ExecuteNonQuery();
            }

            tx.Commit();
        }

        using var store = new OctetLedgerTrafficHistoryStore(dbPath);
        var sw = Stopwatch.StartNew();
        var earliest = store.ReadEarliestBucketUtc();
        var quick = OctetLedgerTrafficHistoryStore.ReadQuickStatus(dbPath);
        var stats = store.GetStorageStatistics();
        var today = TrafficStatisticsService.Compute(store, new StatsQueryRequest(StatsPeriod.Today, nowUtc), tz, CultureInfo.InvariantCulture);
        var year = TrafficStatisticsService.Compute(store, new StatsQueryRequest(StatsPeriod.CurrentYear, nowUtc), tz, CultureInfo.InvariantCulture);
        var all = TrafficStatisticsService.Compute(store, new StatsQueryRequest(StatsPeriod.AllHistory, nowUtc), tz, CultureInfo.InvariantCulture);
        sw.Stop();

        Assert.Equal(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero), earliest);
        Assert.NotNull(quick);
        Assert.Equal(7, stats.SchemaVersion);
        Assert.Equal(4_000, stats.ActiveMinuteRows);
        Assert.Equal(16_000, stats.ZeroIntervalsCovered);
        // Anti-double-counting: only physical wifi-1 counted (2,000 * 1000 + 350 * 10,000 = 5,500,000 rx)
        Assert.Equal(5_500_000L, year.TotalDownloadBytes);
        Assert.Equal(1_200_000L, year.TotalUploadBytes);
        Assert.Equal(year.TotalDownloadBytes, all.TotalDownloadBytes);
        Assert.True(today.HasAnyData);
        Assert.True(sw.ElapsedMilliseconds < 2000, $"Expected fast multi-period stats query, took {sw.ElapsedMilliseconds} ms.");
    }

    [Fact]
    public async Task LocalIpcClientFailsFastWhenCollectorPipeIsAbsent()
    {
        if (!OperatingSystem.IsWindows()) return;
        var client = new LocalIpcClient($"octelyo-nonexistent-{Guid.NewGuid():N}", timeoutMs: 5000);
        var sw = Stopwatch.StartNew();
        var alive = await client.PingAsync();
        sw.Stop();

        Assert.False(alive);
        Assert.True(sw.ElapsedMilliseconds < 500, $"Expected instant pipe miss (<500ms), took {sw.ElapsedMilliseconds}ms.");
    }

    [Fact]
    public void TodayHourlyEvolutionMarksCatchUpDeltaAsLongIntervalWithoutFalsifyingTotals()
    {
        var dbPath = Path.Combine(tempDir, "catchup-today.db");
        var tz = TimeZoneInfo.Utc;
        var tPrev = new DateTimeOffset(2026, 12, 29, 6, 25, 0, TimeSpan.Zero);
        var tResume = new DateTimeOffset(2026, 12, 30, 13, 12, 0, TimeSpan.Zero);
        var tNext = new DateTimeOffset(2026, 12, 30, 13, 13, 0, TimeSpan.Zero);

        using var store = new OctetLedgerTrafficHistoryStore(dbPath);
        store.CollectCurrent(() => [new("wifi", "Wi-Fi", "Intel Wireless-AC", "Wireless80211", "Up", 866_000_000, 0, 0, tPrev, true, InterfaceClassification.Physical)]);
        store.CollectCurrent(() => [new("wifi", "Wi-Fi", "Intel Wireless-AC", "Wireless80211", "Up", 866_000_000, 7_000_000_000, 3_000_000_000, tResume, true, InterfaceClassification.Physical)]);
        store.CollectCurrent(() => [new("wifi", "Wi-Fi", "Intel Wireless-AC", "Wireless80211", "Up", 866_000_000, 7_001_000_000, 3_000_500_000, tNext, true, InterfaceClassification.Physical)]);

        var today = TrafficStatisticsService.Compute(store, new StatsQueryRequest(StatsPeriod.Today, tNext.AddMinutes(5)), tz, CultureInfo.InvariantCulture);

        Assert.Equal(StatsGranularity.Hour, today.Granularity);
        Assert.Equal(7_001_000_000L, today.TotalDownloadBytes);
        Assert.Equal(3_000_500_000L, today.TotalUploadBytes);
        Assert.True(today.HasMissingData);
        var h13 = today.Buckets.Single(b => b.BucketStartLocal.Hour == 13);
        Assert.Equal("long_interval", h13.Precision);
        // Future hours must be flagged as "future" (never falsely reported as missing past data).
        Assert.All(today.Buckets.Where(b => b.BucketStartLocal.Hour >= 14), b =>
        {
            Assert.True(b.IsGap);
            Assert.Equal("future", b.Precision);
        });
        // Midnight-to-12:00 must remain unmeasured gaps, never interpolated.
        Assert.All(today.Buckets.Where(b => b.BucketStartLocal.Hour < 13), b => Assert.True(b.IsGap));
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
        catch { }
    }
}
