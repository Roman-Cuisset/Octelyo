using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Octelyo.App.Controls;

/// <summary>
/// Clean ring chart showing Download vs Upload traffic distribution.
/// </summary>
public sealed class DonutSplitControl : Control
{
    public static readonly StyledProperty<double> DownloadValueProperty =
        AvaloniaProperty.Register<DonutSplitControl, double>(nameof(DownloadValue), 0);

    public static readonly StyledProperty<double> UploadValueProperty =
        AvaloniaProperty.Register<DonutSplitControl, double>(nameof(UploadValue), 0);

    public static readonly StyledProperty<string> CenterLabelProperty =
        AvaloniaProperty.Register<DonutSplitControl, string>(nameof(CenterLabel), "—");

    public static readonly StyledProperty<int> PaletteVersionProperty =
        AvaloniaProperty.Register<DonutSplitControl, int>(nameof(PaletteVersion), 0);

    static DonutSplitControl()
    {
        AffectsRender<DonutSplitControl>(DownloadValueProperty, UploadValueProperty, CenterLabelProperty, PaletteVersionProperty);
    }

    public double DownloadValue
    {
        get => GetValue(DownloadValueProperty);
        set => SetValue(DownloadValueProperty, value);
    }

    public double UploadValue
    {
        get => GetValue(UploadValueProperty);
        set => SetValue(UploadValueProperty, value);
    }

    public string CenterLabel
    {
        get => GetValue(CenterLabelProperty);
        set => SetValue(CenterLabelProperty, value);
    }

    public int PaletteVersion
    {
        get => GetValue(PaletteVersionProperty);
        set => SetValue(PaletteVersionProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        var size = Math.Min(Bounds.Width, Bounds.Height);
        if (size < 36) return;

        var thickness = Math.Max(8, size * 0.14);
        var r = (size - thickness) / 2.0;
        var center = new Point(Bounds.Width / 2.0, Bounds.Height / 2.0);

        var trackBrush = ResolveBrush("OctelyoGridLineBrush", Color.Parse("#202F49"));
        var textBrush = ResolveBrush("OctelyoTextPrimaryBrush", Color.Parse("#F8FAFC"));
        var dlColor = ResolveColor("OctelyoAccentPrimaryColor", Color.Parse("#14B8A6"));
        var ulColor = ResolveColor("OctelyoAccentSecondaryColor", Color.Parse("#818CF8"));

        context.DrawEllipse(null, new Pen(trackBrush, thickness), center, r, r);

        var total = Math.Max(0, DownloadValue) + Math.Max(0, UploadValue);
        if (total > 0)
        {
            var dlSweep = Math.Clamp(DownloadValue / total * 360.0, 2, 358);
            var ulSweep = 360.0 - dlSweep;
            DrawArc(context, center, r, -90, dlSweep, new Pen(new SolidColorBrush(dlColor), thickness, lineCap: PenLineCap.Flat));
            if (ulSweep > 1)
                DrawArc(context, center, r, -90 + dlSweep, ulSweep, new Pen(new SolidColorBrush(ulColor), thickness, lineCap: PenLineCap.Flat));
        }

        var ft = new FormattedText(
            CenterLabel,
            CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight,
            new Typeface(FontFamily.Default, weight: FontWeight.SemiBold),
            12.5,
            textBrush);
        context.DrawText(ft, new Point(center.X - ft.Width / 2.0, center.Y - ft.Height / 2.0));
    }

    private static void DrawArc(DrawingContext ctx, Point c, double r, double startDeg, double sweepDeg, IPen pen)
    {
        if (sweepDeg >= 359.5)
        {
            ctx.DrawEllipse(null, pen, c, r, r);
            return;
        }
        var g = new StreamGeometry();
        using (var gc = g.Open())
        {
            var s = startDeg * Math.PI / 180.0;
            var e = (startDeg + sweepDeg) * Math.PI / 180.0;
            gc.BeginFigure(new Point(c.X + r * Math.Cos(s), c.Y + r * Math.Sin(s)), false);
            gc.ArcTo(new Point(c.X + r * Math.Cos(e), c.Y + r * Math.Sin(e)), new Size(r, r), 0, sweepDeg > 180, SweepDirection.Clockwise);
            gc.EndFigure(false);
        }
        ctx.DrawGeometry(null, pen, g);
    }

    private IBrush ResolveBrush(string key, Color fallback) =>
        Application.Current is not null && Application.Current.TryGetResource(key, ActualThemeVariant, out var v) && v is IBrush b
            ? b
            : new SolidColorBrush(fallback);

    private Color ResolveColor(string key, Color fallback) =>
        Application.Current is not null && Application.Current.TryGetResource(key, ActualThemeVariant, out var v) && v is Color c
            ? c
            : fallback;
}
