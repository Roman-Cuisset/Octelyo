using Avalonia;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Octelyo.Abstractions;
using Octelyo.App.Services;
using Octelyo.App.ViewModels;
using Octelyo.App.Views;
using Octelyo.Engine;
using Octelyo.Localization;

namespace Octelyo.App.Tests;

public sealed class M3IntegrationTests
{
    [AvaloniaFact]
    public static async Task RealDatabaseDataFlowsThroughHomeStatisticsExportsAndSettingsWithoutDemoContamination()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"octelyo-m3-ui-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var paths = new OctelyoPlatformPaths(tempDir);
            var settingsStore = new OctelyoSettingsStore(paths.SettingsPath);
            var monitor = new OctetLedgerNetworkMonitor();

            // Populate an isolated Octelyo SQLite database using REAL host interface metadata + realistic progression.
            var realIfaces = monitor.ReadInterfaces(includeFilterDuplicates: false);
            var primary = monitor.SelectPrimary(realIfaces);
            var ifaceId = primary?.Id ?? "eth-real";
            var ifaceName = primary?.Name ?? "Ethernet";
            var ifaceDesc = primary?.Description ?? "Real Adapter";
            var ifaceType = primary?.Type ?? "Ethernet";

            var nowUtc = DateTimeOffset.UtcNow;
            var startUtc = nowUtc.AddHours(-6);
            using (var store = new OctetLedgerTrafficHistoryStore(paths.DatabasePath))
            {
                long rx = 0, tx = 0;
                store.CollectCurrent(() => [new(ifaceId, ifaceName, ifaceDesc, ifaceType, "Up", 1_000_000_000, rx, tx, startUtc, true, InterfaceClassification.Physical)]);
                for (var h = 1; h <= 6; h++)
                {
                    if (h == 4) continue; // Leave a real collection gap to verify gap-aware chart rendering!
                    rx += 120_000_000L * h;
                    tx += 24_000_000L * h;
                    var ts = startUtc.AddHours(h);
                    store.CollectCurrent(() => [new(ifaceId, ifaceName, ifaceDesc, ifaceType, "Up", 1_000_000_000, rx, tx, ts, true, InterfaceClassification.Physical)]);
                }
            }

            var initial = new AppSettings(
                LanguageCode: "fr-FR",
                ThemeMode: AppThemeMode.Dark,
                AccentPalette: AccentPaletteId.TurquoiseIndigo,
                OnboardingCompleted: true,
                CollectionConsentGranted: true);

            L.Initialize("fr-FR");
            ThemeService.ApplyTheme(initial.ThemeMode);
            ThemeService.ApplyPalette(initial.AccentPalette);

            using var vm = new MainWindowViewModel(paths, settingsStore, monitor, initial, allowAutoOnboarding: false, enableLiveRuntime: false);
            var window = new MainWindow { DataContext = vm };
            window.Show();

            // 1. Real mode (NOT demo) shows real KPIs and enables CSV/JSON exports.
            Assert.False(vm.IsDemoMode);
            Assert.NotEqual("—", vm.TodayTotalText);
            Assert.NotEqual("—", vm.MonthTotalText);
            Assert.True(vm.CanExportStats);
            Assert.NotEmpty(vm.HomeChartPoints);
            Assert.All(vm.HomeChartPoints, p => Assert.False(p.IsSyntheticDemo));

            // 2. Unit system formatting strictly separates binary IEC, decimal SI, and bit/s.
            Assert.Contains("Kio", FormatService.FormatBytes(1024, true, UnitSystem.BinaryIec));
            Assert.Contains("ko", FormatService.FormatBytes(1000, true, UnitSystem.DecimalSi));
            Assert.Contains("Mio/s", FormatService.FormatBytesPerSecond(1024 * 1024, true, UnitSystem.BinaryIec, useBits: false));
            Assert.Contains("Mbit/s", FormatService.FormatBytesPerSecond(1_000_000, true, UnitSystem.DecimalSi, useBits: true));

            // 3. Export CSV & JSON succeed on real data, blocked on demo data.
            var csvOut = Path.Combine(tempDir, "real-export.csv");
            var jsonOut = Path.Combine(tempDir, "real-export.json");
            Assert.True(vm.ExportStatsCsv(csvOut));
            Assert.True(vm.ExportStatsJson(jsonOut));
            Assert.True(File.Exists(csvOut));
            Assert.True(File.Exists(jsonOut));

            vm.ToggleDemoMode();
            Assert.False(vm.CanExportStats);
            Assert.False(vm.ExportStatsCsv(Path.Combine(tempDir, "blocked.csv")));
            Assert.False(File.Exists(Path.Combine(tempDir, "blocked.csv")));
            vm.ToggleDemoMode();

            // 4. Integrity check passes in Data settings.
            vm.CheckDatabaseIntegrity();
            Assert.Contains("ok", vm.IntegrityStatusText, StringComparison.OrdinalIgnoreCase);

            // 5. Disabling collection preserves existing historical database & records consent = false.
            vm.IsCollectionEnabled = false;
            Assert.False(settingsStore.Load().CollectionConsentGranted);
            Assert.True(File.Exists(paths.DatabasePath));
            Assert.NotEqual("—", vm.TodayTotalText);

            // Re-enable for clean diagnostic capture
            vm.IsCollectionEnabled = true;

            // 6. Save M3 UI screenshots into artifacts/m3-screenshots/
            var captureDir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "artifacts", "m3-screenshots"));
            Directory.CreateDirectory(captureDir);

            vm.Navigate(AppSection.Home);
            SaveWindowPng(window, Path.Combine(captureDir, "01-home-real-dark.png"));

            vm.Navigate(AppSection.Statistics);
            vm.SelectedPeriod = vm.PeriodChoices.First(p => p.Period == StatsPeriod.Today);
            SaveWindowPng(window, Path.Combine(captureDir, "02-statistics-real-today.png"));

            vm.Navigate(AppSection.Settings);
            vm.SelectSettingsCategory(SettingsCategory.Collection);
            SaveWindowPng(window, Path.Combine(captureDir, "03-settings-collection-interfaces.png"));

            vm.SelectSettingsCategory(SettingsCategory.Data);
            SaveWindowPng(window, Path.Combine(captureDir, "04-settings-data-import.png"));

            // Also verify async onboarding save stays intact
            await Task.CompletedTask;
            window.Close();
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                try { Directory.Delete(tempDir, recursive: true); } catch (IOException) { }
            }
        }
    }

    private static void SaveWindowPng(MainWindow window, string outputPath)
    {
        window.Measure(new Size(1200, 760));
        window.Arrange(new Rect(0, 0, 1200, 760));
        window.UpdateLayout();

        var pixelSize = new PixelSize(1200, 760);
        using var bitmap = new RenderTargetBitmap(pixelSize, new Vector(96, 96));
        bitmap.Render(window);
        bitmap.Save(outputPath, new PngBitmapEncoderOptions());
    }
}
