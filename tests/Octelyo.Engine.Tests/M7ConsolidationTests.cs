using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Octelyo.Abstractions;
using Octelyo.Engine;

namespace Octelyo.Engine.Tests;

public sealed class M7ConsolidationTests : IDisposable
{
    private static readonly JsonSerializerOptions CamelJsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    private readonly string tempDir = Path.Combine(Path.GetTempPath(), $"octelyo-m7-{Guid.NewGuid():N}");

    public M7ConsolidationTests()
    {
        Directory.CreateDirectory(tempDir);
    }

    [Fact]
    public void BackupRotationNeverDeletesManualArchiveEvenWithAutoPrefix()
    {
        var paths = new OctelyoPlatformPaths(Path.Combine(tempDir, "rot-data"));
        var settingsStore = new OctelyoSettingsStore(paths.SettingsPath);
        settingsStore.Update(s => s with { LanguageCode = "fr-FR" });
        var svc = new OctelyoBackupService(paths, settingsStore);

        var backupsDir = Path.Combine(tempDir, "rot-backups");
        Directory.CreateDirectory(backupsDir);

        // Create a MANUAL backup deliberately named with the automatic prefix and oldest timestamp.
        var disguisedManual = Path.Combine(backupsDir, "octelyo-auto-backup-20200101-000000-000.zip");
        var manualRes = svc.CreateBackup(destinationArchivePath: disguisedManual, isAutomatic: false);
        Assert.True(manualRes.Succeeded, manualRes.Error);
        File.SetLastWriteTimeUtc(disguisedManual, new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));

        // Create 6 automatic backups (rotation keeps 5).
        for (var i = 1; i <= 6; i++)
        {
            var autoPath = Path.Combine(backupsDir, $"octelyo-auto-backup-2026120{i}-120000-000.zip");
            var r = svc.CreateBackup(destinationArchivePath: autoPath, isAutomatic: true, nowUtc: new DateTimeOffset(2026, 12, i, 12, 0, 0, TimeSpan.Zero));
            Assert.True(r.Succeeded, r.Error);
            File.SetLastWriteTimeUtc(autoPath, new DateTime(2026, 12, i, 12, 0, 0, DateTimeKind.Utc));
        }

        OctelyoBackupService.RotateAutomaticBackups(backupsDir, maxKeep: 5);

        // Manual archive MUST survive despite matching filename prefix and oldest date!
        Assert.True(File.Exists(disguisedManual));
        // Exactly 5 newest automatic backups remain.
        var remaining = Directory.GetFiles(backupsDir, "*.zip");
        Assert.Equal(6, remaining.Length); // 1 manual + 5 automatic
    }

    [Fact]
    public void CreateBackupRefusesToOverwriteExistingExplicitDestination()
    {
        var paths = new OctelyoPlatformPaths(Path.Combine(tempDir, "no-overwrite"));
        var settingsStore = new OctelyoSettingsStore(paths.SettingsPath);
        settingsStore.Update(s => s with { LanguageCode = "en-US" });
        var svc = new OctelyoBackupService(paths, settingsStore);

        var target = Path.Combine(tempDir, "foreign.zip");
        File.WriteAllText(target, "do-not-overwrite");

        var res = svc.CreateBackup(destinationArchivePath: target, isAutomatic: false);
        Assert.False(res.Succeeded);
        Assert.Equal("do-not-overwrite", File.ReadAllText(target));
    }

    [Fact]
    public void ValidateArchiveRejectsOversizedManifestAndInvalidSettingsJson()
    {
        // 1. Oversized manifest (> 64 KiB)
        var hugeManifestZip = Path.Combine(tempDir, "huge-manifest.zip");
        using (var zip = ZipFile.Open(hugeManifestZip, ZipArchiveMode.Create))
        {
            var e = zip.CreateEntry(OctelyoBackupService.ManifestFileName);
            using var w = new StreamWriter(e.Open(), Encoding.UTF8);
            w.Write(new string('A', (int)OctelyoBackupService.MaxManifestBytes + 1024));
        }
        var hugeRes = OctelyoBackupService.ValidateArchive(hugeManifestZip);
        Assert.False(hugeRes.IsValid);

        // 2. Invalid settings.json inside an otherwise valid manifest + SHA-256
        var badSettingsZip = Path.Combine(tempDir, "bad-settings.zip");
        var badPayload = Encoding.UTF8.GetBytes("{ not valid json");
        var hash = Convert.ToHexString(SHA256.HashData(badPayload)).ToLowerInvariant();
        var manifest = new BackupManifest(
            1, "Octelyo", "0.9.0-beta.1", DateTimeOffset.UtcNow, false,
            OctelyoBackupService.IntegrityNoteText,
            [new BackupFileManifestEntry("settings.json", badPayload.Length, hash)]);
        using (var zip = ZipFile.Open(badSettingsZip, ZipArchiveMode.Create))
        {
            using (var ms = zip.CreateEntry(OctelyoBackupService.ManifestFileName).Open())
                JsonSerializer.Serialize(ms, manifest, CamelJsonOptions);
            using (var ss = zip.CreateEntry("settings.json").Open())
                ss.Write(badPayload);
        }
        var badRes = OctelyoBackupService.ValidateArchive(badSettingsZip);
        Assert.False(badRes.IsValid);
        Assert.Contains("settings.json", badRes.Error ?? "", StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void RestoreDoesNotSilentlyReEnableSensitiveTogglesAndPreservesConsent()
    {
        var paths = new OctelyoPlatformPaths(Path.Combine(tempDir, "restore-safe"));
        var settingsStore = new OctelyoSettingsStore(paths.SettingsPath);
        // Backup originally had sensitive toggles enabled.
        settingsStore.Update(s => s with
        {
            CollectionConsentGranted = true,
            PerAppMonitoringEnabled = true,
            AutomaticBackups = true,
            UpdateCheckEnabled = true,
            AutomaticUpdateInstall = true,
            LanguageCode = "fr-FR"
        });
        var svc = new OctelyoBackupService(paths, settingsStore);
        var backup = svc.CreateBackup(isAutomatic: false);
        Assert.True(backup.Succeeded, backup.Error);

        // User later disabled consent and sensitive toggles.
        settingsStore.Update(s => s with
        {
            CollectionConsentGranted = false,
            PerAppMonitoringEnabled = false,
            AutomaticBackups = false,
            UpdateCheckEnabled = false,
            AutomaticUpdateInstall = false,
            LanguageCode = "de"
        });

        var restore = svc.RestoreBackup(backup.ArchivePath!, preserveCurrentConsent: true);
        Assert.True(restore.Succeeded, restore.Error);

        var after = settingsStore.Load();
        Assert.Equal("fr-FR", after.LanguageCode);
        Assert.False(after.CollectionConsentGranted);
        Assert.False(after.PerAppMonitoringEnabled);
        Assert.False(after.AutomaticBackups);
        Assert.False(after.UpdateCheckEnabled);
        Assert.False(after.AutomaticUpdateInstall);
    }

    [Fact]
    public void BudgetThresholdComparisonUsesExactInt128WithoutDoubleRoundingErrors()
    {
        // Classic IEEE-754 double trap: 7_999_999_999_999_999 / 10_000_000_000_000_000 * 100.0 == 80.0 in double!
        const long limit = 10_000_000_000_000_000L;
        const long justUnder = 7_999_999_999_999_999L;
        const long exact80 = 8_000_000_000_000_000L;

        Assert.False(BudgetEvaluationService.HasCrossedThresholdExact(justUnder, limit, 80));
        Assert.True(BudgetEvaluationService.HasCrossedThresholdExact(exact80, limit, 80));
        Assert.True(BudgetEvaluationService.HasCrossedThresholdExact(exact80 + 1, limit, 80));
        Assert.False(BudgetEvaluationService.HasCrossedThresholdExact(limit - 1, limit, 100));
        Assert.True(BudgetEvaluationService.HasCrossedThresholdExact(limit, limit, 100));
    }

    [Fact]
    public void BudgetDetectsDailyArchiveStraddlingPeriodStartBoundary()
    {
        var start = new DateTimeOffset(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);
        var end = new DateTimeOffset(2026, 12, 11, 12, 0, 0, TimeSpan.Zero);
        var now = new DateTimeOffset(2026, 12, 10, 20, 0, 0, TimeSpan.Zero);
        var period = new BudgetPeriodBounds(start, end, start, end);
        var budget = new BudgetDefinition(
            "b1", "Test", true, 1_000_000, BudgetDisplayUnit.MB, BudgetPeriodKind.Daily, 1,
            BudgetDirectionKind.Total, BudgetScopeKind.AllIncludedInterfaces, null, null,
            [50, 80, 100], true, 1, start, start);

        // Daily archive spans [2026-12-10 00:00Z, 2026-12-11 00:00Z), straddling period.StartUtc (12:00Z).
        var archive = new TrafficBucketInfo(
            "wifi", "Wi-Fi", new DateTimeOffset(2026, 12, 10, 0, 0, 0, TimeSpan.Zero),
            500_000, 100_000, 86_400, null, null, "Intel Wi-Fi 6", "Wireless80211", IsDailyArchive: true);

        var eval = BudgetEvaluationService.EvaluateSingle(budget, period, [archive], null, now);
        Assert.True(eval.IsPartialData);
        Assert.True(eval.Forecast.IncludesDailyArchiveApproximation);
    }

    [Fact]
    public void NotifyIconDataWFieldOffsetsMatch64BitWindowsSdk()
    {
        // Both x64 and ARM64 Windows are 64-bit LLP64 with identical NOTIFYICONDATAW layout.
        var (wcSize, nidSize) = WindowsShellNotificationService.GetNativeStructSizes();
        var offsets = WindowsShellNotificationService.GetNotifyIconDataFieldOffsets();

        Assert.Equal(80, wcSize);
        Assert.Equal(976, nidSize);
        Assert.Equal(0, offsets["cbSize"]);
        Assert.Equal(8, offsets["hWnd"]);
        Assert.Equal(16, offsets["uID"]);
        Assert.Equal(20, offsets["uFlags"]);
        Assert.Equal(24, offsets["uCallbackMessage"]);
        Assert.Equal(32, offsets["hIcon"]);
        Assert.Equal(40, offsets["szTip"]);
        Assert.Equal(296, offsets["dwState"]);
        Assert.Equal(300, offsets["dwStateMask"]);
        Assert.Equal(304, offsets["szInfo"]);
        Assert.Equal(816, offsets["uTimeoutOrVersion"]);
        Assert.Equal(820, offsets["szInfoTitle"]);
        Assert.Equal(948, offsets["dwInfoFlags"]);
        Assert.Equal(952, offsets["guidItem"]);
        Assert.Equal(968, offsets["hBalloonIcon"]);
    }

    [Fact]
    public void NotificationEnqueueRejectsExpiredAndIsolatesCallbackExceptions()
    {
        using var svc = new WindowsShellNotificationService();
        NotificationDeliveryResult? expiredRes = null;
        var ok = svc.Enqueue(
            new NotificationMessage("exp", "Title", "Body", NotificationSeverity.Info,
                DateTimeOffset.UtcNow.AddHours(-2), DateTimeOffset.UtcNow.AddHours(-1)),
            r =>
            {
                expiredRes = r;
                throw new InvalidOperationException("Simulated callback failure");
            });
        // Even if callback throws, wait: direct expired callback runs inline — guard ensures test expects either handled or caught.
        Assert.False(ok);
        Assert.NotNull(expiredRes);
        Assert.Equal(NotificationDeliveryStatus.Expired, expiredRes!.Status);
    }

    [Fact]
    public void AutoStartRefusesActivationWithoutConsentAndBuildsCollectorOnlyCommand()
    {
        var denied = AutoStartService.SetEnabled(true, collectionConsentGranted: false);
        Assert.False(denied.IsEnabled);
        Assert.Equal("consent_required", denied.Error);

        var cmd = AutoStartService.BuildCollectorCommand(@"C:\Apps\Octelyo\octelyo-collector.exe", @"C:\Users\Test\AppData\Local\Octelyo", 60);
        Assert.Contains("octelyo-collector.exe", cmd, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Octelyo.exe", cmd, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("--interval 60", cmd, StringComparison.Ordinal);
        Assert.Contains("--data-dir", cmd, StringComparison.Ordinal);
    }

    [Fact]
    public void UpdateServiceEnforcesPrivateBuildPolicySignatureHttpsAndSha256()
    {
        var privateRes = UpdateService.EvaluateManifest([], "0.9.0-beta.1", "win-x64", "msi", UpdateService.PrivateBuildPolicy);
        Assert.False(privateRes.Succeeded);
        Assert.True(privateRes.IsDisabledInPrivateBuild);

        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var pubSpki = Convert.ToBase64String(ecdsa.ExportSubjectPublicKeyInfo());
        var policy = new UpdatePolicy(true, "github.com", pubSpki, IncludePrereleases: false, "standalone");

        var validHash = new string('a', 64);
        var manifest = new UpdateManifest(
            1, "Octelyo", "1.0.0", IsPrerelease: false, DateTimeOffset.UtcNow,
            "https://github.com/Roman-Cuisset/Octelyo/releases/tag/v1.0.0",
            "0.6.0-alpha.1",
            [new UpdateAssetDescriptor("win-x64", "msi", "Octelyo-1.0.0-win-x64.msi", "https://github.com/Roman-Cuisset/Octelyo/releases/download/v1.0.0/Octelyo-1.0.0-win-x64.msi", 42_000_000, validHash)]);
        var raw = JsonSerializer.SerializeToUtf8Bytes(manifest, CamelJsonOptions);
        var sig = Convert.ToBase64String(ecdsa.SignData(raw, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation));

        var ok = UpdateService.EvaluateManifest(raw, "0.9.0-beta.1", "win-x64", "msi", policy, sig);
        Assert.True(ok.Succeeded, ok.Error);
        Assert.True(ok.UpdateAvailable);
        Assert.NotNull(ok.MatchingAsset);

        // Tampered manifest fails signature verification.
        var tampered = (byte[])raw.Clone();
        tampered[0] ^= 0x01;
        var badSig = UpdateService.EvaluateManifest(tampered, "0.9.0-beta.1", "win-x64", "msi", policy, sig);
        Assert.False(badSig.Succeeded);
        Assert.Equal("invalid_manifest_signature", badSig.Error);

        // HTTP / untrusted host rejected.
        Assert.False(UpdateService.IsAllowedSourceUrl("http://github.com/test"));
        Assert.False(UpdateService.IsAllowedSourceUrl("https://evil.example.com/test"));
        Assert.True(UpdateService.IsAllowedSourceUrl("https://github.com/Roman-Cuisset/Octelyo/releases/latest"));

        // SemVer ordering.
        Assert.True(UpdateService.CompareSemVer("0.9.0-beta.1", "0.9.0-beta.2") < 0);
        Assert.True(UpdateService.CompareSemVer("0.9.0-beta.2", "1.0.0") < 0);
        Assert.True(UpdateService.CompareSemVer("1.0.0", "1.0.0-rc.1") > 0);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
        catch (IOException) { }
    }
}
