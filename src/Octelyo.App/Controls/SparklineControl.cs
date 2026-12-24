using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Octelyo.App.Controls;

/// <summary>
/// Compact inline sparkline trend indicator for application rows and KPI cards.
/// </summary>
public sealed class SparklineControl : Control
{
    public static readonly StyledProperty<IReadOnlyList<double>?> SamplesProperty =
        AvaloniaProperty.Register<SparklineControl, IReadOnlyList<double>?>(nameof(Samples));

    public static readonly StyledProperty<int> PaletteVersionProperty =
        AvaloniaProperty.Register<SparklineControl, int>(nameof(PaletteVersion), 0);

    static SparklineControl()
    {
        AffectsRender<SparklineControl>(SamplesProperty, PaletteVersionProperty);
    }

    public IReadOnlyList<double>? Samples
    {
        get => GetValue(SamplesProperty);
        set => SetValue(SamplesProperty, value);
    }

    public int PaletteVersion
    {
        get => GetValue(PaletteVersionProperty);
        set => SetValue(PaletteVersionProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        var s = Samples;
        if (s is null || s.Count < 2 || Bounds.Width < 12 || Bounds.Height < 8) return;

        var color = Color.Parse("#14B8A6");
        if (Application.Current is not null &&
            Application.Current.TryGetResource("OctelyoAccentPrimaryColor", ActualThemeVariant, out var v) &&
            v is Color c)
        {
            color = c;
        }

        var max = Math.Max(1.0, s.Max());
        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            for (var i = 0; i < s.Count; i++)
            {
                var x = Bounds.Width * i / (s.Count - 1);
                var y = Bounds.Height - 2 - Math.Clamp(s[i] / max, 0, 1) * (Bounds.Height - 4);
                if (i == 0) ctx.BeginFigure(new Point(x, y), false);
                else ctx.LineTo(new Point(x, y));
            }
            ctx.EndFigure(false);
        }

        context.DrawGeometry(null, new Pen(new SolidColorBrush(color), 1.8, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round), geo);
    }
}
