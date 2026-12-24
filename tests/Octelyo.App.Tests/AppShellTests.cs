using Avalonia;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Octelyo.Abstractions;
using Octelyo.App.Services;
using Octelyo.App.ViewModels;
using Octelyo.App.Views;
using Octelyo.Engine;
using Octelyo.Localization;

namespace Octelyo.App.Tests;

public sealed class AppShellTests
{
    [AvaloniaFact]
    public static void WindowStartsNavigatesAllFiveSectionsSwitchesThemesPalettesAndLanguages()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"octelyo-ui-{Guid.NewGuid():N}");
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

            // 1. Default Home section in French
            Assert.True(vm.IsHomeSelected);
            Assert.Equal("Accueil", vm.NavHome);
            Assert.Equal("1 interface active détectée", vm.HomeCardAdaptersSummary);

            // 2. Navigate all 5 sections
            vm.Navigate(AppSection.Statistics);
            Assert.True(vm.IsStatisticsSelected);
            vm.Navigate(AppSection.Applications);
            Assert.True(vm.IsApplicationsSelected);
            vm.Navigate(AppSection.Budgets);
            Assert.True(vm.IsBudgetsSelected);
            vm.Navigate(AppSection.Settings);
            Assert.True(vm.IsSettingsSelected);

            // 3. Theme switching
            vm.SelectTheme(AppThemeMode.Light);
            Assert.Equal(ThemeVariant.Light, Application.Current?.RequestedThemeVariant);
            vm.SelectTheme(AppThemeMode.Dark);
            Assert.Equal(ThemeVariant.Dark, Application.Current?.RequestedThemeVariant);
            vm.SelectTheme(AppThemeMode.System);
            Assert.Equal(ThemeVariant.Default, Application.Current?.RequestedThemeVariant);

            // 4. All 4 independent accent palettes
            foreach (var palette in Enum.GetValues<AccentPaletteId>())
            {
                vm.SelectPalette(palette);
                var expected = ThemeService.GetPaletteColors(palette).Primary;
                var actual = ((ISolidColorBrush)Application.Current!.Resources["OctelyoAccentPrimaryBrush"]!).Color;
                Assert.Equal(expected, actual);
            }

            // 5. Live language hot-switch (fr-FR -> en-US -> ja fallback to en-US)
            vm.SelectedLanguage = vm.Languages.First(l => l.Code == "en-US");
            Assert.Equal("Home", vm.NavHome);
            Assert.Equal("1 active interface detected", vm.HomeCardAdaptersSummary);

            vm.SelectedLanguage = vm.Languages.First(l => l.Code == "ja");
            Assert.Equal("Home", vm.NavHome); // English fallback

            // 6. Render real PNG captures (Dark Home, Light Home, Dark Settings)
            var captureDir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "artifacts", "qualification"));
            Directory.CreateDirectory(captureDir);

            vm.SelectedLanguage = vm.Languages.First(l => l.Code == "fr-FR");
            vm.SelectPalette(AccentPaletteId.TurquoiseIndigo);
            vm.SelectTheme(AppThemeMode.Dark);
            vm.Navigate(AppSection.Home);
            SaveWindowPng(window, Path.Combine(captureDir, "home-dark-fr.png"));

            vm.SelectTheme(AppThemeMode.Light);
            SaveWindowPng(window, Path.Combine(captureDir, "home-light-fr.png"));

            vm.SelectTheme(AppThemeMode.Dark);
            vm.Navigate(AppSection.Settings);
            SaveWindowPng(window, Path.Combine(captureDir, "settings-dark-fr.png"));

            Assert.True(File.Exists(Path.Combine(captureDir, "home-dark-fr.png")));
            Assert.True(File.Exists(Path.Combine(captureDir, "home-light-fr.png")));
            Assert.True(File.Exists(Path.Combine(captureDir, "settings-dark-fr.png")));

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
        window.Measure(new Size(1120, 720));
        window.Arrange(new Rect(0, 0, 1120, 720));
        window.UpdateLayout();

        var pixelSize = new PixelSize(1120, 720);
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
