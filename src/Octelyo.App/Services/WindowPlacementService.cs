using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using Octelyo.Abstractions;

namespace Octelyo.App.Services;

/// <summary>
/// Safe window bounds persistence and restoration across multi-monitor and DPI changes.
/// Guarantees that a restored window is always visible within an attached screen's working area.
/// </summary>
public static class WindowPlacementService
{
    public const double DefaultWidth = 1200;
    public const double DefaultHeight = 760;
    public const double MinWidth = 720;
    public const double MinHeight = 520;
    private const int MinVisiblePixels = 100;

    public static WindowPlacement SanitizeForScreens(
        WindowPlacement? saved,
        IReadOnlyList<PixelRect> workingAreas)
    {
        if (saved is null)
        {
            return new WindowPlacement(0, 0, DefaultWidth, DefaultHeight, IsMaximized: false, HasPosition: false);
        }

        var width = Math.Clamp(double.IsFinite(saved.Width) ? saved.Width : DefaultWidth, MinWidth, 3840);
        var height = Math.Clamp(double.IsFinite(saved.Height) ? saved.Height : DefaultHeight, MinHeight, 2160);

        if (!saved.HasPosition || workingAreas.Count == 0)
        {
            return new WindowPlacement(0, 0, width, height, saved.IsMaximized, HasPosition: false);
        }

        var savedRect = new PixelRect(saved.X, saved.Y, Math.Max((int)width, 200), Math.Max((int)height, 150));

        // Verify substantial overlap with at least one connected screen working area.
        foreach (var area in workingAreas)
        {
            var intersection = area.Intersect(savedRect);
            if (intersection.Width >= MinVisiblePixels && intersection.Height >= MinVisiblePixels)
            {
                var clampedX = Math.Clamp(saved.X, area.X, Math.Max(area.X, area.Right - MinVisiblePixels));
                var clampedY = Math.Clamp(saved.Y, area.Y, Math.Max(area.Y, area.Bottom - MinVisiblePixels));
                return new WindowPlacement(clampedX, clampedY, width, height, saved.IsMaximized, HasPosition: true);
            }
        }

        // Disconnected monitor or off-screen coordinate -> center safely on primary screen.
        return new WindowPlacement(0, 0, width, height, saved.IsMaximized, HasPosition: false);
    }

    public static void ApplyToWindow(Window window, WindowPlacement? saved)
    {
        var areas = window.Screens?.All
            .Select(s => s.WorkingArea)
            .ToList() ?? [];

        var safe = SanitizeForScreens(saved, areas);
        window.Width = safe.Width;
        window.Height = safe.Height;

        if (safe.HasPosition)
        {
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Position = new PixelPoint(safe.X, safe.Y);
        }
        else
        {
            window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }

        if (safe.IsMaximized)
        {
            window.WindowState = WindowState.Maximized;
        }
    }

    public static WindowPlacement CaptureFromWindow(Window window, WindowPlacement? previousNormal = null)
    {
        var isMax = window.WindowState == WindowState.Maximized;
        if (isMax && previousNormal is not null)
        {
            return previousNormal with { IsMaximized = true };
        }

        var w = window.Bounds.Width > 0 ? window.Bounds.Width : window.Width;
        var h = window.Bounds.Height > 0 ? window.Bounds.Height : window.Height;
        return new WindowPlacement(
            window.Position.X,
            window.Position.Y,
            Math.Max(MinWidth, w),
            Math.Max(MinHeight, h),
            IsMaximized: isMax,
            HasPosition: true);
    }
}
