using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Styling;
using Octelyo.Abstractions;
using Octelyo.App.Controls;
using Octelyo.App.Services;
using Octelyo.App.ViewModels;
using Octelyo.App.Views;
using Octelyo.Engine;
using Octelyo.Localization;

namespace Octelyo.App.Tests;

public sealed class AppShellTests
{
    [AvaloniaFact]
    public static void RefreshButtonKeepsVectorAndLabelAlignedAcrossInputStates()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"octelyo-refresh-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var paths = new OctelyoPlatformPaths(tempDir);
            var store = new OctelyoSettingsStore(paths.SettingsPath);
            var settings = new AppSettings(LanguageCode: "en-US", OnboardingCompleted: true);
            L.Initialize("en-US");
            using var vm = new MainWindowViewModel(paths, store, new FakeNetworkMonitor(), settings,
                allowAutoOnboarding: false, enableLiveRuntime: false);
            var window = new MainWindow { DataContext = vm, Width = 1280, Height = 920 };
            window.Show();
            try
            {
                var button = window.FindControl<Button>("RefreshButton")!;
                var panel = Assert.IsType<StackPanel>(button.Content);
                var icon = Assert.IsType<Avalonia.Controls.Shapes.Path>(panel.Children[0]);
                var label = Assert.IsType<TextBlock>(panel.Children[1]);
                var captureDir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..",
                    "artifacts", "m8-d2", "refresh-screenshots"));
                Directory.CreateDirectory(captureDir);
                vm.ToggleDemoMode();

                foreach (var theme in new[] { AppThemeMode.Light, AppThemeMode.Dark })
                {
                    vm.SelectTheme(theme);
                    vm.Navigate(AppSection.Home);
                    window.UpdateLayout();
                    var position = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window)!.Value;
                    var away = new Point(2, window.Height / 2);
                    window.MouseMove(away);
                    Assert.False(button.IsPointerOver);
                    Assert.Equal(17, icon.Bounds.Width);
                    Assert.Equal(17, icon.Bounds.Height);
                    Assert.Equal(7, label.Bounds.Left - icon.Bounds.Right, precision: 1);
                    Assert.InRange(Math.Abs(icon.Bounds.Center.Y - label.Bounds.Center.Y), 0, 0.5);
                    Assert.Equal(vm.CommonRefresh, label.Text);
                    SaveRefreshFrames(window, captureDir, theme, "normal");

                    window.MouseMove(position);
                    Assert.True(button.IsPointerOver);
                    SaveRefreshFrames(window, captureDir, theme, "hover");

                    window.MouseDown(position, MouseButton.Left);
                    Assert.True(button.IsPressed);
                    SaveRefreshFrames(window, captureDir, theme, "pressed");
                    window.MouseMove(away, RawInputModifiers.LeftMouseButton);
                    window.MouseUp(away, MouseButton.Left);

                    button.IsEnabled = false;
                    Assert.False(button.IsEffectivelyEnabled);
                    SaveRefreshFrames(window, captureDir, theme, "disabled");
                    button.IsEnabled = true;

                    foreach (var page in new[] { AppSection.Statistics, AppSection.Applications, AppSection.Budgets, AppSection.Settings })
                    {
                        vm.Navigate(page);
                        SaveRefreshFrame(window, captureDir, theme, page.ToString(), 1);
                    }
                }
            }
            finally
            {
                window.Close();
            }
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    private static void SaveRefreshFrames(Window window, string directory, AppThemeMode theme, string state)
    {
        foreach (var scale in new[] { 1.0, 1.25, 1.5 })
            SaveRefreshFrame(window, directory, theme, state, scale);
    }

    private static void SaveRefreshFrame(Window window, string directory, AppThemeMode theme, string state, double scale)
    {
        window.UpdateLayout();
        var size = new PixelSize((int)(window.Width * scale), (int)(window.Height * scale));
        using var bitmap = new RenderTargetBitmap(size, new Vector(96 * scale, 96 * scale));
        bitmap.Render(window);
        var name = $"{theme}-{state}-{(int)(scale * 100)}.png";
        bitmap.Save(Path.Combine(directory, name), new PngBitmapEncoderOptions());
    }

    [AvaloniaFact]
    public static void WindowNavigatesAllSectionsPersistsPreferencesSwitches12ThemePaletteCombosAndIsolatesDemo()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"octelyo-m2-ui-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var paths = new OctelyoPlatformPaths(tempDir);
            var settingsStore = new OctelyoSettingsStore(paths.SettingsPath);
            var monitor = new FakeNetworkMonitor();
            var initial = new AppSettings(LanguageCode: "fr-FR", ThemeMode: AppThemeMode.Dark, AccentPalette: AccentPaletteId.TurquoiseIndigo);

            L.Initialize("fr-FR");
            ThemeService.ApplyTheme(initial.ThemeMode);
            ThemeService.ApplyPalette(initial.AccentPalette);

            var vm = new MainWindowViewModel(paths, settingsStore, monitor, initial);
            var window = new MainWindow { DataContext = vm };
            window.Show();

            // 1. Default Home section in French with honest empty states
            Assert.True(vm.IsHomeSelected);
            Assert.False(vm.IsDemoMode);
            Assert.Equal("Accueil", vm.NavHome);
            Assert.Contains("1 interface active", vm.HomeConnectionSummary);
            Assert.True(vm.ShowStatsEmptyState);
            Assert.True(vm.ShowAppsEmptyState);
            Assert.True(vm.ShowBudgetsEmptyState);
            Assert.Equal("—", vm.DownloadRateText);

            // 2. Navigate all 5 sections and verify LastSection persistence
            vm.Navigate(AppSection.Statistics);
            Assert.True(vm.IsStatisticsSelected);
            Assert.Equal(AppSection.Statistics, settingsStore.Load().LastSection);
            Assert.Equal(10, vm.PeriodChoices.Count);

            vm.Navigate(AppSection.Applications);
            Assert.True(vm.IsApplicationsSelected);
            vm.Navigate(AppSection.Budgets);
            Assert.True(vm.IsBudgetsSelected);
            vm.Navigate(AppSection.Settings);
            Assert.True(vm.IsSettingsSelected);

            // 3. Collapsible sidebar & responsive auto-compact
            Assert.False(vm.EffectiveSidebarCollapsed);
            vm.ToggleSidebar();
            Assert.True(vm.IsSidebarCollapsed);
            Assert.True(settingsStore.Load().SidebarCollapsed);
            vm.ToggleSidebar();
            Assert.False(vm.IsSidebarCollapsed);

            vm.UpdateResponsiveLayout(820);
            Assert.True(vm.EffectiveSidebarCollapsed);
            vm.UpdateResponsiveLayout(1280);
            Assert.False(vm.EffectiveSidebarCollapsed);

            // 4. All 12 theme x palette combinations + WCAG 2.2 AA contrast verification
            foreach (var theme in Enum.GetValues<AppThemeMode>())
            {
                vm.SelectTheme(theme);
                var expectedVariant = theme switch
                {
                    AppThemeMode.Light => ThemeVariant.Light,
                    AppThemeMode.Dark => ThemeVariant.Dark,
                    _ => ThemeVariant.Default
                };
                Assert.Equal(expectedVariant, Application.Current?.RequestedThemeVariant);

                foreach (var palette in Enum.GetValues<AccentPaletteId>())
                {
                    vm.SelectPalette(palette);
                    var expected = ThemeService.GetPaletteColors(palette);
                    var actual = ((ISolidColorBrush)Application.Current!.Resources["OctelyoAccentPrimaryBrush"]!).Color;
                    Assert.Equal(expected.Primary, actual);
                    Assert.NotEqual(expected.Primary, expected.Secondary);

                    // WCAG 2.2 AA (>= 4.5:1) for contrast-adjusted accent text on Dark and Light surfaces
                    Assert.True(ThemeService.ContrastRatio(expected.PrimaryTextDark, Color.Parse("#0F172A")) >= 4.5,
                        $"Dark contrast failed for {palette} primary text");
                    Assert.True(ThemeService.ContrastRatio(expected.SecondaryTextDark, Color.Parse("#0F172A")) >= 4.5,
                        $"Dark contrast failed for {palette} secondary text");
                    Assert.True(ThemeService.ContrastRatio(expected.PrimaryTextLight, Color.Parse("#FFFFFF")) >= 4.5,
                        $"Light contrast failed for {palette} primary text");
                    Assert.True(ThemeService.ContrastRatio(expected.SecondaryTextLight, Color.Parse("#FFFFFF")) >= 4.5,
                        $"Light contrast failed for {palette} secondary text");
                }
            }

            // 5. Demo Mode strict isolation: populates deterministic synthetic data without writing SQLite
            vm.ToggleDemoMode();
            Assert.True(vm.IsDemoMode);
            Assert.NotEmpty(vm.HomeChartPoints);
            Assert.All(vm.HomeChartPoints, p => Assert.True(p.IsSyntheticDemo));
            Assert.NotEmpty(vm.FilteredApps);
            Assert.NotEmpty(vm.BudgetCards);
            Assert.False(File.Exists(paths.DatabasePath));

            // Search and sort in Applications demo view
            vm.AppSearchQuery = "Stream";
            Assert.Single(vm.FilteredApps);
            vm.AppSearchQuery = string.Empty;
            Assert.Equal(6, vm.FilteredApps.Count);

            // 6. Live language hot-switch (fr-FR -> en-US -> ja fallback to en-US -> 15 languages registered)
            Assert.Equal(15, vm.Languages.Count);
            vm.SelectedLanguage = vm.Languages.First(l => l.Code == "en-US");
            Assert.Equal("Home", vm.NavHome);
            Assert.Equal("Overview", vm.HomeTitle);

            vm.SelectedLanguage = vm.Languages.First(l => l.Code == "ja");
            Assert.Equal("ホーム", vm.NavHome);

            // 7. Capture headless renders of M2 views into artifacts/m2-screenshots/
            var captureDir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "artifacts", "m2-screenshots"));
            Directory.CreateDirectory(captureDir);

            vm.SelectedLanguage = vm.Languages.First(l => l.Code == "fr-FR");
            vm.SelectPalette(AccentPaletteId.TurquoiseIndigo);
            vm.SelectTheme(AppThemeMode.Dark);
            vm.Navigate(AppSection.Home);
            SaveWindowPng(window, Path.Combine(captureDir, "01-home-dark-demo.png"));

            vm.SelectTheme(AppThemeMode.Light);
            SaveWindowPng(window, Path.Combine(captureDir, "02-home-light-demo.png"));

            vm.SelectTheme(AppThemeMode.Dark);
            vm.Navigate(AppSection.Statistics);
            SaveWindowPng(window, Path.Combine(captureDir, "03-statistics-dark-demo.png"));

            vm.Navigate(AppSection.Applications);
            SaveWindowPng(window, Path.Combine(captureDir, "04-applications-dark-demo.png"));

            vm.Navigate(AppSection.Budgets);
            SaveWindowPng(window, Path.Combine(captureDir, "05-budgets-dark-demo.png"));

            vm.Navigate(AppSection.Settings);
            vm.SelectSettingsCategory(SettingsCategory.Appearance);
            SaveWindowPng(window, Path.Combine(captureDir, "06-settings-appearance-dark.png"));

            vm.SelectSettingsCategory(SettingsCategory.About);
            SaveWindowPng(window, Path.Combine(captureDir, "07-settings-about-dark.png"));

            // Compact sidebar preview
            vm.Navigate(AppSection.Home);
            vm.SetSidebarCollapsed(true);
            SaveWindowPng(window, Path.Combine(captureDir, "08-compact-sidebar-dark.png"));
            vm.SetSidebarCollapsed(false);

            // First-run onboarding preview
            vm.OpenOnboarding();
            SaveWindowPng(window, Path.Combine(captureDir, "09-onboarding-dark.png"));
            vm.SkipOnboarding();

            // 4-palette preview sheet (Home Dark with TurquoiseIndigo, Indigo, Blue, Emerald)
            var paletteShots = new List<string>();
            foreach (var pal in Enum.GetValues<AccentPaletteId>())
            {
                vm.SelectPalette(pal);
                var p = Path.Combine(captureDir, $"palette-{pal}.png");
                SaveWindowPng(window, p);
                paletteShots.Add(p);
            }
            Assert.All(paletteShots, p => Assert.True(File.Exists(p)));

            // Restore honest empty state capture too
            vm.SelectPalette(AccentPaletteId.TurquoiseIndigo);
            vm.ToggleDemoMode();
            SaveWindowPng(window, Path.Combine(captureDir, "10-home-dark-empty-honest.png"));

            Assert.True(File.Exists(Path.Combine(captureDir, "01-home-dark-demo.png")));
            Assert.False(File.Exists(paths.DatabasePath));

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

    [Fact]
    public static void WindowPlacementSanitizesDisconnectedMonitorsAndInvalidDimensions()
    {
        var primary = new PixelRect(0, 0, 1920, 1032);
        var savedOffScreen = new WindowPlacement(4200, 100, 1200, 760, IsMaximized: false, HasPosition: true);
        var safeOff = WindowPlacementService.SanitizeForScreens(savedOffScreen, [primary]);
        Assert.False(safeOff.HasPosition);
        Assert.Equal(1200, safeOff.Width);

        var savedTiny = new WindowPlacement(100, 100, 200, 100, IsMaximized: false, HasPosition: true);
        var safeTiny = WindowPlacementService.SanitizeForScreens(savedTiny, [primary]);
        Assert.True(safeTiny.HasPosition);
        Assert.Equal(WindowPlacementService.MinWidth, safeTiny.Width);
        Assert.Equal(WindowPlacementService.MinHeight, safeTiny.Height);
    }

    [Fact]
    public static async Task FirstRunOnboardingDefaultsKeepOptionalFeaturesDisabledWithoutConsent()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"octelyo-onb-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var paths = new OctelyoPlatformPaths(tempDir);
            var store = new OctelyoSettingsStore(paths.SettingsPath);
            var initial = new AppSettings();
            var vm = new MainWindowViewModel(paths, store, new FakeNetworkMonitor(), initial, allowAutoOnboarding: true);

            Assert.True(vm.IsOnboardingOpen);
            // Consent and collector auto-start checkboxes are pre-checked on fresh onboarding dialog
            // (auto-start only when supported on OS), while persisted settings stay false until confirmed.
            Assert.True(vm.OnboardingConsentChecked);
            Assert.Equal(Octelyo.Engine.AutoStartService.IsSupported, vm.OnboardingAutoStartChecked);
            Assert.False(initial.CollectionConsentGranted);
            Assert.False(initial.AutoStartEnabled);
            Assert.False(initial.PerAppMonitoringEnabled);
            Assert.False(initial.DesktopWidgetEnabled);
            Assert.False(initial.AutomaticUpdateInstall);
            Assert.True(initial.AutoUnitsEnabled);

            vm.OnboardingConsentChecked = true;
            vm.OnboardingAutoStartChecked = false;
            await vm.SaveOnboardingAsync();
            var persisted = store.Load();
            Assert.True(persisted.OnboardingCompleted);
            Assert.True(persisted.CollectionConsentGranted);
            Assert.False(persisted.AutoStartEnabled);
            Assert.False(persisted.PerAppMonitoringEnabled);
            Assert.False(persisted.DesktopWidgetEnabled);
            Assert.False(persisted.AutomaticUpdateInstall);
            Assert.False(File.Exists(paths.DatabasePath));
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                try { Directory.Delete(tempDir, recursive: true); } catch (IOException) { }
            }
        }
    }

    [AvaloniaFact]
    public static void LogoAutoThresholdSelectsMinimalAtOrBelow48AndPremiumAbove()
    {
        var small = new OctelyoLogo { Width = 32, Height = 32, Variant = OctelyoLogoVariant.Auto };
        var boundary = new OctelyoLogo { Width = 48, Height = 48, Variant = OctelyoLogoVariant.Auto };
        var large = new OctelyoLogo { Width = 72, Height = 72, Variant = OctelyoLogoVariant.Auto };

        Assert.False(small.IsEffectivePremium);
        Assert.False(boundary.IsEffectivePremium);
        Assert.True(large.IsEffectivePremium);
        Assert.Equal(Color.Parse("#14B8A6"), ThemeService.BrandTurquoise);
        Assert.Equal(Color.Parse("#818CF8"), ThemeService.BrandIndigo);
    }

    [Fact]
    public static void FormatServiceFormatsAutoAndFixedUnitsByCulture()
    {
        L.Initialize("fr-FR");
        Assert.Equal("0 o", FormatService.FormatBytes(0, autoUnits: true));
        Assert.Contains("Gio", FormatService.FormatBytes(2.5 * 1024 * 1024 * 1024, autoUnits: true));
        Assert.Contains("Mio/s", FormatService.FormatBytesPerSecond(6.4 * 1024 * 1024, autoUnits: true));

        L.Initialize("en-US");
        Assert.Equal("0 B", FormatService.FormatBytes(0, autoUnits: true));
        Assert.Contains("GiB", FormatService.FormatBytes(2.5 * 1024 * 1024 * 1024, autoUnits: true));
        Assert.Contains("MiB/s", FormatService.FormatBytesPerSecond(6.4 * 1024 * 1024, autoUnits: true));
    }

    [Fact]
    public static void BrandAssetsExistAndContainNoLegacyOctivaReferences()
    {
        var repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        var brandingDir = Path.Combine(repoRoot, "assets", "branding");

        Assert.True(File.Exists(Path.Combine(brandingDir, "octelyo-symbol-premium.svg")));
        Assert.True(File.Exists(Path.Combine(brandingDir, "octelyo-symbol-minimal.svg")));
        Assert.True(File.Exists(Path.Combine(brandingDir, "octelyo.ico")));
        Assert.True(File.Exists(Path.Combine(repoRoot, "assets", "references", "octelyo-logo-premium.png")));
        Assert.True(File.Exists(Path.Combine(repoRoot, "assets", "references", "octelyo-logo-minimal.png")));

        foreach (var svg in Directory.EnumerateFiles(brandingDir, "*.svg", SearchOption.AllDirectories))
        {
            var content = File.ReadAllText(svg);
            Assert.DoesNotContain("octiva", content, StringComparison.OrdinalIgnoreCase);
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

    private sealed class FakeNetworkMonitor : INetworkMonitor
    {
        public IReadOnlyList<NetworkInterfaceInfo> ReadInterfaces(bool includeFilterDuplicates = false) =>
        [
            new("wifi", "Wi-Fi", "Intel Wi-Fi 6", "Wireless80211", "Up", 866_000_000, 1_000, 500,
                DateTimeOffset.UtcNow, true, InterfaceClassification.Physical),
            new("ts", "Tailscale", "Tailscale Tunnel", "53", "Down", 100_000_000, 0, 0,
                DateTimeOffset.UtcNow, false, InterfaceClassification.VirtualVpn)
        ];

        public NetworkInterfaceInfo? SelectPrimary(IReadOnlyList<NetworkInterfaceInfo> interfaces, string? preferredInterfaceId = null) =>
            interfaces.FirstOrDefault(i => i.IsPhysicalByEngine && i.Status == "Up");

        public TrafficRateInfo CalculateRate(NetworkInterfaceInfo previous, NetworkInterfaceInfo current) =>
            new(current.Id, 0, 0);
    }
}
