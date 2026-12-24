using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Octelyo.Abstractions;
using Octelyo.App.ViewModels;
using Octelyo.App.Views;
using Octelyo.Localization;

namespace Octelyo.App.Services;

/// <summary>
/// Coordinates independent lifetimes of <see cref="MainWindow"/> and <see cref="DesktopWidgetWindow"/>.
/// Guarantees that closing the main window while the widget is enabled actually disposes and frees
/// the main window &amp; ViewModel rather than keeping the full UI in memory.
/// </summary>
public sealed class DesktopShellCoordinator : IDisposable
{
    private readonly IClassicDesktopStyleApplicationLifetime desktop;
    private readonly IPlatformPaths paths;
    private readonly ISettingsStore settingsStore;
    private readonly INetworkMonitor networkMonitor;

    private MainWindow? mainWindow;
    private MainWindowViewModel? mainViewModel;
    private DesktopWidgetWindow? widgetWindow;
    private WidgetViewModel? widgetViewModel;
    private bool isExiting;

    public DesktopShellCoordinator(
        IClassicDesktopStyleApplicationLifetime desktop,
        IPlatformPaths paths,
        ISettingsStore settingsStore,
        INetworkMonitor networkMonitor)
    {
        this.desktop = desktop;
        this.paths = paths;
        this.settingsStore = settingsStore;
        this.networkMonitor = networkMonitor;
        desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
    }

    public bool HasMainWindow => mainWindow is not null;
    public bool HasWidgetWindow => widgetWindow is not null;

    public void Start(AppSettings settings, bool widgetOnly)
    {
        if (widgetOnly)
        {
            ShowWidget(settings);
            return;
        }

        ShowMainWindow(settings);
        if (settings.DesktopWidgetEnabled)
        {
            ShowWidget(settings);
        }
    }

    public void ShowMainWindow(AppSettings? settingsOverride = null)
    {
        if (mainWindow is not null)
        {
            if (mainWindow.WindowState == WindowState.Minimized)
                mainWindow.WindowState = WindowState.Normal;
            mainWindow.Activate();
            return;
        }

        var settings = settingsOverride ?? SafeLoadSettings();
        L.Initialize(settings.LanguageCode, settings.RegionalFormatCode);
        ThemeService.ApplyTheme(settings.ThemeMode);
        ThemeService.ApplyPalette(settings.AccentPalette);

        var vm = new MainWindowViewModel(
            paths,
            settingsStore,
            networkMonitor,
            settings,
            allowAutoOnboarding: true,
            enableLiveRuntime: true);

        vm.WidgetSettingsChanged += OnWidgetSettingsChanged;
        vm.ResetWidgetPositionRequested += OnResetWidgetPositionRequested;

        var win = new MainWindow { DataContext = vm };
        WindowPlacementService.ApplyToWindow(win, settings.MainWindowPlacement);
        win.Closed += (_, _) =>
        {
            vm.WidgetSettingsChanged -= OnWidgetSettingsChanged;
            vm.ResetWidgetPositionRequested -= OnResetWidgetPositionRequested;
            if (ReferenceEquals(mainWindow, win))
            {
                mainWindow = null;
                mainViewModel = null;
                desktop.MainWindow = null;
            }
            vm.Dispose();
            if (!isExiting && widgetWindow is null)
            {
                ExitProcess();
            }
            else if (!isExiting)
            {
                // Release main window UI buffers promptly when only the widget remains active.
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Optimized, blocking: false);
            }
        };

        mainViewModel = vm;
        mainWindow = win;
        desktop.MainWindow = win;
        win.Show();
    }

    public void ShowWidget(AppSettings? settingsOverride = null)
    {
        var settings = settingsOverride ?? SafeLoadSettings();
        if (widgetWindow is not null)
        {
            widgetViewModel?.ApplySettings(settings);
            widgetWindow.Show();
            return;
        }

        var wvm = new WidgetViewModel(
            paths,
            settingsStore,
            networkMonitor,
            settings,
            openMainRequested: () => ShowMainWindow(),
            closeWidgetRequested: () => CloseWidgetAndUpdateSetting());

        var wwin = new DesktopWidgetWindow { DataContext = wvm };
        wwin.Closed += (_, _) =>
        {
            if (ReferenceEquals(widgetWindow, wwin))
            {
                widgetWindow = null;
                widgetViewModel = null;
            }
            wvm.Dispose();
            if (!isExiting && mainWindow is null)
            {
                ExitProcess();
            }
        };

        widgetViewModel = wvm;
        widgetWindow = wwin;
        wwin.Show();
        wwin.ApplySavedPosition(settings.WidgetPlacement);
    }

    public void HideOrCloseWidget()
    {
        if (widgetWindow is null) return;
        widgetWindow.PrepareForClose();
        widgetWindow.Close();
    }

    public void OnSystemThemeChanged()
    {
        mainViewModel?.OnSystemThemeChanged();
        widgetViewModel?.ApplySettings(SafeLoadSettings());
    }

    private void CloseWidgetAndUpdateSetting()
    {
        // Closing only the widget disables it so it won't unexpectedly pop back up,
        // without stopping the independent collector or closing the main window.
        try
        {
            var updated = settingsStore.Update(s => s with { DesktopWidgetEnabled = false });
            mainViewModel?.SyncWidgetEnabledFromExternal(false, updated);
        }
        catch (IOException) { }
        HideOrCloseWidget();
    }

    private void OnWidgetSettingsChanged(AppSettings updated)
    {
        if (updated.DesktopWidgetEnabled)
        {
            ShowWidget(updated);
        }
        else
        {
            HideOrCloseWidget();
        }
    }

    private void OnResetWidgetPositionRequested()
    {
        if (widgetWindow is null) return;
        var updated = SafeLoadSettings();
        widgetWindow.ApplySavedPosition((updated.WidgetPlacement ?? new WidgetPlacement()) with { HasPosition = false });
    }

    private void ExitProcess()
    {
        if (isExiting) return;
        isExiting = true;
        desktop.Shutdown();
    }

    private AppSettings SafeLoadSettings()
    {
        try { return settingsStore.Load(); }
        catch (InvalidDataException) { return new AppSettings(); }
    }

    public void Dispose()
    {
        isExiting = true;
        mainViewModel?.Dispose();
        widgetViewModel?.Dispose();
    }
}
