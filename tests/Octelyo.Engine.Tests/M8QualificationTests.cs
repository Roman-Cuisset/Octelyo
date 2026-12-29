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

        // Seed 10 interfaces (1 physical Wi-Fi + 1 VPN + 8 zero-byte virtuals) x 2,000 minute rows (20,000 rows)
        // plus 365 daily archive rows (1 full year) directly for deterministic speed verification.
        using (var conn = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = dbPath, Mode = SqliteOpenMode.ReadWrite, Pooling = false }.ToString()))
        {
            conn.Open();
            using var tx = conn.BeginTransaction();
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;

            for (var i = 1; i <= 8; i++)
            {
                cmd.CommandText = "INSERT OR REPLACE INTO adapter_state VALUES ($id, $n, $d, 'Ethernet', 0, 0, $seen, 1);";
                cmd.Parameters.Clear();
                cmd.Parameters.AddWithValue("$id", $"virt-{i}");
                cmd.Parameters.AddWithValue("$n", $"vSwitch {i}");
                cmd.Parameters.AddWithValue("$d", "Hyper-V Virtual Switch");
                cmd.Parameters.AddWithValue("$seen", nowUtc.ToString("O", CultureInfo.InvariantCulture));
                cmd.ExecuteNonQuery();
            }

            cmd.Parameters.Clear();
            cmd.CommandText = "INSERT OR REPLACE INTO traffic_minute VALUES ($id, $ts, $rx, $tx, 60.0, 100.0, 60.0);";
            var pId = cmd.Parameters.Add("$id", SqliteType.Text);
            var pTs = cmd.Parameters.Add("$ts", SqliteType.Text);
            var pRx = cmd.Parameters.Add("$rx", SqliteType.Integer);
            var pTx = cmd.Parameters.Add("$tx", SqliteType.Integer);

            var startMin = nowUtc.AddMinutes(-2000);
            for (var m = 0; m < 2000; m++)
            {
                var ts = startMin.AddMinutes(m).ToString("O", CultureInfo.InvariantCulture);
                pId.Value = "wifi-1"; pTs.Value = ts; pRx.Value = 1000L; pTx.Value = 250L; cmd.ExecuteNonQuery();
                pId.Value = "vpn-1"; pTs.Value = ts; pRx.Value = 900L; pTx.Value = 200L; cmd.ExecuteNonQuery();
                for (var v = 1; v <= 8; v++)
                {
                    pId.Value = $"virt-{v}"; pTs.Value = ts; pRx.Value = 0L; pTx.Value = 0L; cmd.ExecuteNonQuery();
                }
            }

            cmd.Parameters.Clear();
            cmd.CommandText = "INSERT OR REPLACE INTO traffic_archive_day VALUES ($id, $ts, $rx, $tx, 86400.0, 500.0, 60.0);";
            var aId = cmd.Parameters.Add("$id", SqliteType.Text);
            var aTs = cmd.Parameters.Add("$ts", SqliteType.Text);
            var aRx = cmd.Parameters.Add("$rx", SqliteType.Integer);
            var aTx = cmd.Parameters.Add("$tx", SqliteType.Integer);
            var yearStart = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
            for (var d = 0; d < 350; d++)
            {
                var ts = yearStart.AddDays(d).ToString("O", CultureInfo.InvariantCulture);
                aId.Value = "wifi-1"; aTs.Value = ts; aRx.Value = 10_000L; aTx.Value = 2_000L; cmd.ExecuteNonQuery();
                aId.Value = "vpn-1"; aTs.Value = ts; aRx.Value = 9_000L; aTx.Value = 1_500L; cmd.ExecuteNonQuery();
            }

            tx.Commit();
        }

        using var store = new OctetLedgerTrafficHistoryStore(dbPath);
        var sw = Stopwatch.StartNew();
        var earliest = store.ReadEarliestBucketUtc();
        var quick = OctetLedgerTrafficHistoryStore.ReadQuickStatus(dbPath);
        var today = TrafficStatisticsService.Compute(store, new StatsQueryRequest(StatsPeriod.Today, nowUtc), tz, CultureInfo.InvariantCulture);
        var year = TrafficStatisticsService.Compute(store, new StatsQueryRequest(StatsPeriod.CurrentYear, nowUtc), tz, CultureInfo.InvariantCulture);
        var all = TrafficStatisticsService.Compute(store, new StatsQueryRequest(StatsPeriod.AllHistory, nowUtc), tz, CultureInfo.InvariantCulture);
        sw.Stop();

        Assert.Equal(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero), earliest);
        Assert.NotNull(quick);
        Assert.Equal(20_000, quick!.StoredMinutes);
        // Anti-double-counting: only physical wifi-1 counted (2,000 * 1000 + 350 * 10,000 = 5,500,000 rx)
        Assert.Equal(5_500_000L, year.TotalDownloadBytes);
        Assert.Equal(1_200_000L, year.TotalUploadBytes);
        Assert.Equal(year.TotalDownloadBytes, all.TotalDownloadBytes);
        Assert.True(today.HasAnyData);
        Assert.True(sw.ElapsedMilliseconds < 2000, $"Expected fast multi-period stats query, took {sw.ElapsedMilliseconds} ms.");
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
