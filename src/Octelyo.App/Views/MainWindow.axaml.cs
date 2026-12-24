using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using Octelyo.Abstractions;
using Octelyo.App.Services;
using Octelyo.App.ViewModels;

namespace Octelyo.App.Views;

public sealed partial class MainWindow : Window
{
    private WindowPlacement? lastNormalPlacement;

    public MainWindow()
    {
        InitializeComponent();

        Opened += (_, _) =>
        {
            if (DataContext is MainWindowViewModel vm)
            {
                vm.IsWindowMaximized = WindowState == WindowState.Maximized;
                vm.UpdateResponsiveLayout(Bounds.Width > 0 ? Bounds.Width : Width);
                lastNormalPlacement = WindowPlacementService.CaptureFromWindow(this);
            }
        };

        PropertyChanged += (_, e) =>
        {
            if (e.Property == WindowStateProperty && DataContext is MainWindowViewModel vm)
            {
                vm.IsWindowMaximized = WindowState == WindowState.Maximized;
                vm.SetWindowActive(WindowState != WindowState.Minimized);
            }
            else if (e.Property == BoundsProperty && DataContext is MainWindowViewModel vm2)
            {
                if (Bounds.Width > 0)
                {
                    vm2.UpdateResponsiveLayout(Bounds.Width);
                }
                if (WindowState == WindowState.Normal && Bounds.Width >= WindowPlacementService.MinWidth)
                {
                    lastNormalPlacement = WindowPlacementService.CaptureFromWindow(this);
                }
            }
        };

        PositionChanged += (_, _) =>
        {
            if (WindowState == WindowState.Normal)
            {
                lastNormalPlacement = WindowPlacementService.CaptureFromWindow(this);
            }
        };

        Closing += (_, _) =>
        {
            if (DataContext is MainWindowViewModel vm)
            {
                var captured = WindowPlacementService.CaptureFromWindow(this, lastNormalPlacement);
                vm.SaveWindowPlacement(captured);
                vm.Dispose(); // Leaves independent octelyo-collector running if authorized.
            }
        };

        KeyDown += (_, e) =>
        {
            if (e.Key == Key.F11)
            {
                ToggleFullscreen();
                e.Handled = true;
            }
            else if (e.Key == Key.Escape && WindowState == WindowState.FullScreen)
            {
                WindowState = WindowState.Normal;
                e.Handled = true;
            }
        };
    }

    private void OnTitleBarPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            if (e.ClickCount == 2)
            {
                ToggleMaximize();
            }
            else
            {
                BeginMoveDrag(e);
            }
        }
    }

    private void OnMinimizeClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e) =>
        WindowState = WindowState.Minimized;

    private void OnMaximizeClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e) =>
        ToggleMaximize();

    private void OnFullscreenClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e) =>
        ToggleFullscreen();

    private void OnCloseClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e) =>
        Close();

    private void ToggleMaximize()
    {
        WindowState = WindowState == WindowState.Maximized
            ? WindowState.Normal
            : WindowState.Maximized;
    }

    private void ToggleFullscreen()
    {
        WindowState = WindowState == WindowState.FullScreen
            ? WindowState.Normal
            : WindowState.FullScreen;
    }

    private async void OnExportCsvClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm || !vm.CanExportStats) return;
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = vm.StatsExportCsvLabel,
            SuggestedFileName = $"octelyo-stats-{DateTime.Now:yyyyMMdd-HHmm}.csv",
            DefaultExtension = "csv",
            ShowOverwritePrompt = true,
            FileTypeChoices = [new FilePickerFileType("CSV") { Patterns = ["*.csv"] }]
        });
        if (file?.TryGetLocalPath() is string localPath)
        {
            vm.ExportStatsCsv(localPath, allowOverwrite: true);
        }
    }

    private async void OnExportJsonClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm || !vm.CanExportStats) return;
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = vm.StatsExportJsonLabel,
            SuggestedFileName = $"octelyo-stats-{DateTime.Now:yyyyMMdd-HHmm}.json",
            DefaultExtension = "json",
            ShowOverwritePrompt = true,
            FileTypeChoices = [new FilePickerFileType("JSON") { Patterns = ["*.json"] }]
        });
        if (file?.TryGetLocalPath() is string localPath)
        {
            vm.ExportStatsJson(localPath, allowOverwrite: true);
        }
    }

    private async void OnExportAppsCsvClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm || !vm.CanExportApps) return;
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = vm.StatsExportCsvLabel,
            SuggestedFileName = $"octelyo-apps-{DateTime.Now:yyyyMMdd-HHmm}.csv",
            DefaultExtension = "csv",
            ShowOverwritePrompt = true,
            FileTypeChoices = [new FilePickerFileType("CSV") { Patterns = ["*.csv"] }]
        });
        if (file?.TryGetLocalPath() is string localPath)
        {
            vm.ExportAppsCsv(localPath, allowOverwrite: true);
        }
    }

    private async void OnExportAppsJsonClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm || !vm.CanExportApps) return;
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = vm.StatsExportJsonLabel,
            SuggestedFileName = $"octelyo-apps-{DateTime.Now:yyyyMMdd-HHmm}.json",
            DefaultExtension = "json",
            ShowOverwritePrompt = true,
            FileTypeChoices = [new FilePickerFileType("JSON") { Patterns = ["*.json"] }]
        });
        if (file?.TryGetLocalPath() is string localPath)
        {
            vm.ExportAppsJson(localPath, allowOverwrite: true);
        }
    }

    private async void OnPickImportFileClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = vm.SettingsDataImportPickButton,
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("SQLite Database") { Patterns = ["*.db", "*.sqlite", "*.sqlite3"] }]
        });
        if (files.Count > 0 && files[0].TryGetLocalPath() is string localPath)
        {
            vm.PreviewImportFile(localPath);
        }
    }

    private async void OnPickBackupDirClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = vm.SettingsDataAutoBackupDirLabel,
            AllowMultiple = false
        });
        if (folders.Count > 0 && folders[0].TryGetLocalPath() is string localPath)
        {
            vm.SetAutoBackupDirectory(localPath);
        }
    }

    private async void OnPickRestoreBackupClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = vm.SettingsDataRestorePickButton,
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("Octelyo Backup ZIP") { Patterns = ["*.zip"] }]
        });
        if (files.Count > 0 && files[0].TryGetLocalPath() is string localPath)
        {
            vm.PreviewRestoreBackup(localPath);
        }
    }

    private async void OnExportBudgetsCsvClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = vm.SettingsDataExportBudgetsCsv,
            SuggestedFileName = $"octelyo-budgets-{DateTime.Now:yyyyMMdd-HHmm}.csv",
            DefaultExtension = "csv",
            ShowOverwritePrompt = true,
            FileTypeChoices = [new FilePickerFileType("CSV") { Patterns = ["*.csv"] }]
        });
        if (file?.TryGetLocalPath() is string localPath)
        {
            vm.ExportBudgetsCsv(localPath, allowOverwrite: true);
        }
    }

    private async void OnExportBudgetsJsonClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = vm.SettingsDataExportBudgetsJson,
            SuggestedFileName = $"octelyo-budgets-{DateTime.Now:yyyyMMdd-HHmm}.json",
            DefaultExtension = "json",
            ShowOverwritePrompt = true,
            FileTypeChoices = [new FilePickerFileType("JSON") { Patterns = ["*.json"] }]
        });
        if (file?.TryGetLocalPath() is string localPath)
        {
            vm.ExportBudgetsJson(localPath, allowOverwrite: true);
        }
    }

    private async void OnExportDiagnosticsClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = vm.SettingsDataDiagnosticsExportButton,
            SuggestedFileName = $"octelyo-diagnostics-{DateTime.Now:yyyyMMdd-HHmm}.json",
            DefaultExtension = "json",
            ShowOverwritePrompt = true,
            FileTypeChoices = [new FilePickerFileType("JSON") { Patterns = ["*.json"] }]
        });
        if (file?.TryGetLocalPath() is string localPath)
        {
            vm.ExportDiagnosticsJson(localPath);
        }
    }
}
