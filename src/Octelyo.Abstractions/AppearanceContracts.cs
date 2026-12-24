namespace Octelyo.Abstractions;

public enum AppSection
{
    Home,
    Statistics,
    Applications,
    Budgets,
    Settings
}

public enum AppThemeMode
{
    System,
    Light,
    Dark
}

public enum AccentPaletteId
{
    TurquoiseIndigo,
    Indigo,
    Blue,
    Emerald
}

public sealed record AppSettings(
    string? LanguageCode = null,
    string? RegionalFormatCode = null,
    AppThemeMode ThemeMode = AppThemeMode.System,
    AccentPaletteId AccentPalette = AccentPaletteId.TurquoiseIndigo,
    string? PreferredInterfaceId = null,
    int RetentionRawDays = 90,
    bool AutomaticBackups = false,
    int SchemaVersion = 1);
