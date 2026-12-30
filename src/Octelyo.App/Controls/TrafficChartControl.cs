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
/// gap-aware rendering (never draws misleading lines across collection interruptions),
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

    public static readonly StyledProperty<UnitSystem> UnitSystemProperty =
        AvaloniaProperty.Register<TrafficChartControl, UnitSystem>(nameof(UnitSystem), UnitSystem.BinaryIec);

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
            AutoUnitsProperty, UnitSystemProperty, EmptyMessageProperty,
            DownloadColorProperty, UploadColorProperty, PaletteVersionProperty);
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

    public UnitSystem UnitSystem
    {
        get => GetValue(UnitSystemProperty);
        set => SetValue(UnitSystemProperty, value);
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

        var hasMeasured = slice.Any(p => !p.IsGap);
        if (slice.Count == 0 || !hasMeasured)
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

        var measuredMax = slice.Where(p => !p.IsGap).Max(p => DirectionFilter switch
        {
            TrafficDirectionFilter.Download => p.DownloadBytes,
            TrafficDirectionFilter.Upload => p.UploadBytes,
            _ => Math.Max(p.DownloadBytes, p.UploadBytes)
        });
        var minFloor = UnitSystem == UnitSystem.DecimalSi ? 1000.0 : 1024.0;
        var maxValue = Math.Max(minFloor, measuredMax * 1.16);

        // Y-axis labels
        for (var i = 0; i <= gridSteps; i++)
        {
            var value = maxValue * (gridSteps - i) / gridSteps;
            var y = plot.Top + plot.Height * i / gridSteps;
            var label = FormatService.FormatBytes(value, AutoUnits, UnitSystem);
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
                DrawGapAwareLineSeries(context, plot, slice, maxValue, p => p.UploadBytes, ulColor, filled, dashed: showDl);
            if (showDl)
                DrawGapAwareLineSeries(context, plot, slice, maxValue, p => p.DownloadBytes, dlColor, filled, dashed: false);
        }

        // Interactive crosshair & floating tooltip
        if (hoveredIndex is >= 0 && hoveredIndex.Value < slice.Count)
        {
            var idx = hoveredIndex.Value;
            var pt = slice[idx];
            var hx = GetX(plot, idx, slice.Count);

            context.DrawLine(new Pen(borderBrush, 1, new DashStyle([4, 3], 0)), new Point(hx, plot.Top), new Point(hx, plot.Bottom));

            if (!pt.IsGap)
            {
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
            }

            DrawTooltip(context, plot, hx, pt, tooltipBg, borderBrush, dlColor, ulColor);
        }
    }

    private static void DrawGapAwareLineSeries(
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

        var pen = new Pen(
            new SolidColorBrush(color),
            2.1,
            dashStyle: dashed ? new DashStyle([5, 3], 0) : null,
            lineCap: PenLineCap.Round,
            lineJoin: PenLineJoin.Round);
        var dotBrush = new SolidColorBrush(color);

        var fillBrush = filled
            ? new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
                GradientStops =
                [
                    new GradientStop(Color.FromArgb(72, color.R, color.G, color.B), 0.0),
                    new GradientStop(Color.FromArgb(8, color.R, color.G, color.B), 1.0)
                ]
            }
            : null;

        var i = 0;
        while (i < slice.Count)
        {
            while (i < slice.Count && slice[i].IsGap) i++;
            if (i >= slice.Count) break;

            var segStart = i;
            while (i < slice.Count && !slice[i].IsGap) i++;
            var segEnd = i - 1;

            if (segStart == segEnd)
            {
                // Single isolated measured point between gaps: render a visible marker dot instead of inventing a line.
                var x = GetX(plot, segStart, slice.Count);
                var y = GetY(plot, selector(slice[segStart]), maxValue);
                context.DrawEllipse(dotBrush, null, new Point(x, y), 3.0, 3.0);
                continue;
            }

            var lineGeo = new StreamGeometry();
            var fillGeo = filled ? new StreamGeometry() : null;

            using (var lc = lineGeo.Open())
            using (var fc = fillGeo?.Open())
            {
                var p0 = new Point(GetX(plot, segStart, slice.Count), GetY(plot, selector(slice[segStart]), maxValue));
                lc.BeginFigure(p0, isFilled: false);
                fc?.BeginFigure(new Point(p0.X, plot.Bottom), isFilled: true);
                fc?.LineTo(p0);

                for (var k = segStart + 1; k <= segEnd; k++)
                {
                    var pt = new Point(GetX(plot, k, slice.Count), GetY(plot, selector(slice[k]), maxValue));
                    lc.LineTo(pt);
                    fc?.LineTo(pt);
                }

                lc.EndFigure(isClosed: false);
                if (fc is not null)
                {
                    fc.LineTo(new Point(GetX(plot, segEnd, slice.Count), plot.Bottom));
                    fc.EndFigure(isClosed: true);
                }
            }

            if (fillGeo is not null && fillBrush is not null)
            {
                context.DrawGeometry(fillBrush, null, fillGeo);
            }
            context.DrawGeometry(null, pen, lineGeo);
        }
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
            if (slice[i].IsGap) continue;

            var cx = plot.Left + slotW * i + slotW / 2.0;
            var left = cx - groupW / 2.0;

            if (showDl)
            {
                var val = slice[i].DownloadBytes;
                if (val > 0)
                {
                    var y = GetY(plot, val, maxValue);
                    var rect = new Rect(left, y, barW, Math.Max(1, plot.Bottom - y));
                    context.DrawRectangle(dlBrush, null, rect, 2.5, 2.5);
                }
            }
            if (showUl)
            {
                var val = slice[i].UploadBytes;
                if (val > 0)
                {
                    var y = GetY(plot, val, maxValue);
                    var x = dual ? left + barW + 2 : left;
                    var rect = new Rect(x, y, barW, Math.Max(1, plot.Bottom - y));
                    context.DrawRectangle(ulBrush, null, rect, 2.5, 2.5);
                }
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
        Color dlColor,
        Color ulColor)
    {
        var header = MakeText(point.Label, 11, Brushes.White, FontWeight.SemiBold);

        if (point.IsGap)
        {
            if (string.Equals(point.Precision, "future", StringComparison.Ordinal))
            {
                return; // Do not show "Missing data" tooltip for hours that have not happened yet.
            }
            var gapLine = MakeText(L.Get("Chart.MissingData"), 11, new SolidColorBrush(Color.Parse("#9EB0C7")));
            var w = Math.Max(header.Width, gapLine.Width) + 20;
            var h = header.Height + gapLine.Height + 16;
            var x = hx + 12 + w > plot.Right ? Math.Max(plot.Left, hx - w - 12) : hx + 12;
            var y = plot.Top + 6;
            context.DrawRectangle(bgBrush, new Pen(borderBrush, 1), new Rect(x, y, w, h), 8, 8);
            context.DrawText(header, new Point(x + 10, y + 7));
            context.DrawText(gapLine, new Point(x + 10, y + 10 + header.Height));
            return;
        }

        var isLongInterval = string.Equals(point.Precision, "long_interval", StringComparison.Ordinal);
        var dlLine = MakeText($"↓ {L.Get("Metric.Download")}: {FormatService.FormatBytes(point.DownloadBytes, AutoUnits, UnitSystem)}", 11, new SolidColorBrush(dlColor));
        var ulLine = MakeText($"↑ {L.Get("Metric.Upload")}: {FormatService.FormatBytes(point.UploadBytes, AutoUnits, UnitSystem)}", 11, new SolidColorBrush(ulColor));
        var totLine = MakeText($"Σ {L.Get("Metric.Total")}: {FormatService.FormatBytes(point.TotalBytes, AutoUnits, UnitSystem)}", 10.5, new SolidColorBrush(Color.Parse("#CBD5E1")));
        var warnLine = isLongInterval ? MakeText($"⚠ {L.Get("Statistics.Precision.Gap")}", 10, new SolidColorBrush(Color.Parse("#F59E0B"))) : null;

        var tipW = Math.Max(Math.Max(header.Width, totLine.Width), Math.Max(dlLine.Width, ulLine.Width));
        if (warnLine is not null) tipW = Math.Max(tipW, warnLine.Width);
        tipW += 20;
        var tipH = header.Height + dlLine.Height + ulLine.Height + totLine.Height + 21 + (warnLine is not null ? warnLine.Height + 3 : 0);
        var tx = hx + 12 + tipW > plot.Right ? Math.Max(plot.Left, hx - tipW - 12) : hx + 12;
        var ty = plot.Top + 6;

        context.DrawRectangle(bgBrush, new Pen(borderBrush, 1), new Rect(tx, ty, tipW, tipH), 8, 8);
        context.DrawText(header, new Point(tx + 10, ty + 7));
        context.DrawText(dlLine, new Point(tx + 10, ty + 10 + header.Height));
        context.DrawText(ulLine, new Point(tx + 10, ty + 12 + header.Height + dlLine.Height));
        context.DrawText(totLine, new Point(tx + 10, ty + 14 + header.Height + dlLine.Height + ulLine.Height));
        if (warnLine is not null)
        {
            context.DrawText(warnLine, new Point(tx + 10, ty + 17 + header.Height + dlLine.Height + ulLine.Height + totLine.Height));
        }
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
