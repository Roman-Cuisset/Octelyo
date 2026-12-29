using Avalonia.Controls;
using Avalonia.Interactivity;

namespace Octelyo.App.Views;

public sealed partial class ApplicationsView : UserControl
{
    public ApplicationsView()
    {
        InitializeComponent();
    }

    private void OnExportAppsCsvClick(object? sender, RoutedEventArgs e) => (TopLevel.GetTopLevel(this) as MainWindow)?.OnExportAppsCsvClick(sender, e);
    private void OnExportAppsJsonClick(object? sender, RoutedEventArgs e) => (TopLevel.GetTopLevel(this) as MainWindow)?.OnExportAppsJsonClick(sender, e);
}
