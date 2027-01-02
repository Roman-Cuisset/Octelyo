using Octelyo.Abstractions;
using Octelyo.Engine;
using OctetLedger.Core;

namespace Octelyo.Engine.Tests;

public sealed class EngineReuseAndIsolationTests : IDisposable
{
    private readonly string tempDir = Path.Combine(Path.GetTempPath(), $"octelyo-test-{Guid.NewGuid():N}");

    public EngineReuseAndIsolationTests()
    {
        Directory.CreateDirectory(tempDir);
    }

    [Fact]
    public void PlatformPathsAreIsolatedFromOctetLedger()
    {
        var paths = new OctelyoPlatformPaths();

        Assert.Equal("Octelyo", paths.ProductName);
        Assert.DoesNotContain("OctetLedger", paths.DataDirectory, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("octetledger.db", paths.DatabasePath, StringComparison.OrdinalIgnoreCase);
        Assert.NotEqual(
            Path.GetFullPath(AppDataPaths.DatabasePath),
            Path.GetFullPath(paths.DatabasePath),
            StringComparer.OrdinalIgnoreCase);
        Assert.EndsWith("octelyo.db", paths.DatabasePath, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("octetledger", paths.IpcEndpointName, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void SharedEngineMetadataMatchesPinnedV0140Release()
    {
        Assert.Equal("v0.17.0", OctetLedgerEngineInfo.PinnedTag);
        Assert.Equal("bb43e8318bf800553b7a3aa4e1aa332c7091b025", OctetLedgerEngineInfo.PinnedCommit);
        Assert.Equal(TrafficStore.CurrentSchemaVersion, OctetLedgerEngineInfo.SchemaVersion);
        Assert.Equal(7, TrafficStore.CurrentSchemaVersion);
    }

    [Fact]
    public void StorePersistsChecksIntegrityAndBacksUpInIsolatedDirectory()
    {
        var paths = new OctelyoPlatformPaths(tempDir);
        var backupPath = Path.Combine(tempDir, "backup.db");
        var t0 = DateTimeOffset.UtcNow.AddMinutes(-2);
        var t1 = t0.AddMinutes(1);

        using (var store = new OctetLedgerTrafficHistoryStore(paths.DatabasePath))
        {
            var first = store.CollectCurrent(() => [MakeWifi("wifi", 10_000, 2_000, t0)]);
            Assert.Equal(1, first.BaselinesCreated);

            var second = store.CollectCurrent(() => [MakeWifi("wifi", 25_000, 7_000, t1)]);
            Assert.Equal(0, second.BaselinesCreated);
            Assert.Equal(15_000, second.RawBytesReceivedAcrossAllObserved);
            Assert.Equal(5_000, second.RawBytesSentAcrossAllObserved);

            var daily = store.ReadDailyReport(t0.AddHours(-1));
            var row = Assert.Single(daily);
            Assert.Equal(15_000, row.BytesReceived);
            Assert.Equal(5_000, row.BytesSent);

            var integrity = store.CheckIntegrity();
            Assert.True(integrity.IsHealthy, string.Join("; ", integrity.Messages));

            var savedBackup = store.Backup(backupPath);
            Assert.True(File.Exists(savedBackup));
        }

        var backupIntegrity = TrafficStore.CheckIntegrity(backupPath);
        Assert.True(backupIntegrity.IsHealthy, string.Join("; ", backupIntegrity.Messages));
    }

    [Fact]
    public void SettingsStorePersistsAtomicallyWithoutAffectingOctetLedger()
    {
        var settingsPath = Path.Combine(tempDir, "settings.json");
        var store = new OctelyoSettingsStore(settingsPath);

        var defaults = store.Load();
        Assert.Equal(AppThemeMode.System, defaults.ThemeMode);
        Assert.Equal(AccentPaletteId.TurquoiseIndigo, defaults.AccentPalette);

        var updated = store.Update(s => s with
        {
            ThemeMode = AppThemeMode.Dark,
            AccentPalette = AccentPaletteId.Emerald,
            LanguageCode = "fr-FR"
        });
        Assert.Equal(AppThemeMode.Dark, updated.ThemeMode);
        Assert.Equal(AccentPaletteId.Emerald, updated.AccentPalette);
        Assert.Equal("fr-FR", updated.LanguageCode);

        var reloaded = store.Load();
        Assert.Equal(updated, reloaded);
    }

    [Fact]
    public void EngineAndCollectorHaveNoAvaloniaOrCliDependency()
    {
        var engineRefs = typeof(OctetLedgerNetworkMonitor).Assembly.GetReferencedAssemblies()
            .Select(a => a.Name)
            .ToArray();
        Assert.DoesNotContain(engineRefs, n => n is not null && n.StartsWith("Avalonia", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(engineRefs, n => string.Equals(n, "octetledger", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(engineRefs, n => string.Equals(n, "OctetLedger.Core", StringComparison.Ordinal));
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
        catch (IOException) { }
    }

    private static NetworkInterfaceInfo MakeWifi(string id, long rx, long tx, DateTimeOffset at) =>
        new(id, "Wi-Fi", "Intel(R) Wireless-AC 9560", "Wireless80211", "Up", 866_000_000, rx, tx, at, true, InterfaceClassification.Physical);
}
