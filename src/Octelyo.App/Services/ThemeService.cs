using Avalonia;
using Avalonia.Media;
using Avalonia.Styling;
using Octelyo.Abstractions;

namespace Octelyo.App.Services;

public sealed record AccentPaletteColors(
    Color Primary,
    Color Secondary,
    Color Tint,
    Color SecondaryTint,
    Color PrimaryTextLight,
    Color SecondaryTextLight,
    Color PrimaryTextDark,
    Color SecondaryTextDark);

public static class ThemeService
{
    public static readonly Color DarkReferenceBackground = Color.Parse("#0F172A");
    public static readonly Color LightReferenceBackground = Color.Parse("#F5F7FA");

    // Brand logo colors remain fixed independently of the user-selected accent palette.
    public static readonly Color BrandTurquoise = Color.Parse("#14B8A6");
    public static readonly Color BrandIndigo = Color.Parse("#818CF8");

    public static AccentPaletteColors GetPaletteColors(AccentPaletteId palette) => palette switch
    {
        AccentPaletteId.Indigo => new(
            Primary: Color.Parse("#818CF8"),
            Secondary: Color.Parse("#38BDF8"),
            Tint: Color.Parse("#24818CF8"),
            SecondaryTint: Color.Parse("#2438BDF8"),
            PrimaryTextLight: Color.Parse("#4338CA"),
            SecondaryTextLight: Color.Parse("#0369A1"),
            PrimaryTextDark: Color.Parse("#A5B4FC"),
            SecondaryTextDark: Color.Parse("#7DD3FC")),

        AccentPaletteId.Blue => new(
            Primary: Color.Parse("#3B82F6"),
            Secondary: Color.Parse("#A78BFA"),
            Tint: Color.Parse("#243B82F6"),
            SecondaryTint: Color.Parse("#24A78BFA"),
            PrimaryTextLight: Color.Parse("#1D4ED8"),
            SecondaryTextLight: Color.Parse("#6D28D9"),
            PrimaryTextDark: Color.Parse("#93C5FD"),
            SecondaryTextDark: Color.Parse("#C4B5FD")),

        AccentPaletteId.Emerald => new(
            Primary: Color.Parse("#10B981"),
            Secondary: Color.Parse("#F59E0B"),
            Tint: Color.Parse("#2410B981"),
            SecondaryTint: Color.Parse("#24F59E0B"),
            PrimaryTextLight: Color.Parse("#047857"),
            SecondaryTextLight: Color.Parse("#B45309"),
            PrimaryTextDark: Color.Parse("#6EE7B7"),
            SecondaryTextDark: Color.Parse("#FCD34D")),

        _ => new( // Default: Turquoise & Indigo (Download = Turquoise, Upload = Indigo)
            Primary: Color.Parse("#14B8A6"),
            Secondary: Color.Parse("#818CF8"),
            Tint: Color.Parse("#2414B8A6"),
            SecondaryTint: Color.Parse("#24818CF8"),
            PrimaryTextLight: Color.Parse("#0F766E"),
            SecondaryTextLight: Color.Parse("#4338CA"),
            PrimaryTextDark: Color.Parse("#5EEAD4"),
            SecondaryTextDark: Color.Parse("#A5B4FC"))
    };

    public static bool IsEffectiveDark(AppThemeMode mode, Application? application = null)
    {
        if (mode == AppThemeMode.Dark) return true;
        if (mode == AppThemeMode.Light) return false;

        var app = application ?? Application.Current;
        return app?.ActualThemeVariant != ThemeVariant.Light;
    }

    public static void ApplyTheme(AppThemeMode mode, Application? application = null)
    {
        var app = application ?? Application.Current;
        if (app is null) return;

        app.RequestedThemeVariant = mode switch
        {
            AppThemeMode.Light => ThemeVariant.Light,
            AppThemeMode.Dark => ThemeVariant.Dark,
            _ => ThemeVariant.Default
        };
    }

    public static void ApplyPalette(AccentPaletteId palette, Application? application = null)
    {
        var app = application ?? Application.Current;
        if (app is null) return;

        var colors = GetPaletteColors(palette);
        var isDark = app.ActualThemeVariant != ThemeVariant.Light;

        app.Resources["OctelyoAccentPrimaryColor"] = colors.Primary;
        app.Resources["OctelyoAccentSecondaryColor"] = colors.Secondary;
        app.Resources["OctelyoAccentPrimaryBrush"] = new SolidColorBrush(colors.Primary);
        app.Resources["OctelyoAccentSecondaryBrush"] = new SolidColorBrush(colors.Secondary);
        app.Resources["OctelyoAccentTintBrush"] = new SolidColorBrush(colors.Tint);
        app.Resources["OctelyoAccentSecondaryTintBrush"] = new SolidColorBrush(colors.SecondaryTint);

        // Contrast-tuned text brushes for WCAG 2.2 AA compliance on both Dark and Light backgrounds
        app.Resources["OctelyoAccentPrimaryTextBrush"] = new SolidColorBrush(isDark ? colors.PrimaryTextDark : colors.PrimaryTextLight);
        app.Resources["OctelyoAccentSecondaryTextBrush"] = new SolidColorBrush(isDark ? colors.SecondaryTextDark : colors.SecondaryTextLight);
        app.Resources["OctelyoDownloadBrush"] = new SolidColorBrush(colors.Primary);
        app.Resources["OctelyoUploadBrush"] = new SolidColorBrush(colors.Secondary);
        app.Resources["OctelyoFocusBorderBrush"] = new SolidColorBrush(isDark ? colors.PrimaryTextDark : colors.PrimaryTextLight);

        // Harmonize built-in FluentTheme system accent keys so ToggleSwitch, CheckBox, RadioButton,
        // Slider, ComboBox, and TextBox always follow the selected Octelyo palette instead of generic blue.
        var primaryBrush = new SolidColorBrush(colors.Primary);
        var tintBrush = new SolidColorBrush(colors.Tint);
        app.Resources["SystemAccentColor"] = colors.Primary;
        app.Resources["SystemAccentColorLight1"] = colors.PrimaryTextDark;
        app.Resources["SystemAccentColorLight2"] = colors.PrimaryTextDark;
        app.Resources["SystemAccentColorDark1"] = colors.PrimaryTextLight;
        app.Resources["ToggleSwitchFillOn"] = primaryBrush;
        app.Resources["ToggleSwitchFillOnPointerOver"] = primaryBrush;
        app.Resources["ToggleSwitchStrokeOn"] = primaryBrush;
        app.Resources["CheckBoxCheckBackgroundFillChecked"] = primaryBrush;
        app.Resources["CheckBoxCheckBackgroundFillCheckedPointerOver"] = primaryBrush;
        app.Resources["CheckBoxCheckBackgroundStrokeChecked"] = primaryBrush;
        app.Resources["TextControlBorderBrushFocused"] = primaryBrush;
        app.Resources["ComboBoxBorderBrushPressed"] = primaryBrush;
        app.Resources["ComboBoxItemBackgroundSelected"] = tintBrush;
        app.Resources["SliderTrackValueFill"] = primaryBrush;
        app.Resources["SliderThumbBackground"] = primaryBrush;
        app.Resources["RadioButtonOuterEllipseCheckedStroke"] = primaryBrush;
        app.Resources["RadioButtonCheckGlyphFill"] = primaryBrush;
    }

    /// <summary>
    /// Computes WCAG 2.2 relative luminance contrast ratio between two opaque colors.
    /// </summary>
    public static double ContrastRatio(Color foreground, Color background)
    {
        static double RelativeLuminance(Color c)
        {
            static double Linearize(byte channel)
            {
                var s = channel / 255.0;
                return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
            }
            return 0.2126 * Linearize(c.R) + 0.7152 * Linearize(c.G) + 0.0722 * Linearize(c.B);
        }

        var l1 = RelativeLuminance(foreground);
        var l2 = RelativeLuminance(background);
        var lighter = Math.Max(l1, l2);
        var darker = Math.Min(l1, l2);
        return (lighter + 0.05) / (darker + 0.05);
    }
}
