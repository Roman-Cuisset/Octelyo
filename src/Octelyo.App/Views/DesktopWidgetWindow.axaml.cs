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

    private readonly Avalonia.Threading.DispatcherTimer savePositionTimer;
    private bool hasPendingPositionSave;
    private int pendingSaveX;
    private int pendingSaveY;
    private bool allowClose;

    public DesktopWidgetWindow()
    {
        InitializeComponent();
        savePositionTimer = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        savePositionTimer.Tick += (_, _) => FlushPendingPositionSave();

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
            if (DataContext is WidgetViewModel && IsVisible)
            {
                pendingSaveX = Position.X;
                pendingSaveY = Position.Y;
                hasPendingPositionSave = true;
                savePositionTimer.Stop();
                savePositionTimer.Start();
            }
        };

        Closing += (_, e) =>
        {
            savePositionTimer.Stop();
            FlushPendingPositionSave();
            if (DataContext is WidgetViewModel vm)
            {
                if (!allowClose)
                {
                    vm.ModeChanged -= OnModeChanged;
                    vm.AlwaysOnTopChanged -= OnAlwaysOnTopChanged;
                }
            }
            _ = e;
        };
    }

    private void FlushPendingPositionSave()
    {
        savePositionTimer.Stop();
        if (!hasPendingPositionSave) return;
        hasPendingPositionSave = false;
        if (DataContext is WidgetViewModel vm)
        {
            vm.SavePosition(pendingSaveX, pendingSaveY);
        }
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
