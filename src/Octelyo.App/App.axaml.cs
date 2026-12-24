using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Octelyo.Abstractions;
using Octelyo.App.Services;
using Octelyo.App.ViewModels;
using Octelyo.App.Views;
using Octelyo.Engine;
using Octelyo.Localization;

namespace Octelyo.App;

public sealed partial class App : Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        var paths = new OctelyoPlatformPaths();
        var settingsStore = new OctelyoSettingsStore(paths.SettingsPath);
        var monitor = new OctetLedgerNetworkMonitor();

        AppSettings settings;
        try
        {
            settings = settingsStore.Load();
        }
        catch (InvalidDataException)
        {
            settings = new AppSettings();
        }

        L.Initialize(settings.LanguageCode, settings.RegionalFormatCode);
        ThemeService.ApplyTheme(settings.ThemeMode, this);
        ThemeService.ApplyPalette(settings.AccentPalette, this);

        var viewModel = new MainWindowViewModel(paths, settingsStore, monitor, settings);

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.MainWindow = new MainWindow { DataContext = viewModel };
        }

        base.OnFrameworkInitializationCompleted();
    }
}
