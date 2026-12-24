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

public sealed class M4ApplicationsUiTests
{
    private static readonly string[] EdgeCandidates =
    [
        @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe",
        @"C:\Program Files\Microsoft\Edge\Application\msedge.exe"
    ];

    [AvaloniaFact]
    public static void ApplicationsPageExportsHidingStatesAndGeneratesM4Screenshots()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"octelyo-m4-ui-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var paths = new OctelyoPlatformPaths(tempDir);
            var settingsStore = new OctelyoSettingsStore(paths.SettingsPath);
            var monitor = new OctetLedgerNetworkMonitor();
            var nowUtc = DateTimeOffset.UtcNow;

            // Populate isolated physical traffic DB for global reference comparison.
            var realIfaces = monitor.ReadInterfaces(includeFilterDuplicates: false);
            var primary = monitor.SelectPrimary(realIfaces);
            var ifaceId = primary?.Id ?? "wifi-ref";
            var ifaceName = primary?.Name ?? "Wi-Fi";
            var ifaceDesc = primary?.Description ?? "Wi-Fi Adapter";
            var ifaceType = primary?.Type ?? "Wireless80211";
            using (var globalStore = new OctetLedgerTrafficHistoryStore(paths.DatabasePath))
            {
                globalStore.CollectCurrent(() => [new(ifaceId, ifaceName, ifaceDesc, ifaceType, "Up", 866_000_000, 0, 0, nowUtc.AddHours(-4), true, InterfaceClassification.Physical)]);
                globalStore.CollectCurrent(() => [new(ifaceId, ifaceName, ifaceDesc, ifaceType, "Up", 866_000_000, 1_850_000_000, 310_000_000, nowUtc.AddMinutes(-2), true, InterfaceClassification.Physical)]);
            }

            // First: verify honest DISABLED state before any app DB exists.
            var disabledSettings = new AppSettings(
                LanguageCode: "fr-FR",
                ThemeMode: AppThemeMode.Dark,
                AccentPalette: AccentPaletteId.TurquoiseIndigo,
                OnboardingCompleted: true,
                CollectionConsentGranted: true,
                PerAppMonitoringEnabled: false);

            L.Initialize("fr-FR");
            ThemeService.ApplyTheme(disabledSettings.ThemeMode);
            ThemeService.ApplyPalette(disabledSettings.AccentPalette);

            var captureDir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "artifacts", "m4-screenshots"));
            Directory.CreateDirectory(captureDir);

            using (var vmDisabled = new MainWindowViewModel(paths, settingsStore, monitor, disabledSettings, allowAutoOnboarding: false, enableLiveRuntime: false))
            {
                var winDisabled = new MainWindow { DataContext = vmDisabled, Width = 1280, Height = 820 };
                winDisabled.Show();
                vmDisabled.Navigate(AppSection.Applications);
                Assert.Equal(AppMonitoringState.Disabled, vmDisabled.CurrentAppMonitoringState);
                Assert.True(vmDisabled.ShowAppsEmptyState);
                Assert.False(vmDisabled.CanExportApps);
                SaveWindowPng(winDisabled, Path.Combine(captureDir, "06-applications-disabled.png"), 1280, 820);
                winDisabled.Close();
            }

            // Populate an isolated octelyo-apps.db test fixture using real local executables (for genuine local icon extraction).
            var edgePath = EdgeCandidates.FirstOrDefault(File.Exists);
            var explorerPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
            var pwshPath = Environment.ProcessPath;
            var svchostPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "svchost.exe");

            using (var appStore = new AppTrafficHistoryStore(paths.AppsDatabasePath))
            {
                var agg = new AppTrafficAggregator();
                var appBrowser = new AppIdentityInfo(
                    ProcessIdentityResolver.ComputeStableAppKey(edgePath, null, "msedge.exe"),
                    "Microsoft Edge", "msedge.exe", edgePath, "Microsoft Corporation", "Browser");
                var appDev = new AppIdentityInfo(
                    ProcessIdentityResolver.ComputeStableAppKey(pwshPath, null, "dotnet.exe"),
                    "Octelyo Test Host", Path.GetFileName(pwshPath ?? "dotnet.exe"), pwshPath, "Microsoft Corporation", "Dev");
                var appShell = new AppIdentityInfo(
                    ProcessIdentityResolver.ComputeStableAppKey(explorerPath, null, "explorer.exe"),
                    "Windows Explorer", "explorer.exe", explorerPath, "Microsoft Corporation", "System", IsSystemProcess: true);
                var appSvc = new AppIdentityInfo(
                    ProcessIdentityResolver.ComputeStableAppKey(svchostPath, null, "svchost.exe"),
                    "Host Process for Windows Services", "svchost.exe", svchostPath, "Microsoft Corporation", "System", IsSystemProcess: true);
                var appVpn = new AppIdentityInfo(
                    "app:tailscale-vpn", "Tailscale", "tailscaled.exe", null, "Tailscale Inc.", "VPN", IsVpnProcess: true);

                // Ensure fixture timestamps always fall inside local Today (avoid crossing midnight).
                var localTodayStart = new DateTimeOffset(DateTime.Now.Date, TimeZoneInfo.Local.GetUtcOffset(DateTime.Now.Date)).ToUniversalTime();
                var spanMinutes = Math.Max(30, (int)(nowUtc - localTodayStart).TotalMinutes - 5);
                var slots = new[] { 0.15, 0.35, 0.55, 0.72, 0.88, 0.96 };

                for (var i = 0; i < slots.Length; i++)
                {
                    var ts = localTodayStart.AddMinutes(Math.Min(spanMinutes, Math.Max(1, (int)(spanMinutes * slots[i]))));
                    agg.Record(appBrowser, 145_000_000 + i * 22_000_000L, isSend: false, isUdp: false, ts);
                    agg.Record(appBrowser, 18_000_000 + i * 3_500_000L, isSend: true, isUdp: false, ts);
                    agg.Record(appBrowser, 48_000_000 + i * 6_000_000L, isSend: false, isUdp: true, ts);
                    agg.Record(appDev, 36_000_000 + i * 9_000_000L, isSend: false, isUdp: false, ts);
                    agg.Record(appDev, 9_500_000 + i * 1_800_000L, isSend: true, isUdp: false, ts);
                    agg.Record(appShell, 6_200_000 + i * 900_000L, isSend: false, isUdp: false, ts);
                    agg.Record(appSvc, 14_000_000 + i * 2_000_000L, isSend: false, isUdp: true, ts);
                    agg.Record(appSvc, 2_100_000, isSend: true, isUdp: true, ts);
                    agg.Record(appVpn, 62_000_000 + i * 7_000_000L, isSend: true, isUdp: true, ts);
                }

                // Include one partial interval + unidentified bytes for honest partial screenshot.
                var partialTs = localTodayStart.AddMinutes(Math.Max(2, spanMinutes - 1));
                agg.Record(ProcessIdentityResolver.UnidentifiedIdentity, 4_250_000, isSend: false, isUdp: false, partialTs);
                agg.RecordLossDelta(eventsLostDelta: 12, buffersLostDelta: 1, partialTs, "etw_events_lost");

                appStore.SaveBatch(agg.Drain(nowUtc));
            }

            var enabledSettings = disabledSettings with { PerAppMonitoringEnabled = true };
            settingsStore.Update(_ => enabledSettings);
            using var vm = new MainWindowViewModel(paths, settingsStore, monitor, enabledSettings, allowAutoOnboarding: false, enableLiveRuntime: false);
            var window = new MainWindow { DataContext = vm, Width = 1280, Height = 1040 };
            window.Show();

            // Verify partial data detection, VPN separation, Home top apps, exports, and hide without altering total.
            vm.Navigate(AppSection.Applications);
            Assert.False(vm.IsDemoMode);
            Assert.False(vm.ShowAppsEmptyState);
            Assert.True(vm.CanExportApps);
            Assert.True(vm.HasAppVpnTraffic);
            Assert.True(vm.HasAppUnidentifiedTraffic);
            // Non-elevated hosts honestly report InsufficientPrivileges for live capture; elevated hosts show Partial.
            Assert.True(vm.CurrentAppMonitoringState is AppMonitoringState.Partial or AppMonitoringState.InsufficientPrivileges,
                $"Unexpected state: {vm.CurrentAppMonitoringState}");
            Assert.NotEmpty(vm.TopAppsPreview);

            var totalBeforeHide = vm.AppAttributedTotalText;
            var csvPath = Path.Combine(tempDir, "apps.csv");
            var jsonPath = Path.Combine(tempDir, "apps.json");
            Assert.True(vm.ExportAppsCsv(csvPath));
            Assert.True(vm.ExportAppsJson(jsonPath));
            Assert.True(File.Exists(csvPath));
            Assert.True(File.Exists(jsonPath));

            // Dismiss export toast before capturing clean screenshots.
            vm.DismissToast();

            // 1. Dark applications screenshot (shows real privilege/partial banner + icons + VPN separate KPI!)
            SaveWindowPng(window, Path.Combine(captureDir, "07-applications-partial-data.png"), 1280, 1040);
            SaveWindowPng(window, Path.Combine(captureDir, "01-applications-real-dark.png"), 1280, 1040);

            // 2. Selected app details screenshot (scroll to bottom so full table + donut + protocols + history are visible).
            vm.SelectedAppRow = vm.FilteredApps.First();
            ScrollMainViewerToBottom(window);
            SaveWindowPng(window, Path.Combine(captureDir, "03-application-details.png"), 1280, 1040);
            ScrollMainViewerToTop(window);

            // 3. Verify hiding preserves total attributed consumption.
            var firstId = vm.SelectedAppRow.AppId;
            vm.ToggleHideSelectedApp();
            Assert.Equal(totalBeforeHide, vm.AppAttributedTotalText);
            Assert.DoesNotContain(vm.FilteredApps, a => a.AppId == firstId);
            vm.ShowHiddenApps = true;
            Assert.Contains(vm.FilteredApps, a => a.AppId == firstId && a.IsHidden);
            vm.SelectedAppRow = vm.FilteredApps.First(a => a.AppId == firstId);
            vm.ToggleHideSelectedApp();
            vm.ShowHiddenApps = false;
            vm.SelectedAppRow = vm.FilteredApps.First();

            // 4. Light theme screenshot.
            vm.SelectTheme(AppThemeMode.Light);
            SaveWindowPng(window, Path.Combine(captureDir, "02-applications-real-light.png"), 1280, 1040);
            vm.SelectTheme(AppThemeMode.Dark);

            // 5. Home top applications card screenshot.
            vm.Navigate(AppSection.Home);
            SaveWindowPng(window, Path.Combine(captureDir, "04-home-top-applications.png"), 1280, 860);

            // 6. Settings -> Collection -> Per-app monitoring screenshot.
            vm.Navigate(AppSection.Settings);
            vm.SelectSettingsCategory(SettingsCategory.Collection);
            SaveWindowPng(window, Path.Combine(captureDir, "05-settings-application-monitoring.png"), 1280, 860);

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

    private static void ScrollMainViewerToBottom(MainWindow window)
    {
        var sv = FindDescendant<Avalonia.Controls.ScrollViewer>(window);
        if (sv is not null) sv.Offset = new Vector(0, 10_000);
    }

    private static void ScrollMainViewerToTop(MainWindow window)
    {
        var sv = FindDescendant<Avalonia.Controls.ScrollViewer>(window);
        if (sv is not null) sv.Offset = new Vector(0, 0);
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

    private static void SaveWindowPng(MainWindow window, string outputPath, int width = 1280, int height = 820)
    {
        // Notice headless TopLevel creates its backing surface once; re-render only within its width/height.
        window.Measure(new Size(window.Width, window.Height));
        window.Arrange(new Rect(0, 0, window.Width, window.Height));
        window.UpdateLayout();

        var w = (int)Math.Round(window.Width);
        var h = (int)Math.Round(window.Height);
        var pixelSize = new PixelSize(w, h);
        using var bitmap = new RenderTargetBitmap(pixelSize, new Vector(96, 96));
        bitmap.Render(window);
        bitmap.Save(outputPath, new PngBitmapEncoderOptions());
    }
}
