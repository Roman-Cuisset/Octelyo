namespace Octelyo.Abstractions;

public enum AppSection
{
    Home,
    Statistics,
    Applications,
    Budgets,
    Settings
}

public enum SettingsCategory
{
    Appearance,
    General,
    Collection,
    Data,
    About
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

public enum StatsPeriod
{
    Today,
    Yesterday,
    Last7Days,
    Last30Days,
    CurrentMonth,
    PreviousMonth,
    CurrentYear,
    PreviousYear,
    AllHistory,
    Custom
}

public enum TrafficDirectionFilter
{
    Total,
    Download,
    Upload
}

public enum ChartStyleMode
{
    Area,
    Line,
    Bar
}

public enum UnitSystem
{
    BinaryIec,
    DecimalSi
}

public enum StatsGranularity
{
    Minute,
    Hour,
    Day,
    Month
}

public enum BudgetPeriodKind
{
    Daily,
    Weekly,
    Monthly
}

public enum BudgetDirectionKind
{
    Total,
    Download,
    Upload
}

public enum BudgetScopeKind
{
    AllIncludedInterfaces,
    SpecificInterface
}

public enum BudgetDisplayUnit
{
    MiB,
    GiB,
    TiB,
    MB,
    GB,
    TB
}

public enum BudgetStatusKind
{
    Disabled,
    Normal,
    NearThreshold,
    Exceeded
}

public enum BudgetForecastConfidence
{
    InsufficientData,
    Low,
    Moderate,
    High
}

public enum WidgetDisplayMode
{
    Compact,
    Graph
}

public sealed record WidgetPlacement(
    int X = 0,
    int Y = 0,
    bool HasPosition = false,
    WidgetDisplayMode Mode = WidgetDisplayMode.Compact,
    bool AlwaysOnTop = true);

public sealed record WindowPlacement(
    int X,
    int Y,
    double Width,
    double Height,
    bool IsMaximized = false,
    bool HasPosition = false);

public sealed record AppSettings(
    string? LanguageCode = null,
    string? RegionalFormatCode = null,
    AppThemeMode ThemeMode = AppThemeMode.System,
    AccentPaletteId AccentPalette = AccentPaletteId.TurquoiseIndigo,
    string? PreferredInterfaceId = null,
    int RetentionRawDays = 90,
    bool AutomaticBackups = false,
    bool SidebarCollapsed = false,
    AppSection LastSection = AppSection.Home,
    bool ReduceAnimations = false,
    bool OnboardingCompleted = false,
    bool CollectionConsentGranted = false,
    bool UpdateCheckEnabled = false,
    bool AutomaticUpdateInstall = false,
    bool PerAppMonitoringEnabled = false,
    bool DesktopWidgetEnabled = false,
    bool AutoStartEnabled = false,
    bool AutoUnitsEnabled = true,
    WindowPlacement? MainWindowPlacement = null,
    int SchemaVersion = 5,
    UnitSystem UnitSystem = UnitSystem.BinaryIec,
    bool UseBitsForRates = false,
    bool ShowVirtualInterfaces = false,
    bool ManualInterfaceSelection = false,
    IReadOnlyList<string>? SelectedInterfaceIds = null,
    int CollectorIntervalSeconds = 60,
    bool BudgetNotificationsEnabled = true,
    WidgetPlacement? WidgetPlacement = null,
    string? AutoBackupDirectory = null,
    DateTimeOffset? AutoBackupLastUtc = null,
    int AppRetentionRawDays = 30,
    int AppRetentionDailyDays = 730,
    int AppRetentionIntervalDays = 90);
