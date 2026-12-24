using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Octelyo.Abstractions;
using Octelyo.App.Services;
using Octelyo.Localization;

namespace Octelyo.App.Controls;

/// <summary>
/// Lightweight, zero-dependency native Avalonia traffic chart control.
/// Supports Area, Line, and Bar modes, Download/Upload/Total filtering,
/// interactive hover crosshair + regional tooltip, and mouse-wheel zoom (double-click to reset).
/// Theme- and palette-aware via DynamicResource brush resolution.
/// </summary>
public sealed class TrafficChartControl : Control
{
    public static readonly StyledProperty<IReadOnlyList<TrafficChartPoint>?> PointsProperty =
        AvaloniaProperty.Register<TrafficChartControl, IReadOnlyList<TrafficChartPoint>?>(nameof(Points));

    public static readonly StyledProperty<ChartStyleMode> StyleModeProperty =
        AvaloniaProperty.Register<TrafficChartControl, ChartStyleMode>(nameof(StyleMode), ChartStyleMode.Area);

    public static readonly StyledProperty<TrafficDirectionFilter> DirectionFilterProperty =
        AvaloniaProperty.Register<TrafficChartControl, TrafficDirectionFilter>(nameof(DirectionFilter), TrafficDirectionFilter.Total);

    public static readonly StyledProperty<bool> AutoUnitsProperty =
        AvaloniaProperty.Register<TrafficChartControl, bool>(nameof(AutoUnits), true);

    public static readonly StyledProperty<string> EmptyMessageProperty =
        AvaloniaProperty.Register<TrafficChartControl, string>(nameof(EmptyMessage), string.Empty);

    public static readonly StyledProperty<Color> DownloadColorProperty =
        AvaloniaProperty.Register<TrafficChartControl, Color>(nameof(DownloadColor), Color.Parse("#14B8A6"));

    public static readonly StyledProperty<Color> UploadColorProperty =
        AvaloniaProperty.Register<TrafficChartControl, Color>(nameof(UploadColor), Color.Parse("#818CF8"));

    public static readonly StyledProperty<int> PaletteVersionProperty =
        AvaloniaProperty.Register<TrafficChartControl, int>(nameof(PaletteVersion), 0);

    private int? hoveredIndex;
    private int zoomStart;
    private int zoomLength;

    static TrafficChartControl()
    {
        AffectsRender<TrafficChartControl>(
            PointsProperty, StyleModeProperty, DirectionFilterProperty,
            AutoUnitsProperty, EmptyMessageProperty, DownloadColorProperty,
            UploadColorProperty, PaletteVersionProperty);
    }

    public TrafficChartControl()
    {
        ClipToBounds = true;
    }

    public IReadOnlyList<TrafficChartPoint>? Points
    {
        get => GetValue(PointsProperty);
        set => SetValue(PointsProperty, value);
    }

    public ChartStyleMode StyleMode
    {
        get => GetValue(StyleModeProperty);
        set => SetValue(StyleModeProperty, value);
    }

    public TrafficDirectionFilter DirectionFilter
    {
        get => GetValue(DirectionFilterProperty);
        set => SetValue(DirectionFilterProperty, value);
    }

    public bool AutoUnits
    {
        get => GetValue(AutoUnitsProperty);
        set => SetValue(AutoUnitsProperty, value);
    }

    public string EmptyMessage
    {
        get => GetValue(EmptyMessageProperty);
        set => SetValue(EmptyMessageProperty, value);
    }

    public Color DownloadColor
    {
        get => GetValue(DownloadColorProperty);
        set => SetValue(DownloadColorProperty, value);
    }

    public Color UploadColor
    {
        get => GetValue(UploadColorProperty);
        set => SetValue(UploadColorProperty, value);
    }

    public int PaletteVersion
    {
        get => GetValue(PaletteVersionProperty);
        set => SetValue(PaletteVersionProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == PointsProperty)
        {
            zoomStart = 0;
            zoomLength = 0;
            hoveredIndex = null;
        }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var slice = GetVisibleSlice();
        if (slice.Count == 0) return;

        var plot = GetPlotRect();
        var pos = e.GetPosition(this);
        if (!plot.Contains(pos))
        {
            if (hoveredIndex is not null)
            {
                hoveredIndex = null;
                InvalidateVisual();
            }
            return;
        }

        var rel = Math.Clamp((pos.X - plot.Left) / Math.Max(1, plot.Width), 0, 1);
        var idx = slice.Count == 1 ? 0 : (int)Math.Round(rel * (slice.Count - 1));
        if (hoveredIndex != idx)
        {
            hoveredIndex = idx;
            InvalidateVisual();
        }
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        if (hoveredIndex is not null)
        {
            hoveredIndex = null;
            InvalidateVisual();
        }
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        var all = Points;
        if (all is null || all.Count < 6) return;

        var curLen = zoomLength > 0 ? Math.Min(zoomLength, all.Count) : all.Count;
        var delta = e.Delta.Y > 0 ? -Math.Max(2, curLen / 5) : Math.Max(2, curLen / 5);
        var newLen = Math.Clamp(curLen + delta, Math.Min(4, all.Count), all.Count);
        if (newLen == all.Count)
        {
            zoomStart = 0;
            zoomLength = 0;
        }
        else
        {
            var center = zoomStart + curLen / 2;
            zoomStart = Math.Clamp(center - newLen / 2, 0, all.Count - newLen);
            zoomLength = newLen;
        }
        hoveredIndex = null;
        e.Handled = true;
        InvalidateVisual();
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (e.ClickCount >= 2 && (zoomLength > 0 || zoomStart > 0))
        {
            zoomStart = 0;
            zoomLength = 0;
            InvalidateVisual();
        }
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        var w = Bounds.Width;
        var h = Bounds.Height;
        if (w < 60 || h < 60) return;

        var textMuted = ResolveBrush("OctelyoTextMutedBrush", Color.Parse("#7D91AB"));
        var textPrimary = ResolveBrush("OctelyoTextPrimaryBrush", Color.Parse("#F8FAFC"));
        var gridBrush = ResolveBrush("OctelyoGridLineBrush", Color.Parse("#202F49"));
        var tooltipBg = ResolveBrush("OctelyoTooltipBgBrush", Color.Parse("#0B1221"));
        var borderBrush = ResolveBrush("OctelyoBorderBrush", Color.Parse("#26344E"));
        var dlColor = ResolveColor("OctelyoAccentPrimaryColor", DownloadColor);
        var ulColor = ResolveColor("OctelyoAccentSecondaryColor", UploadColor);

        var slice = GetVisibleSlice();
        var plot = GetPlotRect();

        // Draw subtle horizontal reference gridlines
        const int gridSteps = 4;
        var gridPen = new Pen(gridBrush, 1);
        for (var i = 0; i <= gridSteps; i++)
        {
            var y = plot.Top + plot.Height * i / gridSteps;
            context.DrawLine(gridPen, new Point(plot.Left, y), new Point(plot.Right, y));
        }

        if (slice.Count == 0)
        {
            if (!string.IsNullOrWhiteSpace(EmptyMessage))
            {
                var maxW = Math.Max(80, plot.Width - 24);
                var emptyText = new FormattedText(
                    EmptyMessage,
                    CultureInfo.CurrentUICulture,
                    FlowDirection.LeftToRight,
                    new Typeface(FontFamily.Default, weight: FontWeight.Medium),
                    12.5,
                    textMuted)
                {
                    MaxTextWidth = maxW,
                    TextAlignment = TextAlignment.Center
                };
                context.DrawText(emptyText, new Point(
                    plot.Left + (plot.Width - emptyText.Width) / 2.0,
                    plot.Top + (plot.Height - emptyText.Height) / 2.0));
            }
            return;
        }

        var maxValue = Math.Max(1024.0, slice.Max(p => DirectionFilter switch
        {
            TrafficDirectionFilter.Download => p.DownloadBytes,
            TrafficDirectionFilter.Upload => p.UploadBytes,
            _ => Math.Max(p.DownloadBytes, p.UploadBytes)
        }) * 1.16);

        // Y-axis labels
        for (var i = 0; i <= gridSteps; i++)
        {
            var value = maxValue * (gridSteps - i) / gridSteps;
            var y = plot.Top + plot.Height * i / gridSteps;
            var label = FormatService.FormatBytes(value, AutoUnits);
            var ft = MakeText(label, 10.5, textMuted);
            context.DrawText(ft, new Point(Math.Max(0, plot.Left - ft.Width - 8), y - ft.Height / 2.0));
        }

        // X-axis labels (evenly distributed to prevent crowding)
        var maxLabels = Math.Max(2, (int)(plot.Width / 72));
        var labelStep = Math.Max(1, (int)Math.Ceiling(slice.Count / (double)maxLabels));
        for (var i = 0; i < slice.Count; i += labelStep)
        {
            var x = GetX(plot, i, slice.Count);
            var ft = MakeText(slice[i].Label, 10.5, textMuted);
            context.DrawText(ft, new Point(Math.Clamp(x - ft.Width / 2.0, plot.Left, Math.Max(plot.Left, plot.Right - ft.Width)), plot.Bottom + 7));
        }

        // Draw series
        var showDl = DirectionFilter is TrafficDirectionFilter.Total or TrafficDirectionFilter.Download;
        var showUl = DirectionFilter is TrafficDirectionFilter.Total or TrafficDirectionFilter.Upload;

        if (StyleMode == ChartStyleMode.Bar)
        {
            DrawBars(context, plot, slice, maxValue, dlColor, ulColor, showDl, showUl);
        }
        else
        {
            var filled = StyleMode == ChartStyleMode.Area;
            if (showUl)
                DrawLineSeries(context, plot, slice, maxValue, p => p.UploadBytes, ulColor, filled, dashed: showDl);
            if (showDl)
                DrawLineSeries(context, plot, slice, maxValue, p => p.DownloadBytes, dlColor, filled, dashed: false);
        }

        // Interactive crosshair & floating tooltip
        if (hoveredIndex is >= 0 && hoveredIndex.Value < slice.Count)
        {
            var idx = hoveredIndex.Value;
            var pt = slice[idx];
            var hx = GetX(plot, idx, slice.Count);

            context.DrawLine(new Pen(borderBrush, 1, new DashStyle([4, 3], 0)), new Point(hx, plot.Top), new Point(hx, plot.Bottom));

            if (showDl)
            {
                var hy = GetY(plot, pt.DownloadBytes, maxValue);
                context.DrawEllipse(new SolidColorBrush(dlColor), new Pen(tooltipBg, 2), new Point(hx, hy), 4.5, 4.5);
            }
            if (showUl)
            {
                var hy = GetY(plot, pt.UploadBytes, maxValue);
                context.DrawEllipse(new SolidColorBrush(ulColor), new Pen(tooltipBg, 2), new Point(hx, hy), 4.5, 4.5);
            }

            DrawTooltip(context, plot, hx, pt, tooltipBg, borderBrush, textPrimary, dlColor, ulColor);
        }
    }

    private static void DrawLineSeries(
        DrawingContext context,
        Rect plot,
        IReadOnlyList<TrafficChartPoint> slice,
        double maxValue,
        Func<TrafficChartPoint, double> selector,
        Color color,
        bool filled,
        bool dashed)
    {
        if (slice.Count == 0) return;

        var lineGeo = new StreamGeometry();
        var fillGeo = filled ? new StreamGeometry() : null;

        using (var lc = lineGeo.Open())
        using (var fc = fillGeo?.Open())
        {
            var p0 = new Point(GetX(plot, 0, slice.Count), GetY(plot, selector(slice[0]), maxValue));
            lc.BeginFigure(p0, isFilled: false);
            fc?.BeginFigure(new Point(p0.X, plot.Bottom), isFilled: true);
            fc?.LineTo(p0);

            for (var i = 1; i < slice.Count; i++)
            {
                var pt = new Point(GetX(plot, i, slice.Count), GetY(plot, selector(slice[i]), maxValue));
                lc.LineTo(pt);
                fc?.LineTo(pt);
            }

            lc.EndFigure(isClosed: false);
            if (fc is not null)
            {
                fc.LineTo(new Point(GetX(plot, slice.Count - 1, slice.Count), plot.Bottom));
                fc.EndFigure(isClosed: true);
            }
        }

        if (fillGeo is not null)
        {
            var fillBrush = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
                GradientStops =
                [
                    new GradientStop(Color.FromArgb(72, color.R, color.G, color.B), 0.0),
                    new GradientStop(Color.FromArgb(8, color.R, color.G, color.B), 1.0)
                ]
            };
            context.DrawGeometry(fillBrush, null, fillGeo);
        }

        var pen = new Pen(
            new SolidColorBrush(color),
            2.1,
            dashStyle: dashed ? new DashStyle([5, 3], 0) : null,
            lineCap: PenLineCap.Round,
            lineJoin: PenLineJoin.Round);
        context.DrawGeometry(null, pen, lineGeo);
    }

    private static void DrawBars(
        DrawingContext context,
        Rect plot,
        IReadOnlyList<TrafficChartPoint> slice,
        double maxValue,
        Color dlColor,
        Color ulColor,
        bool showDl,
        bool showUl)
    {
        var slotW = plot.Width / Math.Max(1, slice.Count);
        var groupW = Math.Max(3, slotW * 0.68);
        var dlBrush = new SolidColorBrush(dlColor);
        var ulBrush = new SolidColorBrush(ulColor);
        var dual = showDl && showUl;
        var barW = dual ? Math.Max(2, (groupW - 2) / 2.0) : groupW;

        for (var i = 0; i < slice.Count; i++)
        {
            var cx = plot.Left + slotW * i + slotW / 2.0;
            var left = cx - groupW / 2.0;

            if (showDl)
            {
                var y = GetY(plot, slice[i].DownloadBytes, maxValue);
                var rect = new Rect(left, y, barW, Math.Max(1, plot.Bottom - y));
                context.DrawRectangle(dlBrush, null, rect, 2.5, 2.5);
            }
            if (showUl)
            {
                var y = GetY(plot, slice[i].UploadBytes, maxValue);
                var x = dual ? left + barW + 2 : left;
                var rect = new Rect(x, y, barW, Math.Max(1, plot.Bottom - y));
                context.DrawRectangle(ulBrush, null, rect, 2.5, 2.5);
            }
        }
    }

    private void DrawTooltip(
        DrawingContext context,
        Rect plot,
        double hx,
        TrafficChartPoint point,
        IBrush bgBrush,
        IBrush borderBrush,
        IBrush textBrush,
        Color dlColor,
        Color ulColor)
    {
        var header = MakeText(point.Label, 11, Brushes.White, FontWeight.SemiBold);
        var dlLine = MakeText($"↓ {L.Get("Metric.Download")}: {FormatService.FormatBytes(point.DownloadBytes, AutoUnits)}", 11, new SolidColorBrush(dlColor));
        var ulLine = MakeText($"↑ {L.Get("Metric.Upload")}: {FormatService.FormatBytes(point.UploadBytes, AutoUnits)}", 11, new SolidColorBrush(ulColor));

        var tipW = Math.Max(header.Width, Math.Max(dlLine.Width, ulLine.Width)) + 20;
        var tipH = header.Height + dlLine.Height + ulLine.Height + 18;
        var tx = hx + 12 + tipW > plot.Right ? Math.Max(plot.Left, hx - tipW - 12) : hx + 12;
        var ty = plot.Top + 6;

        // Ensure readable tooltip surface even in light mode (dark slate tooltip)
        var tipBg = bgBrush;
        _ = textBrush;
        var rect = new Rect(tx, ty, tipW, tipH);
        context.DrawRectangle(tipBg, new Pen(borderBrush, 1), rect, 8, 8);
        context.DrawText(header, new Point(tx + 10, ty + 7));
        context.DrawText(dlLine, new Point(tx + 10, ty + 10 + header.Height));
        context.DrawText(ulLine, new Point(tx + 10, ty + 12 + header.Height + dlLine.Height));
    }

    private IReadOnlyList<TrafficChartPoint> GetVisibleSlice()
    {
        var all = Points;
        if (all is null || all.Count == 0) return [];
        if (zoomLength <= 0 || zoomLength >= all.Count) return all;

        var start = Math.Clamp(zoomStart, 0, all.Count - 1);
        var len = Math.Clamp(zoomLength, 1, all.Count - start);
        return all.Skip(start).Take(len).ToList();
    }

    private Rect GetPlotRect()
    {
        const double left = 66;
        const double right = 14;
        const double top = 12;
        const double bottom = 28;
        return new Rect(
            left,
            top,
            Math.Max(10, Bounds.Width - left - right),
            Math.Max(10, Bounds.Height - top - bottom));
    }

    private static double GetX(Rect plot, int index, int count) =>
        count <= 1 ? plot.Left + plot.Width / 2.0 : plot.Left + plot.Width * index / (count - 1);

    private static double GetY(Rect plot, double value, double max) =>
        plot.Bottom - Math.Clamp(value / Math.Max(1, max), 0, 1) * plot.Height;

    private IBrush ResolveBrush(string key, Color fallback)
    {
        if (Application.Current is not null &&
            Application.Current.TryGetResource(key, ActualThemeVariant, out var value) &&
            value is IBrush brush)
        {
            return brush;
        }
        return new SolidColorBrush(fallback);
    }

    private Color ResolveColor(string key, Color fallback)
    {
        if (Application.Current is not null &&
            Application.Current.TryGetResource(key, ActualThemeVariant, out var value) &&
            value is Color color)
        {
            return color;
        }
        return fallback;
    }

    private static FormattedText MakeText(string text, double size, IBrush brush, FontWeight weight = FontWeight.Normal) =>
        new(
            text,
            CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight,
            new Typeface(FontFamily.Default, weight: weight),
            size,
            brush);
}
