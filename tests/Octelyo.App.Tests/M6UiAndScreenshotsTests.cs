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

public sealed class M6UiAndScreenshotsTests
{
    [AvaloniaFact]
    public static void M6SettingsDataBudgetsAppsAndMultilingualScreenshots()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"octelyo-m6-ui-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var paths = new OctelyoPlatformPaths(tempDir);
            var settingsStore = new OctelyoSettingsStore(paths.SettingsPath);
            var monitor = new OctetLedgerNetworkMonitor();
            var nowUtc = DateTimeOffset.UtcNow;
            const long gib = 1024L * 1024 * 1024;

            using (var trafficStore = new OctetLedgerTrafficHistoryStore(paths.DatabasePath))
            {
                trafficStore.CollectCurrent(() => [new("wifi-ref", "Wi-Fi", "Intel Wi-Fi", "Wireless80211", "Up", 866_000_000, 0, 0, nowUtc.AddHours(-3), true, InterfaceClassification.Physical)]);
                trafficStore.CollectCurrent(() => [new("wifi-ref", "Wi-Fi", "Intel Wi-Fi", "Wireless80211", "Up", 866_000_000, (long)(4.5 * gib), (long)(0.9 * gib), nowUtc.AddMinutes(-2), true, InterfaceClassification.Physical)]);
            }

            var settings = new AppSettings(
                LanguageCode: "fr-FR",
                ThemeMode: AppThemeMode.Dark,
                AccentPalette: AccentPaletteId.TurquoiseIndigo,
                OnboardingCompleted: true,
                CollectionConsentGranted: true,
                BudgetNotificationsEnabled: true);
            settingsStore.Update(_ => settings);

            L.Initialize("fr-FR");
            ThemeService.ApplyTheme(settings.ThemeMode);
            ThemeService.ApplyPalette(settings.AccentPalette);

            var captureDir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "artifacts", "m6-screenshots"));
            Directory.CreateDirectory(captureDir);

            using (var vm = new MainWindowViewModel(paths, settingsStore, monitor, settings, allowAutoOnboarding: false, enableLiveRuntime: false))
            {
                var window = new MainWindow { DataContext = vm, Width = 1280, Height = 920 };
                window.Show();

                // 1. Budgets UI polish: empty state hidden while creating first budget!
                vm.Navigate(AppSection.Budgets);
                Assert.True(vm.ShowBudgetsEmptyState);
                vm.OpenCreateBudgetForm();
                Assert.True(vm.IsBudgetFormOpen);
                Assert.False(vm.ShowBudgetsEmptyState); // Fixed in M6!
                SaveWindowPng(window, Path.Combine(captureDir, "01-budgets-create-no-empty-state.png"));

                vm.BudgetFormName = "Fibre Maison";
                vm.BudgetFormLimitText = "200";
                vm.SaveBudgetForm();
                vm.DismissToast();
                Assert.Single(vm.BudgetCards);

                // Delete confirmation banner.
                var id = vm.BudgetCards[0].BudgetId;
                vm.RequestDeleteBudget(id);
                Assert.True(vm.HasPendingDeleteBudget);
                SaveWindowPng(window, Path.Combine(captureDir, "02-budgets-delete-confirm.png"));
                vm.CancelDeleteBudget();
                Assert.False(vm.HasPendingDeleteBudget);

                // 2. Applications page polish (demo preview shows localized categories, wrapped hints, donut legend).
                vm.ToggleDemoMode();
                vm.Navigate(AppSection.Applications);
                SaveWindowPng(window, Path.Combine(captureDir, "03-applications-polished-fr.png"));
                vm.ToggleDemoMode();

                // 3. Settings -> General (15 languages selector, translated On/Off, no mission numbers).
                vm.Navigate(AppSection.Settings);
                vm.SelectSettingsCategory(SettingsCategory.General);
                Assert.Equal(15, vm.Languages.Count);
                Assert.DoesNotContain("M7", vm.SettingsAutoStartLabel, StringComparison.Ordinal);
                Assert.DoesNotContain("M7", vm.SettingsUpdatesLabel, StringComparison.Ordinal);
                SaveWindowPng(window, Path.Combine(captureDir, "04-settings-general-fr.png"));

                // 4. Settings -> Data (backups, restore, retention, selective delete, diagnostics).
                vm.SelectSettingsCategory(SettingsCategory.Data);
                var bkpSvc = new OctelyoBackupService(paths, settingsStore);
                var bkpRes = bkpSvc.CreateBackup(isAutomatic: false);
                Assert.True(bkpRes.Succeeded, bkpRes.Error);
                vm.RefreshDataSummaries();
                var diag = LocalDiagnosticsService.Build(paths, settings, null, null, PlatformNotificationServiceFactory.Create());
                vm.DiagnosticsPreviewText = LocalDiagnosticsService.ToReadablePreview(diag);
                Assert.True(vm.HasDiagnosticsPreview);
                vm.DismissToast();
                SaveWindowPng(window, Path.Combine(captureDir, "05-settings-data-backups-fr.png"));

                // Scroll to bottom of Settings -> Data for selective deletion confirmation screenshot.
                vm.RequestSelectiveDelete("budgets");
                Assert.True(vm.HasPendingDeleteConfirm);
                ScrollMainViewerToBottom(window);
                SaveWindowPng(window, Path.Combine(captureDir, "06-settings-data-delete-confirm-fr.png"));
                vm.CancelSelectiveDelete();

                // 5. Settings -> About (architecture + private repo note).
                vm.SelectSettingsCategory(SettingsCategory.About);
                SaveWindowPng(window, Path.Combine(captureDir, "07-settings-about-fr.png"));

                // 6. Representative languages (DE, RU, ZH-HANS, JA) on Home / Budgets / Settings.
                foreach (var code in new[] { "en-US", "de", "ru", "zh-Hans", "ja" })
                {
                    var lang = vm.Languages.First(l => l.Code == code);
                    vm.SelectedLanguage = lang;
                    vm.Navigate(AppSection.Settings);
                    vm.SelectSettingsCategory(SettingsCategory.General);
                    SaveWindowPng(window, Path.Combine(captureDir, $"08-lang-{code}-settings.png"));
                }

                // Restore French.
                vm.SelectedLanguage = vm.Languages.First(l => l.Code == "fr-FR");
                window.Close();
            }

            // 7. Localized Widget (FR & JA).
            using (var wvm = new WidgetViewModel(paths, settingsStore, monitor, settings, enableLivePolling: false))
            {
                var widget = new DesktopWidgetWindow { DataContext = wvm };
                widget.Show();
                L.SetLanguage("fr-FR", raiseEvent: false);
                wvm.ApplySample(4.2 * 1024 * 1024, 1.1 * 1024 * 1024, available: true, collectorRunning: true);
                SaveWindowPng(widget, Path.Combine(captureDir, "09-widget-compact-fr.png"));

                L.SetLanguage("ru", raiseEvent: false);
                wvm.ApplySample(4.2 * 1024 * 1024, 1.1 * 1024 * 1024, available: true, collectorRunning: true);
                SaveWindowPng(widget, Path.Combine(captureDir, "10-widget-compact-ru.png"));

                widget.PrepareForClose();
                widget.Close();
            }

            L.SetLanguage("en-US", raiseEvent: false);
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
        var sv = FindDescendant<ScrollViewer>(window);
        if (sv is not null) sv.Offset = new Vector(0, 10_000);
    }

    private static T? FindDescendant<T>(Visual root) where T : Visual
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
