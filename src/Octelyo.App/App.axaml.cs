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

public sealed partial class App : Application, IDisposable
{
    private DesktopShellCoordinator? coordinator;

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

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var widgetOnly = desktop.Args?.Any(a => string.Equals(a, "--widget", StringComparison.OrdinalIgnoreCase)) == true;
            coordinator = new DesktopShellCoordinator(desktop, paths, settingsStore, monitor);
            ActualThemeVariantChanged += (_, _) => coordinator?.OnSystemThemeChanged();
            desktop.Exit += (_, _) => coordinator?.Dispose();
            coordinator.Start(settings, widgetOnly);
            if (widgetOnly)
            {
                // Reclaim transient startup allocations promptly in lightweight widget-only mode.
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Optimized, blocking: false);
            }
        }

        base.OnFrameworkInitializationCompleted();
    }

    public void Dispose()
    {
        coordinator?.Dispose();
        coordinator = null;
    }
}
