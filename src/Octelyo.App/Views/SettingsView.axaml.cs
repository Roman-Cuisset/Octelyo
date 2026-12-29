using Avalonia.Controls;
using Avalonia.Interactivity;

namespace Octelyo.App.Views;

public sealed partial class SettingsView : UserControl
{
    public SettingsView()
    {
        InitializeComponent();
    }

    private void OnPickImportFileClick(object? sender, RoutedEventArgs e) => (TopLevel.GetTopLevel(this) as MainWindow)?.OnPickImportFileClick(sender, e);
    private void OnPickBackupDirClick(object? sender, RoutedEventArgs e) => (TopLevel.GetTopLevel(this) as MainWindow)?.OnPickBackupDirClick(sender, e);
    private void OnPickRestoreBackupClick(object? sender, RoutedEventArgs e) => (TopLevel.GetTopLevel(this) as MainWindow)?.OnPickRestoreBackupClick(sender, e);
    private void OnExportBudgetsCsvClick(object? sender, RoutedEventArgs e) => (TopLevel.GetTopLevel(this) as MainWindow)?.OnExportBudgetsCsvClick(sender, e);
    private void OnExportBudgetsJsonClick(object? sender, RoutedEventArgs e) => (TopLevel.GetTopLevel(this) as MainWindow)?.OnExportBudgetsJsonClick(sender, e);
    private void OnExportDiagnosticsClick(object? sender, RoutedEventArgs e) => (TopLevel.GetTopLevel(this) as MainWindow)?.OnExportDiagnosticsClick(sender, e);
}
