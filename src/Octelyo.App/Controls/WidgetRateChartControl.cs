using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Octelyo.App.Controls;

/// <summary>
/// Lightweight dual-series real-time sparkline chart for the floating desktop widget.
/// Renders download and upload curves from a small fixed-size in-memory history with zero blur
/// or expensive transparency effects.
/// </summary>
public sealed class WidgetRateChartControl : Control
{
    public static readonly StyledProperty<IReadOnlyList<double>?> DownloadSamplesProperty =
        AvaloniaProperty.Register<WidgetRateChartControl, IReadOnlyList<double>?>(nameof(DownloadSamples));

    public static readonly StyledProperty<IReadOnlyList<double>?> UploadSamplesProperty =
        AvaloniaProperty.Register<WidgetRateChartControl, IReadOnlyList<double>?>(nameof(UploadSamples));

    public static readonly StyledProperty<int> RevisionProperty =
        AvaloniaProperty.Register<WidgetRateChartControl, int>(nameof(Revision), 0);

    static WidgetRateChartControl()
    {
        AffectsRender<WidgetRateChartControl>(DownloadSamplesProperty, UploadSamplesProperty, RevisionProperty);
    }

    public IReadOnlyList<double>? DownloadSamples
    {
        get => GetValue(DownloadSamplesProperty);
        set => SetValue(DownloadSamplesProperty, value);
    }

    public IReadOnlyList<double>? UploadSamples
    {
        get => GetValue(UploadSamplesProperty);
        set => SetValue(UploadSamplesProperty, value);
    }

    public int Revision
    {
        get => GetValue(RevisionProperty);
        set => SetValue(RevisionProperty, value);
    }

    private Color cachedGridColor;
    private Pen? cachedGridPen;
    private Color cachedDlColor;
    private SolidColorBrush? cachedDlFill;
    private Pen? cachedDlPen;
    private Color cachedUlColor;
    private SolidColorBrush? cachedUlFill;
    private Pen? cachedUlPen;

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        var w = Bounds.Width;
        var h = Bounds.Height;
        if (w < 24 || h < 16) return;

        var dlColor = ResolveColor("OctelyoAccentPrimaryColor", Color.Parse("#14B8A6"));
        var ulColor = ResolveColor("OctelyoAccentSecondaryColor", Color.Parse("#818CF8"));
        var gridColor = ResolveBrushColor("OctelyoGridLineBrush", Color.Parse("#202F49"));

        if (cachedGridPen is null || cachedGridColor != gridColor)
        {
            cachedGridColor = gridColor;
            cachedGridPen = new Pen(new SolidColorBrush(gridColor), 1);
        }
        if (cachedDlPen is null || cachedDlFill is null || cachedDlColor != dlColor)
        {
            cachedDlColor = dlColor;
            cachedDlFill = new SolidColorBrush(Color.FromArgb(44, dlColor.R, dlColor.G, dlColor.B));
            cachedDlPen = new Pen(new SolidColorBrush(dlColor), 1.6, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
        }
        if (cachedUlPen is null || cachedUlFill is null || cachedUlColor != ulColor)
        {
            cachedUlColor = ulColor;
            cachedUlFill = new SolidColorBrush(Color.FromArgb(28, ulColor.R, ulColor.G, ulColor.B));
            cachedUlPen = new Pen(new SolidColorBrush(ulColor), 1.6, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
        }

        // Subtle baseline & midline grid rules.
        context.DrawLine(cachedGridPen, new Point(0, h * 0.5), new Point(w, h * 0.5));
        context.DrawLine(cachedGridPen, new Point(0, h - 1), new Point(w, h - 1));

        var dl = DownloadSamples;
        var ul = UploadSamples;
        if ((dl is null || dl.Count < 2) && (ul is null || ul.Count < 2)) return;

        var maxVal = 1024.0; // Minimum 1 KiB/s scale to avoid jitter on idle lines.
        if (dl is not null)
        {
            foreach (var v in dl) if (v > maxVal) maxVal = v;
        }
        if (ul is not null)
        {
            foreach (var v in ul) if (v > maxVal) maxVal = v;
        }
        maxVal *= 1.15;

        DrawSeries(context, dl, maxVal, w, h, cachedDlFill, cachedDlPen);
        DrawSeries(context, ul, maxVal, w, h, cachedUlFill, cachedUlPen);
    }

    private static void DrawSeries(
        DrawingContext context,
        IReadOnlyList<double>? samples,
        double maxVal,
        double w,
        double h,
        IBrush fillBrush,
        IPen linePen)
    {
        if (samples is null || samples.Count < 2) return;

        var lineGeo = new StreamGeometry();
        var fillGeo = new StreamGeometry();
        var count = samples.Count;

        using (var lctx = lineGeo.Open())
        using (var fctx = fillGeo.Open())
        {
            for (var i = 0; i < count; i++)
            {
                var x = w * i / (count - 1);
                var ratio = Math.Clamp(samples[i] / maxVal, 0, 1);
                var y = h - 3 - ratio * (h - 6);
                if (i == 0)
                {
                    lctx.BeginFigure(new Point(x, y), false);
                    fctx.BeginFigure(new Point(x, h - 1), true);
                    fctx.LineTo(new Point(x, y));
                }
                else
                {
                    lctx.LineTo(new Point(x, y));
                    fctx.LineTo(new Point(x, y));
                }
            }
            lctx.EndFigure(false);
            fctx.LineTo(new Point(w, h - 1));
            fctx.EndFigure(true);
        }

        context.DrawGeometry(fillBrush, null, fillGeo);
        context.DrawGeometry(null, linePen, lineGeo);
    }

    private Color ResolveColor(string key, Color fallback)
    {
        if (Application.Current is not null &&
            Application.Current.TryGetResource(key, ActualThemeVariant, out var v) &&
            v is Color c)
        {
            return c;
        }
        return fallback;
    }

    private Color ResolveBrushColor(string key, Color fallback)
    {
        if (Application.Current is not null &&
            Application.Current.TryGetResource(key, ActualThemeVariant, out var v) &&
            v is ISolidColorBrush b)
        {
            return b.Color;
        }
        return fallback;
    }
}
