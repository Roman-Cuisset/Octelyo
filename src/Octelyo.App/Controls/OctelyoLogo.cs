using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Octelyo.App.Controls;

public enum OctelyoLogoVariant
{
    Auto,
    Premium,
    Minimal
}

/// <summary>
/// Native vector renderer for the approved Octelyo brand symbol.
/// Colors are permanently fixed to the official brand palette (#14B8A6 turquoise / #818CF8 indigo)
/// independently of the user-selected accent palette.
/// Automatically switches between Minimal (&lt;= 48 px) and Premium (&gt; 48 px) in Auto mode.
/// </summary>
public sealed class OctelyoLogo : Control
{
    public const double PremiumThresholdDip = 48.0;

    public static readonly StyledProperty<OctelyoLogoVariant> VariantProperty =
        AvaloniaProperty.Register<OctelyoLogo, OctelyoLogoVariant>(nameof(Variant), OctelyoLogoVariant.Auto);

    private static readonly Color BrandTeal = Color.Parse("#14B8A6");
    private static readonly Color BrandTealBright = Color.Parse("#20E0C2");
    private static readonly Color BrandTealDeep = Color.Parse("#089B8B");
    private static readonly Color BrandBlueEdge = Color.Parse("#1F88C8");
    private static readonly Color BrandIndigoFlat = Color.Parse("#6F77F5");
    private static readonly Color BrandIndigoDeep = Color.Parse("#545CE6");
    private static readonly Color BrandIndigoLight = Color.Parse("#9AA3FF");

    private Geometry? tealArcGeometry;
    private Geometry? indigoArcGeometry;
    private Geometry? waveGeometry;
    private Geometry? bar1Geometry;
    private Geometry? bar2Geometry;
    private Geometry? bar3Geometry;
    private CombinedGeometry? waveNotchMask;

    private void EnsureGeometries()
    {
        if (tealArcGeometry is not null) return;
        tealArcGeometry = CreateArcGeometry(128, 128, 92, 154, 304);
        indigoArcGeometry = CreateArcGeometry(128, 128, 92, 334, 141);
        waveGeometry = StreamGeometry.Parse(
            "M 33 173.5 C 43 159 59 155 75 160 C 92 165.5 108 163 128 151.5 " +
            "C 149 139 173 131 192 139.5 C 200 143 206 148.5 209 155 " +
            "C 210 157.5 207.5 159.8 204.5 158 C 197 153.5 189 150.5 179 151.5 " +
            "C 161 153.5 146 166.5 128 175.5 C 106 186.5 87 182.5 72 175 " +
            "C 57 167.5 45 168.5 35.5 176.5 C 33.2 178.2 31.5 176.2 33 173.5 Z");
        bar1Geometry = CreateRoundedTopBar(76, 114, 26, 166, 6.5);
        bar2Geometry = CreateRoundedTopBar(111, 91, 26, 166, 6.5);
        bar3Geometry = CreateRoundedTopBar(146, 68, 26, 152, 6.5);
        waveNotchMask = BuildNotchMask();
    }

    static OctelyoLogo()
    {
        AffectsRender<OctelyoLogo>(VariantProperty);
    }

    public OctelyoLogoVariant Variant
    {
        get => GetValue(VariantProperty);
        set => SetValue(VariantProperty, value);
    }

    public bool IsEffectivePremium => Variant switch
    {
        OctelyoLogoVariant.Premium => true,
        OctelyoLogoVariant.Minimal => false,
        _ => Math.Min(Bounds.Width > 0 ? Bounds.Width : Width, Bounds.Height > 0 ? Bounds.Height : Height) > PremiumThresholdDip
    };

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        var size = Math.Min(Bounds.Width, Bounds.Height);
        if (size <= 0) return;

        var offsetX = (Bounds.Width - size) / 2.0;
        var offsetY = (Bounds.Height - size) / 2.0;
        var scale = size / 256.0;
        var premium = IsEffectivePremium;

        IBrush tealArcBrush = premium
            ? new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0.11, 0.68, RelativeUnit.Relative),
                EndPoint = new RelativePoint(0.78, 0.15, RelativeUnit.Relative),
                GradientStops =
                [
                    new GradientStop(BrandTealDeep, 0.0),
                    new GradientStop(BrandTealBright, 0.50),
                    new GradientStop(BrandTeal, 1.0)
                ]
            }
            : new SolidColorBrush(BrandTeal);

        IBrush indigoArcBrush = premium
            ? new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0.22, 0.82, RelativeUnit.Relative),
                EndPoint = new RelativePoint(0.87, 0.25, RelativeUnit.Relative),
                GradientStops =
                [
                    new GradientStop(BrandBlueEdge, 0.0),
                    new GradientStop(BrandIndigoDeep, 0.52),
                    new GradientStop(BrandIndigoLight, 1.0)
                ]
            }
            : new SolidColorBrush(BrandIndigoFlat);

        IBrush barBrush = premium
            ? new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0.5, 0.0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(0.5, 1.0, RelativeUnit.Relative),
                GradientStops =
                [
                    new GradientStop(BrandTealBright, 0.0),
                    new GradientStop(BrandTeal, 0.52),
                    new GradientStop(BrandTealDeep, 1.0)
                ]
            }
            : new SolidColorBrush(BrandTeal);

        IBrush waveBrush = premium
            ? new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0.12, 0.72, RelativeUnit.Relative),
                EndPoint = new RelativePoint(0.82, 0.54, RelativeUnit.Relative),
                GradientStops =
                [
                    new GradientStop(BrandBlueEdge, 0.0),
                    new GradientStop(BrandIndigoDeep, 0.50),
                    new GradientStop(BrandIndigoLight, 1.0)
                ]
            }
            : new SolidColorBrush(BrandIndigoFlat);

        EnsureGeometries();

        using (context.PushTransform(Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation(offsetX, offsetY)))
        {
            // Clip out clean transparent negative-space notch around wave (bars & inner arc never touch wave).
            using (context.PushGeometryClip(waveNotchMask!))
            {
                var tealPen = new Pen(tealArcBrush, 28, lineCap: PenLineCap.Round);
                var indigoPen = new Pen(indigoArcBrush, 28, lineCap: PenLineCap.Round);
                context.DrawGeometry(null, tealPen, tealArcGeometry!);
                context.DrawGeometry(null, indigoPen, indigoArcGeometry!);
                context.DrawGeometry(barBrush, null, bar1Geometry!);
                context.DrawGeometry(barBrush, null, bar2Geometry!);
                context.DrawGeometry(barBrush, null, bar3Geometry!);
            }

            // Independent flowing wave on top inside the clean notch.
            context.DrawGeometry(waveBrush, null, waveGeometry!);
        }
    }

    private static CombinedGeometry BuildNotchMask()
    {
        var outer = new RectangleGeometry(new Rect(-8, -8, 272, 272));
        var expandedWave = StreamGeometry.Parse(
            "M 24 176 C 36 154 58 148 77 154 C 95 159.5 110 156 128 145 " +
            "C 148 132 174 124 195 133 C 206 138 216 146 220 157 " +
            "C 221 163 213 168 205 166 C 194 162 186 158 176 159 " +
            "C 161 161 146 173 128 182 C 106 193 84 189 69 181 " +
            "C 55 174 44 175 34 183 C 27 188 18 184 24 176 Z");
        return new CombinedGeometry(GeometryCombineMode.Exclude, outer, expandedWave);
    }

    private static StreamGeometry CreateArcGeometry(double cx, double cy, double r, double startDeg, double endDeg)
    {
        var g = new StreamGeometry();
        using var ctx = g.Open();
        var s = startDeg * Math.PI / 180.0;
        var e = endDeg * Math.PI / 180.0;
        var p1 = new Point(cx + r * Math.Cos(s), cy + r * Math.Sin(s));
        var p2 = new Point(cx + r * Math.Cos(e), cy + r * Math.Sin(e));
        var sweep = (endDeg - startDeg + 360.0) % 360.0;
        ctx.BeginFigure(p1, isFilled: false);
        ctx.ArcTo(p2, new Size(r, r), 0, isLargeArc: sweep > 180.0, SweepDirection.Clockwise);
        ctx.EndFigure(isClosed: false);
        return g;
    }

    private static StreamGeometry CreateRoundedTopBar(double x, double topY, double w, double bottomY, double r)
    {
        var g = new StreamGeometry();
        using var ctx = g.Open();
        ctx.BeginFigure(new Point(x, bottomY), isFilled: true);
        ctx.LineTo(new Point(x, topY + r));
        ctx.QuadraticBezierTo(new Point(x, topY), new Point(x + r, topY));
        ctx.LineTo(new Point(x + w - r, topY));
        ctx.QuadraticBezierTo(new Point(x + w, topY), new Point(x + w, topY + r));
        ctx.LineTo(new Point(x + w, bottomY));
        ctx.EndFigure(isClosed: true);
        return g;
    }
}
