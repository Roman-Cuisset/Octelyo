using System.Collections.ObjectModel;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Octelyo.Abstractions;
using Octelyo.App.Services;
using Octelyo.Engine;
using Octelyo.Localization;

namespace Octelyo.App.ViewModels;

public sealed record ThemeChoice(AppThemeMode Mode, string Label, bool IsSelected);
public sealed record PaletteChoice(AccentPaletteId Palette, string Label, IBrush PrimaryBrush, IBrush SecondaryBrush, bool IsSelected);
public sealed record PeriodChoice(StatsPeriod Period, string Label);
public sealed record DirectionChoice(TrafficDirectionFilter Filter, string Label, bool IsSelected);
public sealed record ChartStyleChoice(ChartStyleMode Style, string Label, bool IsSelected);
public sealed record AppSortChoice(string SortKey, string Label);
public sealed record InterfaceChoice(string? Id, string Label);
public sealed record StatTableRowView(string PeriodLabel, string DownloadText, string UploadText, string TotalText, bool IsDemo);
public sealed record AppRowView(
    string AppId,
    string DisplayName,
    string Category,
    string Initials,
    string DownloadText,
    string UploadText,
    string TotalText,
    string ShareText,
    double SharePercent,
    double DownloadBytes,
    double UploadBytes,
    IReadOnlyList<double> SparklineSamples,
    bool IsDemo);
public sealed record BudgetCardView(
    string Name,
    string PeriodLabel,
    string UsedText,
    string LimitText,
    string RemainingText,
    string ThresholdText,
    string ForecastText,
    string StatusText,
    double UsagePercent,
    bool IsWarning,
    bool IsDemo);

public sealed partial class MainWindowViewModel : ObservableObject
{
    private readonly IPlatformPaths paths;
    private readonly ISettingsStore settingsStore;
    private readonly INetworkMonitor networkMonitor;
    private AppSettings settings;
    private List<NetworkInterfaceInfo> physicalInterfaces = [];
    private int activeAdapterCount;
    private string primaryAdapterName = string.Empty;
    private bool autoCompactActive;
    private IReadOnlyList<ApplicationTrafficItem> rawDemoApps = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsHomeSelected))]
    [NotifyPropertyChangedFor(nameof(IsStatisticsSelected))]
    [NotifyPropertyChangedFor(nameof(IsApplicationsSelected))]
    [NotifyPropertyChangedFor(nameof(IsBudgetsSelected))]
    [NotifyPropertyChangedFor(nameof(IsSettingsSelected))]
    private AppSection selectedSection;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAppearanceCategory))]
    [NotifyPropertyChangedFor(nameof(IsGeneralCategory))]
    [NotifyPropertyChangedFor(nameof(IsCollectionCategory))]
    [NotifyPropertyChangedFor(nameof(IsDataCategory))]
    [NotifyPropertyChangedFor(nameof(IsAboutCategory))]
    private SettingsCategory selectedSettingsCategory = SettingsCategory.Appearance;

    [ObservableProperty]
    private AppThemeMode selectedThemeMode;

    [ObservableProperty]
    private AccentPaletteId selectedAccentPalette;

    [ObservableProperty]
    private LanguageOption? selectedLanguage;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EffectiveSidebarCollapsed))]
    [NotifyPropertyChangedFor(nameof(EffectiveSidebarExpanded))]
    [NotifyPropertyChangedFor(nameof(SidebarToggleTooltip))]
    [NotifyPropertyChangedFor(nameof(SidebarWidth))]
    private bool isSidebarCollapsed;

    [ObservableProperty]
    private bool reduceAnimations;

    [ObservableProperty]
    private bool autoUnitsEnabled;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DemoToggleLabel))]
    [NotifyPropertyChangedFor(nameof(CollectionStatusText))]
    [NotifyPropertyChangedFor(nameof(DownloadRateText))]
    [NotifyPropertyChangedFor(nameof(UploadRateText))]
    [NotifyPropertyChangedFor(nameof(TodayTotalText))]
    [NotifyPropertyChangedFor(nameof(DownloadRateHint))]
    [NotifyPropertyChangedFor(nameof(UploadRateHint))]
    [NotifyPropertyChangedFor(nameof(TodayTotalHint))]
    [NotifyPropertyChangedFor(nameof(SplitCenterLabel))]
    [NotifyPropertyChangedFor(nameof(SplitHasData))]
    [NotifyPropertyChangedFor(nameof(ShowAppsEmptyState))]
    [NotifyPropertyChangedFor(nameof(ShowBudgetsEmptyState))]
    [NotifyPropertyChangedFor(nameof(ShowStatsEmptyState))]
    private bool isDemoMode;

    [ObservableProperty]
    private bool isOnboardingOpen;

    [ObservableProperty]
    private bool onboardingConsentChecked;

    [ObservableProperty]
    private bool onboardingAutoStartChecked;

    [ObservableProperty]
    private bool onboardingUpdateCheckChecked;

    [ObservableProperty]
    private string toastMessage = string.Empty;

    [ObservableProperty]
    private bool isToastVisible;

    [ObservableProperty]
    private PeriodChoice? selectedPeriod;

    [ObservableProperty]
    private InterfaceChoice? selectedInterface;

    [ObservableProperty]
    private TrafficDirectionFilter selectedDirection = TrafficDirectionFilter.Total;

    [ObservableProperty]
    private ChartStyleMode selectedChartStyle = ChartStyleMode.Area;

    [ObservableProperty]
    private string appSearchQuery = string.Empty;

    [ObservableProperty]
    private AppSortChoice? selectedAppSort;

    [ObservableProperty]
    private AppRowView? selectedAppRow;

    [ObservableProperty]
    private int paletteVersion;

    [ObservableProperty]
    private bool isWindowMaximized;

    [ObservableProperty]
    private IReadOnlyList<TrafficChartPoint> homeChartPoints = [];

    [ObservableProperty]
    private IReadOnlyList<TrafficChartPoint> statsChartPoints = [];

    [ObservableProperty]
    private double homeDownloadTotal;

    [ObservableProperty]
    private double homeUploadTotal;

    [ObservableProperty]
    private string statsTotalText = "—";

    [ObservableProperty]
    private string statsDownloadText = "—";

    [ObservableProperty]
    private string statsUploadText = "—";

    [ObservableProperty]
    private string statsPeakText = "—";

    [ObservableProperty]
    private string statsAverageText = "—";

    [ObservableProperty]
    private bool isCustomPeriodSelected;

    public MainWindowViewModel(
        IPlatformPaths paths,
        ISettingsStore settingsStore,
        INetworkMonitor networkMonitor,
        AppSettings initialSettings,
        bool allowAutoOnboarding = false)
    {
        this.paths = paths;
        this.settingsStore = settingsStore;
        this.networkMonitor = networkMonitor;
        settings = initialSettings;

        selectedSection = initialSettings.LastSection;
        selectedThemeMode = initialSettings.ThemeMode;
        selectedAccentPalette = initialSettings.AccentPalette;
        isSidebarCollapsed = initialSettings.SidebarCollapsed;
        reduceAnimations = initialSettings.ReduceAnimations;
        autoUnitsEnabled = initialSettings.AutoUnitsEnabled;
        onboardingConsentChecked = initialSettings.CollectionConsentGranted;
        onboardingAutoStartChecked = initialSettings.AutoStartEnabled;
        onboardingUpdateCheckChecked = initialSettings.UpdateCheckEnabled;
        isOnboardingOpen = allowAutoOnboarding && !initialSettings.OnboardingCompleted;

        selectedLanguage = L.SupportedLanguages.FirstOrDefault(
            l => string.Equals(l.Code, L.LanguageCode, StringComparison.OrdinalIgnoreCase))
            ?? L.SupportedLanguages[0];

        Languages = new ObservableCollection<LanguageOption>(L.SupportedLanguages);
        ThemeChoices = new ObservableCollection<ThemeChoice>();
        PaletteChoices = new ObservableCollection<PaletteChoice>();
        PeriodChoices = new ObservableCollection<PeriodChoice>();
        DirectionChoices = new ObservableCollection<DirectionChoice>();
        ChartStyleChoices = new ObservableCollection<ChartStyleChoice>();
        InterfaceChoices = new ObservableCollection<InterfaceChoice>();
        AppSortChoices = new ObservableCollection<AppSortChoice>();
        StatRows = new ObservableCollection<StatTableRowView>();
        FilteredApps = new ObservableCollection<AppRowView>();
        TopAppsPreview = new ObservableCollection<AppRowView>();
        BudgetCards = new ObservableCollection<BudgetCardView>();

        RefreshAdapters();
        RebuildLocalizedChoices();
        RefreshDataViews();

        L.LanguageChanged += (_, _) =>
        {
            var matching = Languages.FirstOrDefault(
                l => string.Equals(l.Code, L.LanguageCode, StringComparison.OrdinalIgnoreCase));
            if (matching is not null && !ReferenceEquals(selectedLanguage, matching))
            {
                selectedLanguage = matching;
            }
            RebuildLocalizedChoices();
            RefreshDataViews();
            OnPropertyChanged(string.Empty);
        };
    }

    public ObservableCollection<LanguageOption> Languages { get; }
    public ObservableCollection<ThemeChoice> ThemeChoices { get; }
    public ObservableCollection<PaletteChoice> PaletteChoices { get; }
    public ObservableCollection<PeriodChoice> PeriodChoices { get; }
    public ObservableCollection<DirectionChoice> DirectionChoices { get; }
    public ObservableCollection<ChartStyleChoice> ChartStyleChoices { get; }
    public ObservableCollection<InterfaceChoice> InterfaceChoices { get; }
    public ObservableCollection<AppSortChoice> AppSortChoices { get; }
    public ObservableCollection<StatTableRowView> StatRows { get; }
    public ObservableCollection<AppRowView> FilteredApps { get; }
    public ObservableCollection<AppRowView> TopAppsPreview { get; }
    public ObservableCollection<BudgetCardView> BudgetCards { get; }

    public AppSettings CurrentSettings => settings;

    public bool IsHomeSelected => SelectedSection == AppSection.Home;
    public bool IsStatisticsSelected => SelectedSection == AppSection.Statistics;
    public bool IsApplicationsSelected => SelectedSection == AppSection.Applications;
    public bool IsBudgetsSelected => SelectedSection == AppSection.Budgets;
    public bool IsSettingsSelected => SelectedSection == AppSection.Settings;

    public bool IsAppearanceCategory => SelectedSettingsCategory == SettingsCategory.Appearance;
    public bool IsGeneralCategory => SelectedSettingsCategory == SettingsCategory.General;
    public bool IsCollectionCategory => SelectedSettingsCategory == SettingsCategory.Collection;
    public bool IsDataCategory => SelectedSettingsCategory == SettingsCategory.Data;
    public bool IsAboutCategory => SelectedSettingsCategory == SettingsCategory.About;

    public bool EffectiveSidebarCollapsed => IsSidebarCollapsed || autoCompactActive;
    public bool EffectiveSidebarExpanded => !EffectiveSidebarCollapsed;
    public double SidebarWidth => EffectiveSidebarCollapsed ? 68 : 236;
    public string SidebarToggleTooltip => EffectiveSidebarCollapsed ? L.Get("Nav.Expand") : L.Get("Nav.Collapse");

    public bool SplitHasData => IsDemoMode && (HomeDownloadTotal + HomeUploadTotal) > 0;
    public bool ShowAppsEmptyState => FilteredApps.Count == 0;
    public bool ShowBudgetsEmptyState => BudgetCards.Count == 0;
    public bool ShowStatsEmptyState => StatRows.Count == 0;
    public bool HasSelectedApp => SelectedAppRow is not null;

    // Localized UI properties (zero hardcoded strings)
#pragma warning disable CA1822
    public string WindowTitle => L.Get("App.WindowTitle");
    public string AppName => L.Get("App.Name");
    public string AppWordmark => L.Get("App.Wordmark");
    public string AppTagline => L.Get("App.Tagline");
    public string VersionBadge => L.Get("App.VersionBadge");
    public string LogoTooltip => L.Get("App.LogoTooltip");
    public string WinMinimizeTip => L.Get("Win.Minimize");
    public string WinMaximizeTip => IsWindowMaximized ? L.Get("Win.Restore") : L.Get("Win.Maximize");
    public string WinCloseTip => L.Get("Win.Close");
    public string WinFullscreenTip => L.Get("Win.Fullscreen");

    public string DemoBadge => L.Get("Demo.Badge");
    public string DemoBanner => L.Get("Demo.Banner");
    public string DemoToggleLabel => IsDemoMode ? L.Get("Demo.Toggle.On") : L.Get("Demo.Toggle.Off");

    public string NavHome => L.Get("Nav.Home");
    public string NavStatistics => L.Get("Nav.Statistics");
    public string NavApplications => L.Get("Nav.Applications");
    public string NavBudgets => L.Get("Nav.Budgets");
    public string NavSettings => L.Get("Nav.Settings");
    public string NavSidebarLabel => L.Get("Nav.SidebarLabel");
    public string NavShortcutHint => L.Get("Nav.ShortcutHint");

    public string MetricDownload => L.Get("Metric.Download");
    public string MetricUpload => L.Get("Metric.Upload");
    public string MetricTotal => L.Get("Metric.Total");
    public string MetricShare => L.Get("Metric.Share");
    public string CommonRefresh => L.Get("Common.Refresh");
    public string PlannedBadgeM3 => L.Get("Common.PlannedBadge.M3");
    public string PlannedBadgeM4 => L.Get("Common.PlannedBadge.M4");
    public string PlannedBadgeM5 => L.Get("Common.PlannedBadge.M5");

    public string HomeTitle => L.Get("Home.Title");
    public string HomeSubtitle => L.Get("Home.Subtitle");
    public string HomeStatusLabel => L.Get("Home.Status.Label");
    public string CollectionStatusText => IsDemoMode ? L.Get("Home.Status.Demo") : L.Get("Home.Status.Idle");
    public string HomeConnectionLabel => L.Get("Home.Connection.Label");
    public string HomeConnectionSummary => activeAdapterCount <= 0
        ? L.Get("Home.Connection.None")
        : string.IsNullOrWhiteSpace(primaryAdapterName)
            ? L.FormatPlural("Home.Connection.Count", activeAdapterCount)
            : $"{primaryAdapterName} · {L.FormatPlural("Home.Connection.Count", activeAdapterCount)}";

    public string HomeKpiDownloadRate => L.Get("Home.Kpi.DownloadRate");
    public string HomeKpiUploadRate => L.Get("Home.Kpi.UploadRate");
    public string HomeKpiTodayTotal => L.Get("Home.Kpi.TodayTotal");
    public string HomeKpiEngine => L.Get("Home.Kpi.Engine");
    public string DownloadRateText => IsDemoMode ? FormatService.FormatBytesPerSecond(DemoDataProvider.GetInstantRates().DownloadBps, AutoUnitsEnabled) : "—";
    public string UploadRateText => IsDemoMode ? FormatService.FormatBytesPerSecond(DemoDataProvider.GetInstantRates().UploadBps, AutoUnitsEnabled) : "—";
    public string TodayTotalText => IsDemoMode ? FormatService.FormatBytes(HomeDownloadTotal + HomeUploadTotal, AutoUnitsEnabled) : "—";
    public string DownloadRateHint => IsDemoMode ? L.Get("Home.Kpi.DemoHint") : L.Get("Home.Kpi.RateHint");
    public string UploadRateHint => IsDemoMode ? L.Get("Home.Kpi.DemoHint") : L.Get("Home.Kpi.RateHint");
    public string TodayTotalHint => IsDemoMode ? L.Get("Home.Kpi.DemoHint") : L.Get("Home.Kpi.TodayHint");
    public string SplitCenterLabel => SplitHasData
        ? FormatService.FormatPercent(HomeDownloadTotal / (HomeDownloadTotal + HomeUploadTotal) * 100.0)
        : "—";
    public string HomeDownloadShareText => SplitHasData
        ? FormatService.FormatBytes(HomeDownloadTotal, AutoUnitsEnabled)
        : L.Get("Metric.NotMeasured");
    public string HomeUploadShareText => SplitHasData
        ? FormatService.FormatBytes(HomeUploadTotal, AutoUnitsEnabled)
        : L.Get("Metric.NotMeasured");

    public string HomeChartTitle => L.Get("Home.Chart.Title");
    public string HomeChartSubtitle => L.Get("Home.Chart.Subtitle");
    public string HomeChartEmpty => L.Get("Home.Chart.Empty");
    public string HomeSplitTitle => L.Get("Home.Split.Title");
    public string HomeSplitEmpty => L.Get("Home.Split.Empty");
    public string HomePeriodTitle => L.Get("Home.Period.Title");
    public string HomePeriodBody => L.Get("Home.Period.Body");
    public string HomeTopAppsTitle => L.Get("Home.TopApps.Title");
    public string HomeTopAppsEmpty => L.Get("Home.TopApps.Empty");
    public string HomeBudgetsTitle => L.Get("Home.Budgets.Title");
    public string HomeBudgetsEmpty => L.Get("Home.Budgets.Empty");
    public string HomeOpenOnboarding => L.Get("Home.OpenOnboarding");
    public string HomeViewAll => L.Get("Home.ViewAll");

    public string StatisticsTitle => L.Get("Statistics.Title");
    public string StatisticsSubtitle => L.Get("Statistics.Subtitle");
    public string StatsPeriodLabel => L.Get("Statistics.Period.Label");
    public string StatsInterfaceLabel => L.Get("Statistics.Interface.Label");
    public string StatsDirectionLabel => L.Get("Statistics.Direction.Label");
    public string StatsChartStyleLabel => L.Get("Statistics.ChartStyle.Label");
    public string StatsExportLabel => L.Get("Statistics.Export.Label");
    public string StatsExportTooltip => L.Get("Statistics.Export.Tooltip");
    public string StatsTableTitle => L.Get("Statistics.Table.Title");
    public string StatsColPeriod => L.Get("Statistics.Table.ColPeriod");
    public string StatsColDownload => L.Get("Statistics.Table.ColDownload");
    public string StatsColUpload => L.Get("Statistics.Table.ColUpload");
    public string StatsColTotal => L.Get("Statistics.Table.ColTotal");
    public string StatsEmpty => L.Get("Statistics.Empty");
    public string StatsPeakLabel => L.Get("Statistics.Summary.Peak");
    public string StatsAverageLabel => L.Get("Statistics.Summary.Average");
    public string StatsCustomHint => L.Get("Statistics.CustomHint");

    public string ApplicationsTitle => L.Get("Applications.Title");
    public string ApplicationsSubtitle => L.Get("Applications.Subtitle");
    public string ApplicationsDisabledBanner => L.Get("Applications.DisabledBanner");
    public string ApplicationsSearchPlaceholder => L.Get("Applications.SearchPlaceholder");
    public string ApplicationsSortLabel => L.Get("Applications.Sort.Label");
    public string ApplicationsColApp => L.Get("Applications.Col.App");
    public string ApplicationsColTrend => L.Get("Applications.Col.Trend");
    public string ApplicationsDetailTitle => L.Get("Applications.Detail.Title");
    public string ApplicationsDetailEmpty => L.Get("Applications.Detail.Empty");
    public string ApplicationsEmpty => L.Get("Applications.Empty");

    public string BudgetsTitle => L.Get("Budgets.Title");
    public string BudgetsSubtitle => L.Get("Budgets.Subtitle");
    public string BudgetsCreateButton => L.Get("Budgets.CreateButton");
    public string BudgetsCreateTooltip => L.Get("Budgets.CreateTooltip");
    public string BudgetsEmptyTitle => L.Get("Budgets.Empty.Title");
    public string BudgetsEmptyBody => L.Get("Budgets.Empty.Body");
    public string BudgetsUsedLabel => L.Get("Budgets.Used");
    public string BudgetsRemainingLabel => L.Get("Budgets.Remaining");
    public string BudgetsThresholdLabel => L.Get("Budgets.Threshold");
    public string BudgetsForecastLabel => L.Get("Budgets.Forecast");
    public string BudgetsNoticeM5 => L.Get("Budgets.NoticeM5");

    public string SettingsTitle => L.Get("Settings.Title");
    public string SettingsSubtitle => L.Get("Settings.Subtitle");
    public string SettingsCatAppearance => L.Get("Settings.Cat.Appearance");
    public string SettingsCatGeneral => L.Get("Settings.Cat.General");
    public string SettingsCatCollection => L.Get("Settings.Cat.Collection");
    public string SettingsCatData => L.Get("Settings.Cat.Data");
    public string SettingsCatAbout => L.Get("Settings.Cat.About");

    public string SettingsThemeLabel => L.Get("Settings.Theme.Label");
    public string SettingsPaletteLabel => L.Get("Settings.Palette.Label");
    public string SettingsPaletteNote => L.Get("Settings.Palette.Note");
    public string SettingsNavigationLabel => L.Get("Settings.Navigation.Label");
    public string SettingsNavExpanded => L.Get("Settings.Navigation.Expanded");
    public string SettingsNavCompact => L.Get("Settings.Navigation.Compact");
    public string SettingsReduceAnimationsLabel => L.Get("Settings.ReduceAnimations.Label");
    public string SettingsReduceAnimationsDesc => L.Get("Settings.ReduceAnimations.Desc");
    public string SettingsLanguageLabel => L.Get("Settings.Language.Label");
    public string SettingsLanguageNote => L.Get("Settings.Language.Note");
    public string SettingsLocalePreviewLabel => L.Get("Settings.LocalePreview.Label");
    public string SettingsAutoUnitsLabel => L.Get("Settings.AutoUnits.Label");
    public string SettingsAutoUnitsDesc => L.Get("Settings.AutoUnits.Desc");
    public string SettingsAutoStartLabel => L.Get("Settings.AutoStart.Label");
    public string SettingsAutoStartDesc => L.Get("Settings.AutoStart.Desc");
    public string SettingsUpdatesLabel => L.Get("Settings.Updates.Label");
    public string SettingsUpdatesDesc => L.Get("Settings.Updates.Desc");
    public string SettingsWidgetLabel => L.Get("Settings.Widget.Label");
    public string SettingsWidgetDesc => L.Get("Settings.Widget.Desc");
    public string SettingsReopenOnboarding => L.Get("Settings.ReopenOnboarding");

    public string SettingsCollectionStatusLabel => L.Get("Settings.Collection.StatusLabel");
    public string SettingsCollectionStatusBody => L.Get("Settings.Collection.StatusBody");
    public string SettingsCollectionPerAppLabel => L.Get("Settings.Collection.PerAppLabel");
    public string SettingsCollectionPerAppDesc => L.Get("Settings.Collection.PerAppDesc");
    public string SettingsCollectionConsentLabel => L.Get("Settings.Collection.ConsentLabel");
    public string SettingsCollectionConsentText => settings.CollectionConsentGranted
        ? L.Get("Settings.Collection.ConsentGranted")
        : L.Get("Settings.Collection.ConsentPending");

    public string SettingsDataDirLabel => L.Get("Settings.DataDir.Label");
    public string SettingsDataDbPathLabel => L.Get("Settings.Data.DbPath");
    public string SettingsDataRetentionLabel => L.Get("Settings.Data.Retention");
    public string SettingsDataRetentionValue => L.Format("Settings.Data.RetentionValue", settings.RetentionRawDays);
    public string SettingsDataBackupNote => L.Get("Settings.Data.BackupNote");
    public string SettingsDataDemoNote => L.Get("Settings.Data.DemoNote");

    public string SettingsAboutDesc => L.Get("Settings.About.Desc");
    public string SettingsEngineLabel => L.Get("Settings.Engine.Label");
    public string SettingsAboutLicenseLabel => L.Get("Settings.About.LicenseLabel");
    public string SettingsAboutLicenseValue => L.Get("Settings.About.LicenseValue");
    public string SettingsAboutPrivacyLabel => L.Get("Settings.About.PrivacyLabel");
    public string SettingsAboutPrivacyValue => L.Get("Settings.About.PrivacyValue");
    public string SettingsAboutThirdPartyLabel => L.Get("Settings.About.ThirdPartyLabel");
    public string SettingsAboutThirdPartyValue => L.Get("Settings.About.ThirdPartyValue");

    public string OnboardingTitle => L.Get("Onboarding.Title");
    public string OnboardingSubtitle => L.Get("Onboarding.Subtitle");
    public string OnboardingOptLanguage => L.Get("Onboarding.Opt.Language");
    public string OnboardingOptTheme => L.Get("Onboarding.Opt.Theme");
    public string OnboardingOptCollection => L.Get("Onboarding.Opt.Collection");
    public string OnboardingOptAutoStart => L.Get("Onboarding.Opt.AutoStart");
    public string OnboardingOptUpdates => L.Get("Onboarding.Opt.Updates");
    public string OnboardingDefaultsNote => L.Get("Onboarding.DefaultsNote");
    public string OnboardingSkipLabel => L.Get("Onboarding.Action.Skip");
    public string OnboardingSaveLabel => L.Get("Onboarding.Action.Save");

    public string EngineShortVersion => $"OctetLedger {OctetLedgerEngineInfo.PinnedTag}";
    public string EngineDiagnostic =>
        $"OctetLedger.Core {OctetLedgerEngineInfo.PinnedTag} ({OctetLedgerEngineInfo.PinnedCommit[..7]}) — schema v{OctetLedgerEngineInfo.SchemaVersion}";
    public string DataDirectoryPath => paths.DataDirectory;
    public string DatabaseFilePath => paths.DatabasePath;
    public string LocalePreview =>
        $"{L.FormatDate(DateTimeOffset.Now)} · {FormatService.FormatBytes(1_294_531_072, AutoUnitsEnabled)}";
#pragma warning restore CA1822

    [RelayCommand]
    public void Navigate(AppSection section)
    {
        SelectedSection = section;
        settings = settingsStore.Update(s => s with { LastSection = section });
    }

    [RelayCommand]
    public void SelectSettingsCategory(SettingsCategory category) =>
        SelectedSettingsCategory = category;

    [RelayCommand]
    public void ToggleSidebar()
    {
        autoCompactActive = false;
        IsSidebarCollapsed = !IsSidebarCollapsed;
        settings = settingsStore.Update(s => s with { SidebarCollapsed = IsSidebarCollapsed });
        OnPropertyChanged(nameof(EffectiveSidebarCollapsed));
        OnPropertyChanged(nameof(EffectiveSidebarExpanded));
        OnPropertyChanged(nameof(SidebarWidth));
        OnPropertyChanged(nameof(SidebarToggleTooltip));
    }

    [RelayCommand]
    public void SetSidebarCollapsed(bool collapsed)
    {
        autoCompactActive = false;
        IsSidebarCollapsed = collapsed;
        settings = settingsStore.Update(s => s with { SidebarCollapsed = collapsed });
    }

    public void UpdateResponsiveLayout(double windowWidth)
    {
        var shouldAutoCompact = windowWidth < 900;
        if (autoCompactActive == shouldAutoCompact) return;
        autoCompactActive = shouldAutoCompact;
        OnPropertyChanged(nameof(EffectiveSidebarCollapsed));
        OnPropertyChanged(nameof(EffectiveSidebarExpanded));
        OnPropertyChanged(nameof(SidebarWidth));
        OnPropertyChanged(nameof(SidebarToggleTooltip));
    }

    [RelayCommand]
    public void SelectTheme(AppThemeMode mode)
    {
        SelectedThemeMode = mode;
        ThemeService.ApplyTheme(mode);
        ThemeService.ApplyPalette(SelectedAccentPalette);
        PaletteVersion++;
        RebuildThemeAndPaletteChoices();
        settings = settingsStore.Update(s => s with { ThemeMode = mode });
    }

    [RelayCommand]
    public void SelectPalette(AccentPaletteId palette)
    {
        SelectedAccentPalette = palette;
        ThemeService.ApplyPalette(palette);
        PaletteVersion++;
        RebuildThemeAndPaletteChoices();
        settings = settingsStore.Update(s => s with { AccentPalette = palette });
    }

    [RelayCommand]
    public void SelectDirection(TrafficDirectionFilter filter)
    {
        SelectedDirection = filter;
        RebuildChartOptionChoices();
    }

    [RelayCommand]
    public void SelectChartStyle(ChartStyleMode style)
    {
        SelectedChartStyle = style;
        RebuildChartOptionChoices();
    }

    [RelayCommand]
    public void ToggleDemoMode()
    {
        IsDemoMode = !IsDemoMode;
        RefreshDataViews();
    }

    [RelayCommand]
    public void RefreshStatus()
    {
        RefreshAdapters();
        RebuildInterfaceChoices();
        RefreshDataViews();
        OnPropertyChanged(nameof(HomeConnectionSummary));
    }

    [RelayCommand]
    public void OpenOnboarding()
    {
        OnboardingConsentChecked = settings.CollectionConsentGranted;
        OnboardingAutoStartChecked = settings.AutoStartEnabled;
        OnboardingUpdateCheckChecked = settings.UpdateCheckEnabled;
        IsOnboardingOpen = true;
    }

    [RelayCommand]
    public void SkipOnboarding()
    {
        IsOnboardingOpen = false;
        settings = settingsStore.Update(s => s with { OnboardingCompleted = true });
    }

    [RelayCommand]
    public void SaveOnboarding()
    {
        // Note: Saving preferences records user intent cleanly without launching any unimplemented collector/auto-start.
        IsOnboardingOpen = false;
        settings = settingsStore.Update(s => s with
        {
            OnboardingCompleted = true,
            CollectionConsentGranted = OnboardingConsentChecked,
            AutoStartEnabled = OnboardingAutoStartChecked,
            UpdateCheckEnabled = OnboardingUpdateCheckChecked,
            PerAppMonitoringEnabled = false,
            DesktopWidgetEnabled = false,
            AutomaticUpdateInstall = false
        });
        OnPropertyChanged(nameof(SettingsCollectionConsentText));
        ShowToast(L.Get("Onboarding.SavedNotice"));
    }

    [RelayCommand]
    public void DismissToast() => IsToastVisible = false;

    public void SaveWindowPlacement(WindowPlacement placement)
    {
        settings = settingsStore.Update(s => s with { MainWindowPlacement = placement });
    }

    public void OnSystemThemeChanged()
    {
        ThemeService.ApplyPalette(SelectedAccentPalette);
        PaletteVersion++;
    }

    public void ShowToast(string message)
    {
        ToastMessage = message;
        IsToastVisible = true;
    }

    partial void OnSelectedLanguageChanged(LanguageOption? value)
    {
        if (value is null || string.Equals(value.Code, L.LanguageCode, StringComparison.OrdinalIgnoreCase))
            return;

        L.SetLanguage(value.Code);
        settings = settingsStore.Update(s => s with { LanguageCode = value.Code });
    }

    partial void OnReduceAnimationsChanged(bool value)
    {
        settings = settingsStore.Update(s => s with { ReduceAnimations = value });
    }

    partial void OnAutoUnitsEnabledChanged(bool value)
    {
        settings = settingsStore.Update(s => s with { AutoUnitsEnabled = value });
        RefreshDataViews();
        OnPropertyChanged(nameof(LocalePreview));
        OnPropertyChanged(nameof(DownloadRateText));
        OnPropertyChanged(nameof(UploadRateText));
        OnPropertyChanged(nameof(TodayTotalText));
    }

    partial void OnSelectedPeriodChanged(PeriodChoice? value)
    {
        IsCustomPeriodSelected = value?.Period == StatsPeriod.Custom;
        RefreshStatsView();
    }

    partial void OnAppSearchQueryChanged(string value) => ApplyAppsFilterAndSort();
    partial void OnSelectedAppSortChanged(AppSortChoice? value) => ApplyAppsFilterAndSort();
    partial void OnSelectedAppRowChanged(AppRowView? value) => OnPropertyChanged(nameof(HasSelectedApp));

    private void RefreshAdapters()
    {
        try
        {
            var all = networkMonitor.ReadInterfaces();
            physicalInterfaces = all
                .Where(i => string.Equals(i.Status, "Up", StringComparison.OrdinalIgnoreCase) &&
                            i.IsPhysicalByEngine)
                .ToList();
            activeAdapterCount = physicalInterfaces.Count;
            var primary = networkMonitor.SelectPrimary(all, settings.PreferredInterfaceId);
            primaryAdapterName = primary?.Name ?? (physicalInterfaces.Count > 0 ? physicalInterfaces[0].Name : string.Empty);
        }
        catch
        {
            physicalInterfaces = [];
            activeAdapterCount = 0;
            primaryAdapterName = string.Empty;
        }
    }

    private void RefreshDataViews()
    {
        RefreshHomeView();
        RefreshStatsView();
        RefreshAppsView();
        RefreshBudgetsView();

        OnPropertyChanged(nameof(SplitHasData));
        OnPropertyChanged(nameof(SplitCenterLabel));
        OnPropertyChanged(nameof(HomeDownloadShareText));
        OnPropertyChanged(nameof(HomeUploadShareText));
        OnPropertyChanged(nameof(TodayTotalText));
        OnPropertyChanged(nameof(DownloadRateText));
        OnPropertyChanged(nameof(UploadRateText));
        OnPropertyChanged(nameof(ShowAppsEmptyState));
        OnPropertyChanged(nameof(ShowBudgetsEmptyState));
        OnPropertyChanged(nameof(ShowStatsEmptyState));
    }

    private void RefreshHomeView()
    {
        if (!IsDemoMode)
        {
            HomeChartPoints = [];
            HomeDownloadTotal = 0;
            HomeUploadTotal = 0;
            return;
        }

        var pts = DemoDataProvider.GetTrafficSeries(StatsPeriod.Today);
        HomeChartPoints = pts;
        HomeDownloadTotal = pts.Sum(p => p.DownloadBytes);
        HomeUploadTotal = pts.Sum(p => p.UploadBytes);
    }

    private void RefreshStatsView()
    {
        StatRows.Clear();
        if (!IsDemoMode)
        {
            StatsChartPoints = [];
            StatsTotalText = "—";
            StatsDownloadText = "—";
            StatsUploadText = "—";
            StatsPeakText = "—";
            StatsAverageText = "—";
            OnPropertyChanged(nameof(ShowStatsEmptyState));
            return;
        }

        var period = SelectedPeriod?.Period ?? StatsPeriod.Last7Days;
        var pts = DemoDataProvider.GetTrafficSeries(period);
        StatsChartPoints = pts;

        var totalDl = pts.Sum(p => p.DownloadBytes);
        var totalUl = pts.Sum(p => p.UploadBytes);
        var total = totalDl + totalUl;
        var peak = pts.Count > 0 ? pts.Max(p => p.TotalBytes) : 0;
        var avg = pts.Count > 0 ? total / pts.Count : 0;

        StatsTotalText = FormatService.FormatBytes(total, AutoUnitsEnabled);
        StatsDownloadText = FormatService.FormatBytes(totalDl, AutoUnitsEnabled);
        StatsUploadText = FormatService.FormatBytes(totalUl, AutoUnitsEnabled);
        StatsPeakText = FormatService.FormatBytes(peak, AutoUnitsEnabled);
        StatsAverageText = FormatService.FormatBytes(avg, AutoUnitsEnabled);

        foreach (var p in pts)
        {
            StatRows.Add(new StatTableRowView(
                p.Label,
                FormatService.FormatBytes(p.DownloadBytes, AutoUnitsEnabled),
                FormatService.FormatBytes(p.UploadBytes, AutoUnitsEnabled),
                FormatService.FormatBytes(p.TotalBytes, AutoUnitsEnabled),
                IsDemo: true));
        }
        OnPropertyChanged(nameof(ShowStatsEmptyState));
    }

    private void RefreshAppsView()
    {
        TopAppsPreview.Clear();
        rawDemoApps = IsDemoMode ? DemoDataProvider.GetSampleApplications() : [];
        ApplyAppsFilterAndSort();

        foreach (var app in FilteredApps.Take(3))
            TopAppsPreview.Add(app);
    }

    private void ApplyAppsFilterAndSort()
    {
        FilteredApps.Clear();
        if (!IsDemoMode || rawDemoApps.Count == 0)
        {
            SelectedAppRow = null;
            OnPropertyChanged(nameof(ShowAppsEmptyState));
            return;
        }

        var q = AppSearchQuery?.Trim() ?? string.Empty;
        IEnumerable<ApplicationTrafficItem> items = rawDemoApps;
        if (!string.IsNullOrEmpty(q))
        {
            items = items.Where(a =>
                a.DisplayName.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                a.Category.Contains(q, StringComparison.OrdinalIgnoreCase));
        }

        items = (SelectedAppSort?.SortKey ?? "total") switch
        {
            "download" => items.OrderByDescending(a => a.DownloadBytes),
            "upload" => items.OrderByDescending(a => a.UploadBytes),
            "name" => items.OrderBy(a => a.DisplayName, StringComparer.OrdinalIgnoreCase),
            _ => items.OrderByDescending(a => a.TotalBytes)
        };

        var prevId = SelectedAppRow?.AppId;
        foreach (var a in items)
        {
            var initials = string.Concat(a.DisplayName.Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(2).Select(w => char.ToUpperInvariant(w[0])));
            FilteredApps.Add(new AppRowView(
                a.AppId,
                a.DisplayName,
                a.Category,
                initials,
                FormatService.FormatBytes(a.DownloadBytes, AutoUnitsEnabled),
                FormatService.FormatBytes(a.UploadBytes, AutoUnitsEnabled),
                FormatService.FormatBytes(a.TotalBytes, AutoUnitsEnabled),
                FormatService.FormatPercent(a.SharePercent),
                a.SharePercent,
                a.DownloadBytes,
                a.UploadBytes,
                a.SparklineSamples,
                IsDemo: true));
        }

        SelectedAppRow = FilteredApps.FirstOrDefault(x => x.AppId == prevId) ?? FilteredApps.FirstOrDefault();
        OnPropertyChanged(nameof(ShowAppsEmptyState));
    }

    private void RefreshBudgetsView()
    {
        BudgetCards.Clear();
        if (!IsDemoMode)
        {
            OnPropertyChanged(nameof(ShowBudgetsEmptyState));
            return;
        }

        foreach (var b in DemoDataProvider.GetSampleBudgets())
        {
            var periodLabel = b.Period switch
            {
                BudgetPeriodKind.Daily => L.Get("Budgets.Period.Daily"),
                BudgetPeriodKind.Weekly => L.Get("Budgets.Period.Weekly"),
                _ => L.Get("Budgets.Period.Monthly")
            };
            BudgetCards.Add(new BudgetCardView(
                b.Name,
                periodLabel,
                FormatService.FormatBytes(b.UsedBytes, AutoUnitsEnabled),
                FormatService.FormatBytes(b.LimitBytes, AutoUnitsEnabled),
                FormatService.FormatBytes(b.RemainingBytes, AutoUnitsEnabled),
                FormatService.FormatPercent(b.AlertThresholdPercent),
                FormatService.FormatBytes(b.ForecastBytes, AutoUnitsEnabled),
                b.IsWarning ? L.Get("Budgets.Status.Warning") : L.Get("Budgets.Status.Ok"),
                b.UsagePercent,
                b.IsWarning,
                IsDemo: true));
        }
        OnPropertyChanged(nameof(ShowBudgetsEmptyState));
    }

    private void RebuildLocalizedChoices()
    {
        RebuildThemeAndPaletteChoices();
        RebuildChartOptionChoices();
        RebuildInterfaceChoices();

        var curPeriod = SelectedPeriod?.Period ?? StatsPeriod.Last7Days;
        PeriodChoices.Clear();
        PeriodChoices.Add(new(StatsPeriod.Today, L.Get("Statistics.Period.Today")));
        PeriodChoices.Add(new(StatsPeriod.Yesterday, L.Get("Statistics.Period.Yesterday")));
        PeriodChoices.Add(new(StatsPeriod.Last7Days, L.Get("Statistics.Period.Last7Days")));
        PeriodChoices.Add(new(StatsPeriod.Last30Days, L.Get("Statistics.Period.Last30Days")));
        PeriodChoices.Add(new(StatsPeriod.CurrentMonth, L.Get("Statistics.Period.CurrentMonth")));
        PeriodChoices.Add(new(StatsPeriod.PreviousMonth, L.Get("Statistics.Period.PreviousMonth")));
        PeriodChoices.Add(new(StatsPeriod.CurrentYear, L.Get("Statistics.Period.CurrentYear")));
        PeriodChoices.Add(new(StatsPeriod.PreviousYear, L.Get("Statistics.Period.PreviousYear")));
        PeriodChoices.Add(new(StatsPeriod.AllHistory, L.Get("Statistics.Period.AllHistory")));
        PeriodChoices.Add(new(StatsPeriod.Custom, L.Get("Statistics.Period.Custom")));
        SelectedPeriod = PeriodChoices.FirstOrDefault(p => p.Period == curPeriod) ?? PeriodChoices[2];

        var curSort = SelectedAppSort?.SortKey ?? "total";
        AppSortChoices.Clear();
        AppSortChoices.Add(new("total", L.Get("Applications.Sort.Total")));
        AppSortChoices.Add(new("download", L.Get("Applications.Sort.Download")));
        AppSortChoices.Add(new("upload", L.Get("Applications.Sort.Upload")));
        AppSortChoices.Add(new("name", L.Get("Applications.Sort.Name")));
        SelectedAppSort = AppSortChoices.FirstOrDefault(s => s.SortKey == curSort) ?? AppSortChoices[0];
    }

    private void RebuildThemeAndPaletteChoices()
    {
        ThemeChoices.Clear();
        ThemeChoices.Add(new(AppThemeMode.System, L.Get("Settings.Theme.System"), SelectedThemeMode == AppThemeMode.System));
        ThemeChoices.Add(new(AppThemeMode.Light, L.Get("Settings.Theme.Light"), SelectedThemeMode == AppThemeMode.Light));
        ThemeChoices.Add(new(AppThemeMode.Dark, L.Get("Settings.Theme.Dark"), SelectedThemeMode == AppThemeMode.Dark));

        PaletteChoices.Clear();
        foreach (var (id, key) in new[]
        {
            (AccentPaletteId.TurquoiseIndigo, "Settings.Palette.TurquoiseIndigo"),
            (AccentPaletteId.Indigo, "Settings.Palette.Indigo"),
            (AccentPaletteId.Blue, "Settings.Palette.Blue"),
            (AccentPaletteId.Emerald, "Settings.Palette.Emerald")
        })
        {
            var c = ThemeService.GetPaletteColors(id);
            PaletteChoices.Add(new(id, L.Get(key), new SolidColorBrush(c.Primary), new SolidColorBrush(c.Secondary), SelectedAccentPalette == id));
        }
    }

    private void RebuildChartOptionChoices()
    {
        DirectionChoices.Clear();
        DirectionChoices.Add(new(TrafficDirectionFilter.Total, L.Get("Metric.Total"), SelectedDirection == TrafficDirectionFilter.Total));
        DirectionChoices.Add(new(TrafficDirectionFilter.Download, L.Get("Metric.Download"), SelectedDirection == TrafficDirectionFilter.Download));
        DirectionChoices.Add(new(TrafficDirectionFilter.Upload, L.Get("Metric.Upload"), SelectedDirection == TrafficDirectionFilter.Upload));

        ChartStyleChoices.Clear();
        ChartStyleChoices.Add(new(ChartStyleMode.Area, L.Get("Statistics.ChartStyle.Area"), SelectedChartStyle == ChartStyleMode.Area));
        ChartStyleChoices.Add(new(ChartStyleMode.Line, L.Get("Statistics.ChartStyle.Line"), SelectedChartStyle == ChartStyleMode.Line));
        ChartStyleChoices.Add(new(ChartStyleMode.Bar, L.Get("Statistics.ChartStyle.Bar"), SelectedChartStyle == ChartStyleMode.Bar));
    }

    private void RebuildInterfaceChoices()
    {
        var prevId = SelectedInterface?.Id;
        InterfaceChoices.Clear();
        InterfaceChoices.Add(new(null, L.Get("Common.AllInterfaces")));
        foreach (var iface in physicalInterfaces)
        {
            InterfaceChoices.Add(new(iface.Id, iface.Name));
        }
        SelectedInterface = InterfaceChoices.FirstOrDefault(i => i.Id == prevId) ?? InterfaceChoices[0];
    }
}
