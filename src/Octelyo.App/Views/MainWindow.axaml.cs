using Avalonia.Controls;
using Avalonia.Input;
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
}
