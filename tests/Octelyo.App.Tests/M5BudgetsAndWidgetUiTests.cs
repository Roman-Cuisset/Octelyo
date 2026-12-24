using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Octelyo.Abstractions;
using Octelyo.App.Services;
using Octelyo.App.ViewModels;
using Octelyo.App.Views;
using Octelyo.Engine;
using Octelyo.Localization;

namespace Octelyo.App.Tests;

public sealed class M5BudgetsAndWidgetUiTests
{
    [AvaloniaFact]
    public static void BudgetsPageCrudFormHomeIntegrationWidgetModesAndScreenshots()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"octelyo-m5-ui-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var paths = new OctelyoPlatformPaths(tempDir);
            var settingsStore = new OctelyoSettingsStore(paths.SettingsPath);
            var monitor = new OctetLedgerNetworkMonitor();
            var nowUtc = DateTimeOffset.UtcNow;

            // Populate isolated physical traffic DB so budgets compute real values (not demo!).
            var realIfaces = monitor.ReadInterfaces(includeFilterDuplicates: false);
            var primary = monitor.SelectPrimary(realIfaces);
            var ifaceId = primary?.Id ?? "wifi-ref";
            var ifaceName = primary?.Name ?? "Wi-Fi";
            var ifaceDesc = primary?.Description ?? "Wi-Fi Adapter";
            var ifaceType = primary?.Type ?? "Wireless80211";
            var localTodayStart = new DateTimeOffset(DateTime.Now.Date, TimeZoneInfo.Local.GetUtcOffset(DateTime.Now.Date)).ToUniversalTime();
            const long gib = 1024L * 1024 * 1024;
            using (var trafficStore = new OctetLedgerTrafficHistoryStore(paths.DatabasePath))
            {
                trafficStore.CollectCurrent(() => [new(ifaceId, ifaceName, ifaceDesc, ifaceType, "Up", 866_000_000, 0, 0, localTodayStart.AddMinutes(5), true, InterfaceClassification.Physical)]);
                trafficStore.CollectCurrent(() => [new(ifaceId, ifaceName, ifaceDesc, ifaceType, "Up", 866_000_000, (long)(11.4 * gib), (long)(1.8 * gib), nowUtc.AddMinutes(-2), true, InterfaceClassification.Physical)]);
            }

            var settings = new AppSettings(
                LanguageCode: "fr-FR",
                ThemeMode: AppThemeMode.Dark,
                AccentPalette: AccentPaletteId.TurquoiseIndigo,
                OnboardingCompleted: true,
                CollectionConsentGranted: true,
                DesktopWidgetEnabled: false,
                BudgetNotificationsEnabled: true);
            settingsStore.Update(_ => settings);

            L.Initialize("fr-FR");
            ThemeService.ApplyTheme(settings.ThemeMode);
            ThemeService.ApplyPalette(settings.AccentPalette);

            var captureDir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "artifacts", "m5-screenshots"));
            Directory.CreateDirectory(captureDir);

            using (var vm = new MainWindowViewModel(paths, settingsStore, monitor, settings, allowAutoOnboarding: false, enableLiveRuntime: false))
            {
                var window = new MainWindow { DataContext = vm, Width = 1280, Height = 920 };
                window.Show();

                // 1. Starts with zero budgets automatically created.
                vm.Navigate(AppSection.Budgets);
                Assert.True(vm.ShowBudgetsEmptyState);
                Assert.False(File.Exists(paths.BudgetsDatabasePath));
                SaveWindowPng(window, Path.Combine(captureDir, "01-budgets-dark-empty.png"));

                // 2. Open form & test validation errors.
                vm.OpenCreateBudgetForm();
                Assert.True(vm.IsBudgetFormOpen);
                vm.BudgetFormName = "   ";
                vm.SaveBudgetForm();
                Assert.True(vm.HasBudgetFormError);
                Assert.True(vm.IsBudgetFormOpen);

                vm.BudgetFormName = "Fibre Maison";
                vm.BudgetFormLimitText = "-5";
                vm.SaveBudgetForm();
                Assert.True(vm.HasBudgetFormError);

                vm.BudgetFormLimitText = "250";
                vm.BudgetFormThresholdsText = "abc";
                vm.SaveBudgetForm();
                Assert.True(vm.HasBudgetFormError);

                // Valid form screenshot.
                vm.BudgetFormThresholdsText = "50, 80, 100";
                vm.BudgetFormError = string.Empty;
                SaveWindowPng(window, Path.Combine(captureDir, "02-budgets-dark-form.png"));

                // Save first budget (Monthly, Normal/On track).
                vm.SaveBudgetForm();
                Assert.False(vm.IsBudgetFormOpen);
                Assert.False(vm.ShowBudgetsEmptyState);
                Assert.Single(vm.BudgetCards);
                vm.DismissToast();

                // Save second budget (Daily, Near threshold ~88%).
                vm.OpenCreateBudgetForm();
                vm.BudgetFormName = "Quotidien Bureau";
                vm.BudgetFormPeriod = vm.BudgetPeriodChoices.First(p => p.Period == BudgetPeriodKind.Daily);
                vm.BudgetFormLimitText = "15";
                vm.BudgetFormThresholdsText = "50, 80, 100";
                vm.SaveBudgetForm();

                // Save third budget (Daily, Exceeded >100%).
                vm.OpenCreateBudgetForm();
                vm.BudgetFormName = "Mobile Partagé";
                vm.BudgetFormPeriod = vm.BudgetPeriodChoices.First(p => p.Period == BudgetPeriodKind.Daily);
                vm.BudgetFormLimitText = "10";
                vm.BudgetFormThresholdsText = "50, 80, 100";
                vm.SaveBudgetForm();
                vm.DismissToast();

                Assert.Equal(3, vm.BudgetCards.Count);
                Assert.Contains(vm.BudgetCards, c => c.IsExceeded);
                Assert.Contains(vm.BudgetCards, c => c.IsWarning);
                Assert.Contains(vm.BudgetCards, c => c.IsNormal);
                Assert.Equal(3, vm.HomeBudgetCards.Count);

                // Record one sample notification/history event in budgets DB so history card looks authentic.
                using (var bStore = new BudgetStore(paths.BudgetsDatabasePath))
                {
                    var mobile = bStore.GetAllBudgets().First(b => b.Name == "Mobile Partagé");
                    bStore.RecordHistoryEvent(
                        mobile.Id, mobile.Name, "exceeded",
                        nowUtc.Date, nowUtc.Date.AddDays(1), (long)(13.2 * gib), mobile.LimitBytes,
                        100, isPartialData: false, nowUtc.AddMinutes(-3));
                }
                vm.Navigate(AppSection.Budgets);

                // Capture Dark & Light active budgets.
                SaveWindowPng(window, Path.Combine(captureDir, "03-budgets-dark-active.png"));
                vm.SelectTheme(AppThemeMode.Light);
                SaveWindowPng(window, Path.Combine(captureDir, "04-budgets-light-active.png"));
                vm.SelectTheme(AppThemeMode.Dark);

                // Capture Home dashboard with active budgets integrated.
                vm.Navigate(AppSection.Home);
                SaveWindowPng(window, Path.Combine(captureDir, "05-home-active-budgets-dark.png"));

                // Capture Settings -> General (Notifications & Desktop Widget).
                vm.Navigate(AppSection.Settings);
                vm.SelectSettingsCategory(SettingsCategory.General);
                ScrollMainViewerToBottom(window);
                SaveWindowPng(window, Path.Combine(captureDir, "06-settings-widget-notifications-dark.png"));
                vm.SelectTheme(AppThemeMode.Light);
                SaveWindowPng(window, Path.Combine(captureDir, "07-settings-widget-notifications-light.png"));
                vm.SelectTheme(AppThemeMode.Dark);

                // Verify toggling pause/resume & deleting works cleanly.
                var targetId = vm.BudgetCards.First(c => c.Name == "Fibre Maison").BudgetId;
                vm.ToggleBudgetEnabled(targetId);
                Assert.Contains(vm.BudgetCards, c => c.BudgetId == targetId && c.IsDisabled);
                vm.DeleteBudget(targetId);
                Assert.Equal(2, vm.BudgetCards.Count);

                // Demo mode must never contaminate real budgets DB.
                vm.ToggleDemoMode();
                Assert.True(vm.IsDemoMode);
                Assert.False(vm.CanCreateRealBudget);
                Assert.All(vm.BudgetCards, c => Assert.True(c.IsDemo));
                vm.ToggleDemoMode();
                Assert.False(vm.IsDemoMode);
                Assert.Equal(2, vm.BudgetCards.Count);

                window.Close();
            }

            // Test Desktop Widget modes, honest states, multi-monitor recovery, and screenshots.
            var areas = new[]
            {
                new PixelRect(0, 0, 1920, 1040),
                new PixelRect(1920, 0, 1920, 1040)
            };
            var onSecond = DesktopWidgetWindow.SanitizeWidgetPlacement(
                new WindowPlacement(2000, 100, 256, 74, HasPosition: true), areas, 256, 74);
            Assert.True(onSecond.HasPosition);
            Assert.Equal(2000, onSecond.X);

            // Disconnected second monitor -> recovers safely onto primary screen!
            var recovered = DesktopWidgetWindow.SanitizeWidgetPlacement(
                new WindowPlacement(2600, 400, 256, 74, HasPosition: true), [areas[0]], 256, 74);
            Assert.InRange(recovered.X, areas[0].X, areas[0].Right);
            Assert.InRange(recovered.Y, areas[0].Y, areas[0].Bottom);

            using (var wvm = new WidgetViewModel(paths, settingsStore, monitor, settings, enableLivePolling: false))
            {
                var widget = new DesktopWidgetWindow { DataContext = wvm };
                widget.Show();

                // Honest stopped state initially.
                Assert.True(wvm.IsCollectorStopped);
                Assert.Equal("—", wvm.DownloadRateText);

                // Feed live sample sequence for realistic Compact & Graph captures.
                double[] dls = [1.4, 2.1, 3.8, 2.9, 5.2, 6.4, 4.9, 7.1, 8.3, 6.8, 5.4, 9.2, 7.6, 6.1, 8.8, 10.4, 9.1, 7.3];
                double[] uls = [0.4, 0.7, 0.9, 1.2, 0.8, 1.5, 1.1, 1.9, 2.2, 1.6, 1.3, 2.0, 1.7, 1.4, 2.4, 2.1, 1.8, 1.5];
                for (var i = 0; i < dls.Length; i++)
                {
                    wvm.ApplySample(dls[i] * 1024 * 1024, uls[i] * 1024 * 1024, available: true, collectorRunning: true);
                }

                // Compact Dark & Light
                ThemeService.ApplyTheme(AppThemeMode.Dark);
                ThemeService.ApplyPalette(AccentPaletteId.TurquoiseIndigo);
                SaveWindowPng(widget, Path.Combine(captureDir, "08-widget-compact-dark.png"));

                ThemeService.ApplyTheme(AppThemeMode.Light);
                ThemeService.ApplyPalette(AccentPaletteId.TurquoiseIndigo);
                SaveWindowPng(widget, Path.Combine(captureDir, "09-widget-compact-light.png"));

                // Switch live to Graph mode (without restart!)
                wvm.ToggleMode();
                Assert.True(wvm.IsGraphMode);
                widget.PrepareForClose();
                widget.Close();

                // Open a fresh window sized for Graph mode so headless framebuffer matches full 296x160 chart.
                var graphWidget = new DesktopWidgetWindow
                {
                    DataContext = wvm,
                    Width = DesktopWidgetWindow.GraphWidth,
                    Height = DesktopWidgetWindow.GraphHeight
                };
                graphWidget.Show();

                ThemeService.ApplyTheme(AppThemeMode.Dark);
                ThemeService.ApplyPalette(AccentPaletteId.TurquoiseIndigo);
                SaveWindowPng(graphWidget, Path.Combine(captureDir, "10-widget-graph-dark.png"));

                ThemeService.ApplyTheme(AppThemeMode.Light);
                ThemeService.ApplyPalette(AccentPaletteId.TurquoiseIndigo);
                SaveWindowPng(graphWidget, Path.Combine(captureDir, "11-widget-graph-light.png"));

                graphWidget.PrepareForClose();
                graphWidget.Close();
            }
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                try { Directory.Delete(tempDir, recursive: true); } catch (IOException) { }
            }
        }
    }

    private static void ScrollMainViewerToBottom(Window window)
    {
        var sv = FindDescendant<Avalonia.Controls.ScrollViewer>(window);
        if (sv is not null) sv.Offset = new Vector(0, 10_000);
    }

    private static T? FindDescendant<T>(Avalonia.Visual root) where T : Avalonia.Visual
    {
        foreach (var child in Avalonia.VisualTree.VisualExtensions.GetVisualChildren(root))
        {
            if (child is T match) return match;
            var nested = FindDescendant<T>(child);
            if (nested is not null) return nested;
        }
        return null;
    }

    private static void SaveWindowPng(Window window, string outputPath)
    {
        window.Measure(new Size(window.Width, window.Height));
        window.Arrange(new Rect(0, 0, window.Width, window.Height));
        window.UpdateLayout();

        var w = Math.Max(1, (int)Math.Round(window.Width));
        var h = Math.Max(1, (int)Math.Round(window.Height));
        using var bitmap = new RenderTargetBitmap(new PixelSize(w, h), new Vector(96, 96));
        bitmap.Render(window);
        bitmap.Save(outputPath, new PngBitmapEncoderOptions());
    }
}
