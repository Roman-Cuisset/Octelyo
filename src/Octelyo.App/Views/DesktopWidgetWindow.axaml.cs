using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Octelyo.Abstractions;
using Octelyo.App.Services;
using Octelyo.App.ViewModels;

namespace Octelyo.App.Views;

public sealed partial class DesktopWidgetWindow : Window
{
    public const double CompactWidth = 256;
    public const double CompactHeight = 74;
    public const double GraphWidth = 296;
    public const double GraphHeight = 160;

    private bool allowClose;

    public DesktopWidgetWindow()
    {
        InitializeComponent();

        Opened += (_, _) =>
        {
            if (DataContext is WidgetViewModel vm)
            {
                ApplyModeDimensions(vm.Mode);
                Topmost = vm.AlwaysOnTop;
                vm.ModeChanged += OnModeChanged;
                vm.AlwaysOnTopChanged += OnAlwaysOnTopChanged;
            }
        };

        PositionChanged += (_, _) =>
        {
            if (DataContext is WidgetViewModel vm && IsVisible)
            {
                vm.SavePosition(Position.X, Position.Y);
            }
        };

        Closing += (_, e) =>
        {
            if (DataContext is WidgetViewModel vm)
            {
                vm.SavePosition(Position.X, Position.Y);
                if (!allowClose)
                {
                    vm.ModeChanged -= OnModeChanged;
                    vm.AlwaysOnTopChanged -= OnAlwaysOnTopChanged;
                }
            }
            _ = e;
        };
    }

    public void PrepareForClose() => allowClose = true;

    public void ApplySavedPosition(WidgetPlacement? saved)
    {
        var areas = Screens?.All.Select(s => s.WorkingArea).ToList() ?? [];
        var size = DataContext is WidgetViewModel vm && vm.IsGraphMode
            ? (GraphWidth, GraphHeight)
            : (CompactWidth, CompactHeight);
        ApplyModeDimensions(saved?.Mode ?? WidgetDisplayMode.Compact);

        var candidate = saved is { HasPosition: true }
            ? new WindowPlacement(saved.X, saved.Y, size.Item1, size.Item2, HasPosition: true)
            : null;
        var safe = SanitizeWidgetPlacement(candidate, areas, size.Item1, size.Item2);

        WindowStartupLocation = WindowStartupLocation.Manual;
        Position = new PixelPoint(safe.X, safe.Y);
    }

    public static WindowPlacement SanitizeWidgetPlacement(
        WindowPlacement? saved,
        IReadOnlyList<PixelRect> workingAreas,
        double width,
        double height)
    {
        if (workingAreas.Count == 0)
        {
            return new WindowPlacement(40, 40, width, height, HasPosition: false);
        }

        if (saved is { HasPosition: true })
        {
            var rect = new PixelRect(saved.X, saved.Y, Math.Max((int)width, 120), Math.Max((int)height, 60));
            foreach (var area in workingAreas)
            {
                var hit = area.Intersect(rect);
                if (hit.Width >= 60 && hit.Height >= 40)
                {
                    var clampedX = Math.Clamp(saved.X, area.X, Math.Max(area.X, area.Right - (int)width));
                    var clampedY = Math.Clamp(saved.Y, area.Y, Math.Max(area.Y, area.Bottom - (int)height));
                    return new WindowPlacement(clampedX, clampedY, width, height, HasPosition: true);
                }
            }
        }

        // Safe default corner on primary working area (bottom-right above taskbar).
        var primary = workingAreas[0];
        var defaultX = Math.Max(primary.X + 16, primary.Right - (int)width - 24);
        var defaultY = Math.Max(primary.Y + 16, primary.Bottom - (int)height - 24);
        return new WindowPlacement(defaultX, defaultY, width, height, HasPosition: false);
    }

    private void OnModeChanged(WidgetDisplayMode mode) => ApplyModeDimensions(mode);

    private void OnAlwaysOnTopChanged(bool topmost) => Topmost = topmost;

    private void ApplyModeDimensions(WidgetDisplayMode mode)
    {
        if (mode == WidgetDisplayMode.Graph)
        {
            Width = GraphWidth;
            Height = GraphHeight;
        }
        else
        {
            Width = CompactWidth;
            Height = CompactHeight;
        }
    }

    private void OnWidgetPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            if (e.Source is Control c && FindAncestorButton(c) is not null)
            {
                return;
            }
            BeginMoveDrag(e);
        }
    }

    private static Button? FindAncestorButton(Control? start)
    {
        var cur = start;
        while (cur is not null)
        {
            if (cur is Button b) return b;
            cur = cur.Parent as Control;
        }
        return null;
    }
}
