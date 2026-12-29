using Avalonia.Controls;
using Avalonia.Interactivity;

namespace Octelyo.App.Views;

public sealed partial class StatisticsView : UserControl
{
    public StatisticsView()
    {
        InitializeComponent();
    }

    private void OnExportCsvClick(object? sender, RoutedEventArgs e) => (TopLevel.GetTopLevel(this) as MainWindow)?.OnExportCsvClick(sender, e);
    private void OnExportJsonClick(object? sender, RoutedEventArgs e) => (TopLevel.GetTopLevel(this) as MainWindow)?.OnExportJsonClick(sender, e);
}
