using Avalonia;
using Avalonia.Media;
using Avalonia.Styling;
using Octelyo.Abstractions;

namespace Octelyo.App.Services;

public sealed record AccentPaletteColors(Color Primary, Color Secondary, Color Tint);

public static class ThemeService
{
    public static readonly Color DarkReferenceBackground = Color.Parse("#0F172A");
    public static readonly Color LightReferenceBackground = Color.Parse("#F5F7FA");

    public static AccentPaletteColors GetPaletteColors(AccentPaletteId palette) => palette switch
    {
        AccentPaletteId.Indigo => new(
            Color.Parse("#818CF8"),
            Color.Parse("#6366F1"),
            Color.Parse("#24818CF8")),
        AccentPaletteId.Blue => new(
            Color.Parse("#3B82F6"),
            Color.Parse("#60A5FA"),
            Color.Parse("#243B82F6")),
        AccentPaletteId.Emerald => new(
            Color.Parse("#10B981"),
            Color.Parse("#34D399"),
            Color.Parse("#2410B981")),
        _ => new(
            Color.Parse("#14B8A6"),
            Color.Parse("#818CF8"),
            Color.Parse("#2414B8A6"))
    };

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
        app.Resources["OctelyoAccentPrimaryBrush"] = new SolidColorBrush(colors.Primary);
        app.Resources["OctelyoAccentSecondaryBrush"] = new SolidColorBrush(colors.Secondary);
        app.Resources["OctelyoAccentTintBrush"] = new SolidColorBrush(colors.Tint);
    }
}
