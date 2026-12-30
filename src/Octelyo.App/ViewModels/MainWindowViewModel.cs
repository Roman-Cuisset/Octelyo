using System.Collections.ObjectModel;
using Avalonia.Media.Imaging;
using Avalonia.Media;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Octelyo.Abstractions;
using Octelyo.App.Services;
using Octelyo.Engine;
using Octelyo.Localization;

namespace Octelyo.App.ViewModels;

public sealed record ThemeChoice(AppThemeMode Mode, string Label, bool IsSelected);
public sealed record PaletteChoice(AccentPaletteId Palette, string Label, IBrush PrimaryBrush, IBrush SecondaryBrush, bool IsSelected);
public sealed record UnitSystemChoice(UnitSystem System, string Label);
public sealed record PeriodChoice(StatsPeriod Period, string Label);
public sealed record DirectionChoice(TrafficDirectionFilter Filter, string Label, bool IsSelected);
public sealed record ChartStyleChoice(ChartStyleMode Style, string Label, bool IsSelected);
public sealed record AppSortChoice(string SortKey, string Label);
public sealed record InterfaceChoice(string? Id, string Label, bool IsAllDetected = false);
public sealed record StatTableRowView(string PeriodLabel, string DownloadText, string UploadText, string TotalText, string StatusText, bool IsGap, bool IsDemo);
public sealed partial class InterfaceListRowView : ObservableObject
{
    public string Id { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string Description { get; init; } = string.Empty;
    public string Status { get; init; } = string.Empty;
    public string ClassificationLabel { get; init; } = string.Empty;
    public string InclusionLabel { get; init; } = string.Empty;
    public string ReasonLabel { get; init; } = string.Empty;
    public bool IsIncluded { get; init; }
    public bool IsPhysical { get; init; }

    [ObservableProperty]
    private bool isManuallySelected;
}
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
    bool IsDemo,
    string ExecutableName = "",
    string Publisher = "",
    Bitmap? IconBitmap = null,
    bool HasIcon = false,
    string TcpBreakdownText = "—",
    string UdpBreakdownText = "—",
    string LiveRateText = "—",
    bool RatesAvailable = false,
    bool IsSystemProcess = false,
    bool IsVpnProcess = false,
    bool IsUnidentified = false,
    bool IsHidden = false,
    bool IsPartial = false,
    string BadgeText = "",
    bool HasBadge = false,
    IReadOnlyList<TrafficChartPoint>? HistoryPoints = null)
{
    public bool HasHistory => HistoryPoints is { Count: > 0 };
    public bool HasExecutable => !string.IsNullOrWhiteSpace(ExecutableName);
    public bool HasPublisher => !string.IsNullOrWhiteSpace(Publisher);
    public bool ShowInitialsFallback => !HasIcon;
}
public sealed record BudgetCardView(
    string BudgetId,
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
    bool IsDemo,
    bool IsExceeded = false,
    bool IsEnabled = true,
    string PercentText = "",
    string RemainingLabel = "",
    string ResetDateText = "",
    string ScopeAndDirectionText = "",
    bool IsPartialData = false,
    string ToggleActionText = "")
{
    public bool IsNormal => IsEnabled && !IsWarning && !IsExceeded;
    public bool IsDisabled => !IsEnabled;
    public bool CanMutate => !IsDemo;
}

public sealed partial class MainWindowViewModel : ObservableObject, IDisposable
{
    private readonly IPlatformPaths paths;
    private readonly ISettingsStore settingsStore;
    private readonly INetworkMonitor networkMonitor;
    private readonly CollectorProcessManager collectorManager;
    private readonly LiveTrafficRateService localRateService = new();
    private readonly bool liveRuntimeEnabled;
    private readonly DispatcherTimer? liveTimer;

    private AppSettings settings;
    private List<NetworkInterfaceInfo> allDetectedInterfaces = [];
    private List<NetworkInterfaceInfo> physicalInterfaces = [];
    private int activeAdapterCount;
    private string primaryAdapterName = string.Empty;
    private bool autoCompactActive;
    private bool isWindowActive = true;
    private bool isPollingBusy;
    private bool suppressCollectionToggleHandler;
    private bool suppressPerAppToggleHandler;
    private bool suppressFilterRefreshHandlers;
    private bool isDisposed;
    private readonly EventHandler languageChangedHandler;
    private CancellationTokenSource? statsRefreshCts;
    private CancellationTokenSource? homeRefreshCts;
    private CancellationTokenSource? appsRefreshCts;
    private DateTimeOffset lastHistoryRefreshUtc = DateTimeOffset.MinValue;
    private DateTimeOffset lastAdapterRefreshUtc = DateTimeOffset.MinValue;
    private DateTimeOffset? lastObservedCollectorSuccessUtc;
    private DateTime? lastObservedDbWriteUtc;
    private bool isInitialDataLoading;
    private IReadOnlyList<ApplicationTrafficItem> rawDemoApps = [];
    private AppTrafficQueryResult? currentRealApps;
    private AppMonitoringStatusSnapshot? lastAppMonitoringSnapshot;
    private IReadOnlyDictionary<string, AppLiveRateSnapshot>? lastAppLiveRates;

    private CollectorIpcSnapshot? lastCollectorSnapshot;
    private StatsQueryResult? currentRealStats;
    private double liveDownloadBps;
    private double liveUploadBps;
    private bool liveRatesAvailable;
    private long realTodayDownload;
    private long realTodayUpload;
    private long realMonthTotal;
    private bool hasRealTodayData;
    private bool hasRealMonthData;
    private long dbBytes;
    private int dbTrackedInterfaces;
    private long dbStoredMinutes;
    private OctetLedgerImportPreview? pendingImportPreview;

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
    private UnitSystem selectedUnitSystem;

    [ObservableProperty]
    private UnitSystemChoice? selectedUnitSystemChoice;

    [ObservableProperty]
    private bool useBitsForRates;

    [ObservableProperty]
    private bool isCollectionEnabled;

    [ObservableProperty]
    private bool isManualInterfaceSelection;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DemoToggleLabel))]
    [NotifyPropertyChangedFor(nameof(CollectionStatusText))]
    [NotifyPropertyChangedFor(nameof(DownloadRateText))]
    [NotifyPropertyChangedFor(nameof(UploadRateText))]
    [NotifyPropertyChangedFor(nameof(TodayTotalText))]
    [NotifyPropertyChangedFor(nameof(MonthTotalText))]
    [NotifyPropertyChangedFor(nameof(DownloadRateHint))]
    [NotifyPropertyChangedFor(nameof(UploadRateHint))]
    [NotifyPropertyChangedFor(nameof(TodayTotalHint))]
    [NotifyPropertyChangedFor(nameof(MonthTotalHint))]
    [NotifyPropertyChangedFor(nameof(SplitCenterLabel))]
    [NotifyPropertyChangedFor(nameof(SplitHasData))]
    [NotifyPropertyChangedFor(nameof(ShowAppsEmptyState))]
    [NotifyPropertyChangedFor(nameof(ShowBudgetsEmptyState))]
    [NotifyPropertyChangedFor(nameof(ShowHomeBudgetsEmpty))]
    [NotifyPropertyChangedFor(nameof(CanCreateRealBudget))]
    [NotifyPropertyChangedFor(nameof(ShowStatsEmptyState))]
    [NotifyPropertyChangedFor(nameof(CanExportStats))]
    private bool isDemoMode;

    [ObservableProperty]
    private bool isOnboardingOpen;

    [ObservableProperty]
    private bool onboardingConsentChecked;

    [ObservableProperty]
    private bool onboardingAutoStartChecked;

    [ObservableProperty]
    private bool isAutoStartEnabled;

#pragma warning disable CA1822
    public bool IsAutoStartSupported => AutoStartService.IsSupported;
#pragma warning restore CA1822

    [ObservableProperty]
    private bool onboardingUpdateCheckChecked;

    [ObservableProperty]
    private string toastMessage = string.Empty;

    [ObservableProperty]
    private bool isToastVisible;

    [ObservableProperty]
    private PeriodChoice? selectedPeriod;

    [ObservableProperty]
    private DateTimeOffset? customStartDate = DateTimeOffset.Now.Date.AddDays(-6);

    [ObservableProperty]
    private DateTimeOffset? customEndDate = DateTimeOffset.Now.Date;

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
    private string statsGranularityLabel = string.Empty;

    [ObservableProperty]
    private string statsComparisonText = string.Empty;

    [ObservableProperty]
    private bool statsHasMissingData;

    [ObservableProperty]
    private bool isCustomPeriodSelected;

    [ObservableProperty]
    private string collectorDiagnosticText = string.Empty;

    [ObservableProperty]
    private bool isCollectorRunning;

    [ObservableProperty]
    private string importPreviewText = string.Empty;

    [ObservableProperty]
    private bool hasImportPreview;

    [ObservableProperty]
    private bool canConfirmImport;

    [ObservableProperty]
    private PeriodChoice? selectedAppPeriod;

    [ObservableProperty]
    private bool showHiddenApps;

    [ObservableProperty]
    private bool isPerAppMonitoringEnabled;

    [ObservableProperty]
    private AppMonitoringState currentAppMonitoringState = AppMonitoringState.Disabled;

    [ObservableProperty]
    private string appMonitoringBannerTitle = string.Empty;

    [ObservableProperty]
    private string appMonitoringBannerBody = string.Empty;

    [ObservableProperty]
    private bool isAppBannerWarning;

    [ObservableProperty]
    private bool isAppBannerInfo = true;

    [ObservableProperty]
    private bool showAppBanner;

    [ObservableProperty]
    private bool showAppOpenSettingsButton;

    [ObservableProperty]
    private IReadOnlyList<TrafficChartPoint> appTrendPoints = [];

    [ObservableProperty]
    private string appStatusDiagnosticText = string.Empty;

    [ObservableProperty]
    private string integrityStatusText = string.Empty;

    public MainWindowViewModel(
        IPlatformPaths paths,
        ISettingsStore settingsStore,
        INetworkMonitor networkMonitor,
        AppSettings initialSettings,
        bool allowAutoOnboarding = false,
        bool enableLiveRuntime = false)
    {
        this.paths = paths;
        this.settingsStore = settingsStore;
        this.networkMonitor = networkMonitor;
        this.liveRuntimeEnabled = enableLiveRuntime;
        collectorManager = new CollectorProcessManager(paths);
        settings = initialSettings;

        selectedSection = initialSettings.LastSection;
        selectedThemeMode = initialSettings.ThemeMode;
        selectedAccentPalette = initialSettings.AccentPalette;
        isSidebarCollapsed = initialSettings.SidebarCollapsed;
        reduceAnimations = initialSettings.ReduceAnimations;
        autoUnitsEnabled = initialSettings.AutoUnitsEnabled;
        selectedUnitSystem = initialSettings.UnitSystem;
        useBitsForRates = initialSettings.UseBitsForRates;
        isManualInterfaceSelection = initialSettings.ManualInterfaceSelection;

        suppressCollectionToggleHandler = true;
        isCollectionEnabled = initialSettings.CollectionConsentGranted;
        suppressCollectionToggleHandler = false;

        suppressPerAppToggleHandler = true;
        isPerAppMonitoringEnabled = initialSettings.PerAppMonitoringEnabled;
        suppressPerAppToggleHandler = false;

        InitializeM5SettingsState(initialSettings);
        InitializeM6DataState(initialSettings);

        // Pre-check consent and collector auto-start on a fresh first-run dialog ONLY
        // (persisted settings remain false and Windows startup is untouched until confirmed).
        onboardingConsentChecked = !initialSettings.OnboardingCompleted || initialSettings.CollectionConsentGranted;
        onboardingAutoStartChecked = AutoStartService.IsSupported &&
            (!initialSettings.OnboardingCompleted || (initialSettings.AutoStartEnabled && initialSettings.CollectionConsentGranted));
        isAutoStartEnabled = initialSettings.AutoStartEnabled && initialSettings.CollectionConsentGranted;
        onboardingUpdateCheckChecked = false;
        isOnboardingOpen = allowAutoOnboarding && !initialSettings.OnboardingCompleted;

        selectedLanguage = L.SupportedLanguages.FirstOrDefault(
            l => string.Equals(l.Code, L.LanguageCode, StringComparison.OrdinalIgnoreCase))
            ?? L.SupportedLanguages[0];

        Languages = new ObservableCollection<LanguageOption>(L.SupportedLanguages);
        ThemeChoices = new ObservableCollection<ThemeChoice>();
        PaletteChoices = new ObservableCollection<PaletteChoice>();
        UnitSystemChoices = new ObservableCollection<UnitSystemChoice>();
        PeriodChoices = new ObservableCollection<PeriodChoice>();
        DirectionChoices = new ObservableCollection<DirectionChoice>();
        ChartStyleChoices = new ObservableCollection<ChartStyleChoice>();
        InterfaceChoices = new ObservableCollection<InterfaceChoice>();
        DetectedInterfaces = new ObservableCollection<InterfaceListRowView>();
        AppSortChoices = new ObservableCollection<AppSortChoice>();
        StatRows = new ObservableCollection<StatTableRowView>();
        FilteredApps = new ObservableCollection<AppRowView>();
        TopAppsPreview = new ObservableCollection<AppRowView>();
        BudgetCards = new ObservableCollection<BudgetCardView>();

        languageChangedHandler = (_, _) =>
        {
            if (isDisposed) return;
            var matching = Languages.FirstOrDefault(
                l => string.Equals(l.Code, L.LanguageCode, StringComparison.OrdinalIgnoreCase));
            if (matching is not null && !ReferenceEquals(selectedLanguage, matching))
            {
                selectedLanguage = matching;
            }
            RebuildLocalizedChoices();
            if (liveRuntimeEnabled)
                _ = RefreshActiveSectionAsync();
            else
                RefreshDataViews();
            UpdateCollectorDiagnosticText();
            OnPropertyChanged(string.Empty);
        };
        L.LanguageChanged += languageChangedHandler;

        if (liveRuntimeEnabled)
        {
            // Show window immediately; load adapters, SQLite history, and collector IPC asynchronously
            // off the UI thread so startup never blocks on disk I/O or Windows IP Helper APIs.
            isInitialDataLoading = true;
            RebuildLocalizedChoices();
            UpdateCollectorDiagnosticText();

            liveTimer = new DispatcherTimer(GetPollingIntervalForSection(selectedSection), DispatcherPriority.Background, async (_, _) =>
            {
                await PollLiveMetricsAsync();
            });
            liveTimer.Start();
            _ = InitializeLiveCollectorAsync();
        }
        else
        {
            RefreshAdapters();
            RebuildLocalizedChoices();
            RefreshRealHistoryIfPresent();
            RefreshDataViews();
            UpdateCollectorDiagnosticText();
        }
    }

    public ObservableCollection<LanguageOption> Languages { get; }
    public ObservableCollection<ThemeChoice> ThemeChoices { get; }
    public ObservableCollection<PaletteChoice> PaletteChoices { get; }
    public ObservableCollection<UnitSystemChoice> UnitSystemChoices { get; }
    public ObservableCollection<PeriodChoice> PeriodChoices { get; }
    public ObservableCollection<DirectionChoice> DirectionChoices { get; }
    public ObservableCollection<ChartStyleChoice> ChartStyleChoices { get; }
    public ObservableCollection<InterfaceChoice> InterfaceChoices { get; }
    public ObservableCollection<InterfaceListRowView> DetectedInterfaces { get; }
    public ObservableCollection<AppSortChoice> AppSortChoices { get; }
    public ObservableCollection<StatTableRowView> StatRows { get; }
    public ObservableCollection<AppRowView> FilteredApps { get; }
    public ObservableCollection<AppRowView> TopAppsPreview { get; }
    public ObservableCollection<BudgetCardView> BudgetCards { get; }

    public AppSettings CurrentSettings => settings;
    public StatsQueryResult? CurrentRealStats => currentRealStats;
    public bool CanExportStats => !IsDemoMode && currentRealStats is { HasAnyData: true };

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

    public bool SplitHasData => (HomeDownloadTotal + HomeUploadTotal) > 0;
    public bool ShowAppsEmptyState => FilteredApps.Count == 0;
    public bool ShowBudgetsEmptyState => BudgetCards.Count == 0 && !IsBudgetFormOpen;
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
    public string CollectionStatusText
    {
        get
        {
            if (IsDemoMode) return L.Get("Home.Status.Demo");
            if (lastCollectorSnapshot?.State == CollectorState.Error) return L.Get("Collector.State.Error");
            if (IsCollectorRunning && (lastCollectorSnapshot?.IsCollecting ?? settings.CollectionConsentGranted))
                return L.Get("Collector.State.Running");
            if (!settings.CollectionConsentGranted) return L.Get("Collector.State.ConsentPending");
            return L.Get("Collector.State.Stopped");
        }
    }

    public string HomeConnectionLabel => L.Get("Home.Connection.Label");
    public string HomeConnectionSummary => activeAdapterCount <= 0
        ? L.Get("Home.Connection.None")
        : string.IsNullOrWhiteSpace(primaryAdapterName)
            ? L.FormatPlural("Home.Connection.Count", activeAdapterCount)
            : $"{primaryAdapterName} · {L.FormatPlural("Home.Connection.Count", activeAdapterCount)}";

    public string HomeKpiDownloadRate => L.Get("Home.Kpi.DownloadRate");
    public string HomeKpiUploadRate => L.Get("Home.Kpi.UploadRate");
    public string HomeKpiTodayTotal => L.Get("Home.Kpi.TodayTotal");
    public string HomeKpiMonthTotal => L.Get("Home.Kpi.MonthTotal");
    public string HomeKpiEngine => L.Get("Home.Kpi.Engine");

    public string DownloadRateText => IsDemoMode
        ? FormatService.FormatBytesPerSecond(DemoDataProvider.GetInstantRates().DownloadBps, AutoUnitsEnabled, SelectedUnitSystem, UseBitsForRates)
        : liveRatesAvailable
            ? FormatService.FormatBytesPerSecond(liveDownloadBps, AutoUnitsEnabled, SelectedUnitSystem, UseBitsForRates)
            : "—";

    public string UploadRateText => IsDemoMode
        ? FormatService.FormatBytesPerSecond(DemoDataProvider.GetInstantRates().UploadBps, AutoUnitsEnabled, SelectedUnitSystem, UseBitsForRates)
        : liveRatesAvailable
            ? FormatService.FormatBytesPerSecond(liveUploadBps, AutoUnitsEnabled, SelectedUnitSystem, UseBitsForRates)
            : "—";

    public string TodayTotalText => IsDemoMode
        ? FormatService.FormatBytes(HomeDownloadTotal + HomeUploadTotal, AutoUnitsEnabled, SelectedUnitSystem)
        : hasRealTodayData
            ? FormatService.FormatBytes(realTodayDownload + realTodayUpload, AutoUnitsEnabled, SelectedUnitSystem)
            : "—";

    public string MonthTotalText => IsDemoMode
        ? FormatService.FormatBytes((HomeDownloadTotal + HomeUploadTotal) * 18.4, AutoUnitsEnabled, SelectedUnitSystem)
        : hasRealMonthData
            ? FormatService.FormatBytes(realMonthTotal, AutoUnitsEnabled, SelectedUnitSystem)
            : "—";

    public string DownloadRateHint => IsDemoMode
        ? L.Get("Home.Kpi.DemoHint")
        : liveRatesAvailable ? L.Get("Home.Kpi.RateHint") : L.Get("Home.Kpi.RateUnavailable");

    public string UploadRateHint => IsDemoMode
        ? L.Get("Home.Kpi.DemoHint")
        : liveRatesAvailable ? L.Get("Home.Kpi.RateHint") : L.Get("Home.Kpi.RateUnavailable");

    public string TodayTotalHint => IsDemoMode ? L.Get("Home.Kpi.DemoHint") : L.Get("Home.Kpi.TodayHint");
    public string MonthTotalHint => IsDemoMode ? L.Get("Home.Kpi.DemoHint") : L.Get("Home.Kpi.MonthHint");

    public string SplitCenterLabel => SplitHasData
        ? FormatService.FormatPercent(HomeDownloadTotal / (HomeDownloadTotal + HomeUploadTotal) * 100.0)
        : "—";
    public string HomeDownloadShareText => SplitHasData
        ? FormatService.FormatBytes(HomeDownloadTotal, AutoUnitsEnabled, SelectedUnitSystem)
        : L.Get("Metric.NotMeasured");
    public string HomeUploadShareText => SplitHasData
        ? FormatService.FormatBytes(HomeUploadTotal, AutoUnitsEnabled, SelectedUnitSystem)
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
    public string StatsCustomFrom => L.Get("Statistics.CustomFrom");
    public string StatsCustomTo => L.Get("Statistics.CustomTo");
    public string StatsInterfaceLabel => L.Get("Statistics.Interface.Label");
    public string StatsDirectionLabel => L.Get("Statistics.Direction.Label");
    public string StatsChartStyleLabel => L.Get("Statistics.ChartStyle.Label");
    public string StatsExportLabel => L.Get("Statistics.Export.Label");
    public string StatsExportCsvLabel => L.Get("Statistics.Export.Csv");
    public string StatsExportJsonLabel => L.Get("Statistics.Export.Json");
    public string StatsExportTooltip => IsDemoMode ? L.Get("Statistics.Export.DemoBlocked") : L.Get("Statistics.Export.Tooltip");
    public string StatsMissingDataWarning => L.Get("Statistics.MissingDataWarning");
    public string StatsTableTitle => L.Get("Statistics.Table.Title");
    public string StatsColPeriod => L.Get("Statistics.Table.ColPeriod");
    public string StatsColDownload => L.Get("Statistics.Table.ColDownload");
    public string StatsColUpload => L.Get("Statistics.Table.ColUpload");
    public string StatsColTotal => L.Get("Statistics.Table.ColTotal");
    public string StatsColPrecision => L.Get("Statistics.Table.ColPrecision");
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
    public string ApplicationsShowHiddenLabel => L.Get("Applications.ShowHidden");
    public string ApplicationsOpenSettingsLabel => L.Get("Applications.OpenSettings");
    public string ApplicationsTrendTitle => L.Get("Applications.TrendTitle");
    public string ApplicationsPrivacyNote => L.Get("Applications.PrivacyNote");
    public string ApplicationsShareDenom => L.Get("Applications.Summary.ShareDenom");
    public string ApplicationsSummaryAttributedLabel => L.Get("Applications.Summary.Attributed");
    public string ApplicationsSummaryAttributedHint => L.Get("Applications.Summary.AttributedShort");
    public string ApplicationsSummaryGlobalRefLabel => L.Get("Applications.Summary.GlobalRef");
    public string ApplicationsSummaryGlobalShort => L.Get("Applications.Summary.GlobalShort");
    public string ApplicationsSummaryGlobalRefHint => L.Get("Applications.Summary.GlobalRefHint");
    public string ApplicationsSummaryVpnLabel => L.Get("Applications.Summary.VpnSeparate");
    public string ApplicationsSummaryVpnShort => L.Get("Applications.Summary.VpnShort");
    public string ApplicationsSummaryVpnHint => L.Get("Applications.Summary.VpnSeparateHint");
    public string ApplicationsSummaryUnidentifiedLabel => L.Get("Applications.Summary.Unidentified");
    public string ApplicationsSummaryUnidentifiedShort => L.Get("Applications.Summary.UnidentifiedShort");
    public string ApplicationsDetailProtocolsLabel => L.Get("Applications.Detail.Protocols");
    public string ApplicationsDetailTcpLabel => L.Get("Applications.Detail.Tcp");
    public string ApplicationsDetailUdpLabel => L.Get("Applications.Detail.Udp");
    public string ApplicationsDetailLiveRateLabel => L.Get("Applications.Detail.LiveRate");
    public string ApplicationsDetailHistoryLabel => L.Get("Applications.Detail.History");
    public string ApplicationsDetailExecutableLabel => L.Get("Applications.Detail.Executable");
    public string ApplicationsDetailPublisherLabel => L.Get("Applications.Detail.Publisher");
    public string ToggleSwitchOnText => L.Get("Common.On");
    public string ToggleSwitchOffText => L.Get("Common.Off");
    public string SettingsCollectionAuthorizedLabel => L.Get("Settings.Collection.AuthorizedLabel");
    public string SettingsCollectionActiveCollectorLabel => L.Get("Settings.Collection.ActiveCollectorLabel");
    public string SettingsCollectionAuthorizedValue => settings.CollectionConsentGranted ? L.Get("Common.On") : L.Get("Common.Off");
    public string SettingsCollectionActiveCollectorValue => IsCollectorRunning ? L.Get("Common.On") : L.Get("Common.Off");
    public string SelectedAppHideButtonLabel => SelectedAppRow is { IsHidden: true }
        ? L.Get("Applications.UnhideButton")
        : L.Get("Applications.HideButton");
    public bool CanHideSelectedApp => !IsDemoMode && SelectedAppRow is not null;
    public bool CanExportApps => !IsDemoMode && currentRealApps is { HasAnyData: true };
    public string AppsExportTooltip => IsDemoMode ? L.Get("Applications.Export.DemoBlocked") : L.Get("Applications.Export.Tooltip");
    public bool HasAppTrendData => AppTrendPoints.Count > 0;
    public bool HasAppGlobalReference => !IsDemoMode && currentRealApps?.GlobalPhysicalTotalBytes is not null;
    public bool HasAppVpnTraffic => !IsDemoMode && currentRealApps is { HasVpnProcessTraffic: true };
    public bool HasAppUnidentifiedTraffic => !IsDemoMode && currentRealApps is { UnidentifiedTotalBytes: > 0 };
    public string AppAttributedTotalText => IsDemoMode
        ? FormatService.FormatBytes(rawDemoApps.Sum(a => a.TotalBytes), AutoUnitsEnabled, SelectedUnitSystem)
        : currentRealApps is { HasAnyData: true } r
            ? FormatService.FormatBytes(r.AttributedTotalBytes, AutoUnitsEnabled, SelectedUnitSystem)
            : "—";
    public string AppGlobalReferenceText => currentRealApps?.GlobalPhysicalTotalBytes is long g
        ? FormatService.FormatBytes(g, AutoUnitsEnabled, SelectedUnitSystem)
        : "—";
    public string AppVpnSeparateText => currentRealApps is { VpnProcessTotalBytes: > 0 } r
        ? FormatService.FormatBytes(r.VpnProcessTotalBytes, AutoUnitsEnabled, SelectedUnitSystem)
        : "—";
    public string AppUnidentifiedText => currentRealApps is { UnidentifiedTotalBytes: > 0 } r
        ? FormatService.FormatBytes(r.UnidentifiedTotalBytes, AutoUnitsEnabled, SelectedUnitSystem)
        : "—";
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
    public string SettingsUnitSystemLabel => L.Get("Settings.UnitSystem.Label");
    public string SettingsUseBitsLabel => L.Get("Settings.UseBits.Label");
    public string SettingsUseBitsDesc => L.Get("Settings.UseBits.Desc");
    public string SettingsAutoStartLabel => L.Get("Settings.AutoStart.Label");
    public string SettingsAutoStartDesc => L.Get("Settings.AutoStart.Desc");
    public string SettingsUpdatesLabel => L.Get("Settings.Updates.Label");
    public string SettingsUpdatesDesc => L.Get("Settings.Updates.Desc");
    public string SettingsWidgetLabel => L.Get("Settings.Widget.Label");
    public string SettingsWidgetDesc => L.Get("Settings.Widget.Desc");
    public string SettingsReopenOnboarding => L.Get("Settings.ReopenOnboarding");

    public string SettingsCollectionStatusLabel => L.Get("Settings.Collection.StatusLabel");
    public string SettingsCollectionStatusBody => L.Get("Settings.Collection.StatusBody");
    public string SettingsCollectionEnableLabel => L.Get("Settings.Collection.EnableLabel");
    public string SettingsCollectionEnableDesc => L.Get("Settings.Collection.EnableDesc");
    public string SettingsCollectionSampleNow => L.Get("Settings.Collection.SampleNow");
    public string SettingsCollectionPerAppLabel => L.Get("Settings.Collection.PerAppLabel");
    public string SettingsCollectionPerAppDesc => L.Get("Settings.Collection.PerAppDesc");
    public string SettingsCollectionConsentLabel => L.Get("Settings.Collection.ConsentLabel");
    public string SettingsCollectionDiagnosticsLabel => L.Get("Settings.Collection.Diagnostics");
    public string SettingsCollectionInterfacesTitle => L.Get("Settings.Collection.InterfacesTitle");
    public string SettingsCollectionInterfacesNote => L.Get("Settings.Collection.InterfacesNote");
    public string SettingsCollectionManualMode => L.Get("Settings.Collection.ManualMode");
    public string SettingsCollectionConsentText => settings.CollectionConsentGranted
        ? L.Get("Settings.Collection.ConsentGranted")
        : L.Get("Settings.Collection.ConsentPending");

    public string SettingsDataDirLabel => L.Get("Settings.DataDir.Label");
    public string SettingsDataDbPathLabel => L.Get("Settings.Data.DbPath");
    public string SettingsDataDbStatsLabel => L.Get("Settings.Data.DbStats");
    public string SettingsDataDbStatsValue => L.Format("Settings.Data.DbStatsValue",
        FormatService.FormatBytes(dbBytes, AutoUnitsEnabled, SelectedUnitSystem),
        dbTrackedInterfaces,
        dbStoredMinutes);
    public string SettingsDataCheckIntegrity => L.Get("Settings.Data.CheckIntegrity");
    public string SettingsDataRetentionLabel => L.Get("Settings.Data.Retention");
    public string SettingsDataRetentionValue => L.Format("Settings.Data.RetentionValue", settings.RetentionRawDays);
    public string SettingsDataBackupNote => L.Get("Settings.Data.BackupNote");
    public string SettingsDataDemoNote => L.Get("Settings.Data.DemoNote");
    public string SettingsDataImportTitle => L.Get("Settings.Data.ImportTitle");
    public string SettingsDataImportNote => L.Get("Settings.Data.ImportNote");
    public string SettingsDataImportPickButton => L.Get("Settings.Data.ImportPickButton");
    public string SettingsDataImportConfirmButton => L.Get("Settings.Data.ImportConfirmButton");
    public string SettingsDataImportCancelButton => L.Get("Settings.Data.ImportCancelButton");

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
    public string OnboardingOptCollectionExplain => L.Get("Onboarding.Opt.CollectionExplain");
    public string OnboardingOptAutoStart => L.Get("Onboarding.Opt.AutoStart");
    public string OnboardingOptUpdates => L.Get("Onboarding.Opt.Updates");
    public string OnboardingDefaultsNote => L.Get("Onboarding.DefaultsNote");
    public string OnboardingSkipLabel => L.Get("Onboarding.Action.Skip");
    public string OnboardingSaveLabel => L.Get("Onboarding.Action.Save");

    public string EngineShortVersion => $"OctetLedger {OctetLedgerEngineInfo.PinnedTag}";
    public string EngineDiagnostic =>
        $"OctetLedger.Core {OctetLedgerEngineInfo.PinnedTag} ({OctetLedgerEngineInfo.PinnedCommit[..7]}) — schema v{OctetLedgerEngineInfo.SchemaVersion} · {OctetLedgerEngineInfo.ProductVersion}";
    public string DataDirectoryPath => paths.DataDirectory;
    public string DatabaseFilePath => paths.DatabasePath;
    public string LocalePreview =>
        $"{L.FormatDate(DateTimeOffset.Now)} · {FormatService.FormatBytes(1_294_531_072, AutoUnitsEnabled, SelectedUnitSystem)} · {FormatService.FormatBytesPerSecond(6_420_000, AutoUnitsEnabled, SelectedUnitSystem, UseBitsForRates)}";
#pragma warning restore CA1822

    public void SetWindowActive(bool active)
    {
        isWindowActive = active;
        if (liveTimer is null) return;

        if (active)
        {
            if (!liveTimer.IsEnabled) liveTimer.Start();
            _ = PollLiveMetricsAsync(forceHistoryRefresh: true);
        }
        else
        {
            // Suspend UI rate polling and animations when minimized or hidden.
            liveTimer.Stop();
        }
    }

    [RelayCommand]
    public void Navigate(AppSection section)
    {
        if (SelectedSection == section) return;
        SelectedSection = section;
        if (liveTimer is not null)
        {
            liveTimer.Interval = GetPollingIntervalForSection(section);
        }
        settings = settingsStore.Update(s => s with { LastSection = section });
        if (liveRuntimeEnabled)
        {
            _ = RefreshActiveSectionAsync();
        }
        else if (section is AppSection.Home or AppSection.Statistics or AppSection.Applications or AppSection.Budgets)
        {
            RefreshRealHistoryIfPresent();
            RefreshDataViews();
        }
    }

    private TimeSpan GetPollingIntervalForSection(AppSection section) => section switch
    {
        AppSection.Home => TimeSpan.FromSeconds(2),
        AppSection.Applications when settings.PerAppMonitoringEnabled => TimeSpan.FromSeconds(2),
        _ => TimeSpan.FromSeconds(5)
    };

    [RelayCommand]
    public void SelectSettingsCategory(SettingsCategory category)
    {
        SelectedSettingsCategory = category;
        if (category == SettingsCategory.Collection)
        {
            if (liveRuntimeEnabled)
                _ = RefreshAdaptersAsync();
            else
            {
                RefreshAdapters();
                RebuildInterfaceChoices();
            }
        }
        else if (category == SettingsCategory.Data)
        {
            if (liveRuntimeEnabled)
                _ = RefreshDbStatusOnlyAsync();
            else
                RefreshDbStatusOnly();
        }
    }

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
        WidgetSettingsChanged?.Invoke(settings);
    }

    [RelayCommand]
    public void SelectPalette(AccentPaletteId palette)
    {
        SelectedAccentPalette = palette;
        ThemeService.ApplyPalette(palette);
        PaletteVersion++;
        RebuildThemeAndPaletteChoices();
        settings = settingsStore.Update(s => s with { AccentPalette = palette });
        WidgetSettingsChanged?.Invoke(settings);
    }

    [RelayCommand]
    public void SelectDirection(TrafficDirectionFilter filter)
    {
        SelectedDirection = filter;
        RebuildChartOptionChoices();
        if (liveRuntimeEnabled) _ = RefreshStatsViewAsync();
        else RefreshStatsView();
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
    public async Task RefreshStatusAsync()
    {
        RefreshAdapters();
        RebuildInterfaceChoices();
        if (liveRuntimeEnabled)
        {
            await PollLiveMetricsAsync(forceHistoryRefresh: true);
        }
        else
        {
            RefreshRealHistoryIfPresent();
            RefreshDataViews();
        }
        OnPropertyChanged(nameof(HomeConnectionSummary));
    }

    [RelayCommand]
    public async Task SampleNowAsync()
    {
        if (liveRuntimeEnabled && await collectorManager.SampleNowAsync())
        {
            await PollLiveMetricsAsync(forceHistoryRefresh: true);
            return;
        }
        RefreshRealHistoryIfPresent();
        RefreshDataViews();
    }

    [RelayCommand]
    public void CheckDatabaseIntegrity()
    {
        if (!File.Exists(paths.DatabasePath))
        {
            IntegrityStatusText = L.Get("Metric.NotMeasured");
            return;
        }
        try
        {
            using var store = new OctetLedgerTrafficHistoryStore(paths.DatabasePath);
            var check = store.CheckIntegrity();
            IntegrityStatusText = check.IsHealthy
                ? L.Get("Settings.Data.IntegrityOk")
                : L.Format("Settings.Data.IntegrityFailed", string.Join("; ", check.Messages));
        }
        catch (Exception ex)
        {
            IntegrityStatusText = L.Format("Settings.Data.IntegrityFailed", ex.Message);
        }
    }

    public void PreviewImportFile(string sourceDatabasePath)
    {
        var preview = OctetLedgerHistoryImporter.Preview(sourceDatabasePath, paths.DatabasePath);
        pendingImportPreview = preview;
        HasImportPreview = true;
        CanConfirmImport = preview.IsValid;
        if (!preview.IsValid)
        {
            ImportPreviewText = L.Format("Settings.Data.ImportFailed", preview.Error ?? "Invalid source");
            return;
        }

        var lines = new List<string>
        {
            $"{Path.GetFileName(preview.SourcePath)} — schema v{preview.SourceSchemaVersion}, {preview.SourceInterfaces} interface(s)",
            $"+{preview.NewMinuteRowsToImport} minute(s), +{preview.NewDailyRowsToImport} day(s) | dup: {preview.ExactDuplicateMinutes + preview.ExactDuplicateDays} | conflict: {preview.ConflictingMinutes + preview.ConflictingDays} | ambiguous: {preview.AmbiguousOverlappingMinutes + preview.AmbiguousOverlappingDays}"
        };
        lines.AddRange(preview.Warnings);
        ImportPreviewText = string.Join(Environment.NewLine, lines);
    }

    [RelayCommand]
    public void ConfirmImport()
    {
        if (pendingImportPreview is null || !pendingImportPreview.IsValid) return;

        var result = OctetLedgerHistoryImporter.Import(
            pendingImportPreview.SourcePath,
            paths.DatabasePath,
            expectedSourceFingerprint: pendingImportPreview.SourceFingerprint);
        if (result.Succeeded)
        {
            ShowToast(L.Format("Settings.Data.ImportSuccess",
                result.ImportedMinutes, result.ImportedDailyRows, result.SkippedDuplicates, result.SkippedAmbiguous));
            HasImportPreview = false;
            CanConfirmImport = false;
            pendingImportPreview = null;
            ImportPreviewText = string.Empty;
            RefreshRealHistoryIfPresent();
            RefreshDataViews();
        }
        else
        {
            ShowToast(L.Format("Settings.Data.ImportFailed", result.Error ?? "Unknown error"));
        }
    }

    [RelayCommand]
    public void CancelImport()
    {
        pendingImportPreview = null;
        HasImportPreview = false;
        CanConfirmImport = false;
        ImportPreviewText = string.Empty;
    }

    [RelayCommand]
    public void OpenCollectionSettings()
    {
        SelectedSection = AppSection.Settings;
        SelectedSettingsCategory = SettingsCategory.Collection;
        RefreshAdapters();
        RebuildInterfaceChoices();
        UpdateAppStatusDiagnosticText();
    }

    [RelayCommand]
    public void ToggleHideSelectedApp()
    {
        if (IsDemoMode || SelectedAppRow is null) return;
        if (!File.Exists(paths.AppsDatabasePath)) return;

        var targetKey = SelectedAppRow.AppId;
        var nextHidden = !SelectedAppRow.IsHidden;
        try
        {
            using var store = new AppTrafficHistoryStore(paths.AppsDatabasePath);
            store.SetApplicationHidden(targetKey, nextHidden);
            RefreshAppsView();
        }
        catch (Exception ex)
        {
            ShowToast(ex.Message);
        }
    }

    public bool ExportAppsCsv(string destinationPath, bool allowOverwrite = true)
    {
        if (IsDemoMode)
        {
            ShowToast(L.Get("Applications.Export.DemoBlocked"));
            return false;
        }
        if (currentRealApps is null || !currentRealApps.HasAnyData)
        {
            ShowToast(L.Get("Applications.Empty"));
            return false;
        }
        try
        {
            TrafficExportService.WriteAppCsvFile(destinationPath, currentRealApps, allowOverwrite);
            ShowToast(L.Format("Statistics.Export.Saved", Path.GetFileName(destinationPath)));
            return true;
        }
        catch (Exception ex)
        {
            ShowToast(L.Format("Statistics.Export.Failed", ex.Message));
            return false;
        }
    }

    public bool ExportAppsJson(string destinationPath, bool allowOverwrite = true)
    {
        if (IsDemoMode)
        {
            ShowToast(L.Get("Applications.Export.DemoBlocked"));
            return false;
        }
        if (currentRealApps is null || !currentRealApps.HasAnyData)
        {
            ShowToast(L.Get("Applications.Empty"));
            return false;
        }
        try
        {
            TrafficExportService.WriteAppJsonFile(destinationPath, currentRealApps, allowOverwrite);
            ShowToast(L.Format("Statistics.Export.Saved", Path.GetFileName(destinationPath)));
            return true;
        }
        catch (Exception ex)
        {
            ShowToast(L.Format("Statistics.Export.Failed", ex.Message));
            return false;
        }
    }

    public bool ExportStatsCsv(string destinationPath, bool allowOverwrite = true)
    {
        if (IsDemoMode)
        {
            ShowToast(L.Get("Statistics.Export.DemoBlocked"));
            return false;
        }
        if (currentRealStats is null || !currentRealStats.HasAnyData)
        {
            ShowToast(L.Get("Statistics.Empty"));
            return false;
        }
        try
        {
            TrafficExportService.WriteCsvFile(destinationPath, currentRealStats, allowOverwrite);
            ShowToast(L.Format("Statistics.Export.Saved", Path.GetFileName(destinationPath)));
            return true;
        }
        catch (Exception ex)
        {
            ShowToast(L.Format("Statistics.Export.Failed", ex.Message));
            return false;
        }
    }

    public bool ExportStatsJson(string destinationPath, bool allowOverwrite = true)
    {
        if (IsDemoMode)
        {
            ShowToast(L.Get("Statistics.Export.DemoBlocked"));
            return false;
        }
        if (currentRealStats is null || !currentRealStats.HasAnyData)
        {
            ShowToast(L.Get("Statistics.Empty"));
            return false;
        }
        try
        {
            TrafficExportService.WriteJsonFile(destinationPath, currentRealStats, allowOverwrite);
            ShowToast(L.Format("Statistics.Export.Saved", Path.GetFileName(destinationPath)));
            return true;
        }
        catch (Exception ex)
        {
            ShowToast(L.Format("Statistics.Export.Failed", ex.Message));
            return false;
        }
    }

    [RelayCommand]
    public void ApplyManualInterfaceSelection()
    {
        var ids = DetectedInterfaces.Where(r => r.IsManuallySelected).Select(r => r.Id).ToArray();
        settings = settingsStore.Update(s => s with
        {
            ManualInterfaceSelection = IsManualInterfaceSelection,
            SelectedInterfaceIds = ids
        });
        RefreshAdapters();
        RefreshRealHistoryIfPresent();
        RefreshDataViews();
        if (liveRuntimeEnabled) _ = collectorManager.ReloadSettingsAsync();
    }

    [RelayCommand]
    public void OpenOnboarding()
    {
        OnboardingConsentChecked = settings.CollectionConsentGranted || !settings.OnboardingCompleted;
        OnboardingAutoStartChecked = AutoStartService.IsSupported &&
            (!settings.OnboardingCompleted || (settings.AutoStartEnabled && settings.CollectionConsentGranted));
        OnboardingUpdateCheckChecked = false;
        IsOnboardingOpen = true;
    }

    [RelayCommand]
    public void SkipOnboarding()
    {
        IsOnboardingOpen = false;
        settings = settingsStore.Update(s => s with { OnboardingCompleted = true });
        OnPropertyChanged(nameof(SettingsCollectionConsentText));
        OnPropertyChanged(nameof(CollectionStatusText));
    }

    private bool suppressAutoStartToggleHandler;

    partial void OnIsAutoStartEnabledChanged(bool value)
    {
        if (suppressAutoStartToggleHandler) return;
        if (!AutoStartService.IsSupported)
        {
            suppressAutoStartToggleHandler = true;
            IsAutoStartEnabled = false;
            suppressAutoStartToggleHandler = false;
            return;
        }
        if (value && !settings.CollectionConsentGranted)
        {
            suppressAutoStartToggleHandler = true;
            IsAutoStartEnabled = false;
            suppressAutoStartToggleHandler = false;
            ShowToast(L.Get("Settings.AutoStart.ConsentRequired"));
            return;
        }

        var result = AutoStartService.SetEnabled(
            value,
            settings.CollectionConsentGranted,
            dataDirectory: paths.DataDirectory,
            intervalSeconds: settings.CollectorIntervalSeconds);
        if (result.IsEnabled == value && result.Error is null)
        {
            settings = settingsStore.Update(s => s with { AutoStartEnabled = value });
        }
        else
        {
            suppressAutoStartToggleHandler = true;
            IsAutoStartEnabled = result.IsEnabled;
            suppressAutoStartToggleHandler = false;
            if (!string.IsNullOrWhiteSpace(result.Error))
            {
                ShowToast(result.Error);
            }
        }
    }

    [RelayCommand]
    public async Task SaveOnboardingAsync()
    {
        IsOnboardingOpen = false;
        var granted = OnboardingConsentChecked;
        var wantAutoStart = granted && OnboardingAutoStartChecked && AutoStartService.IsSupported;
        if (liveRuntimeEnabled)
        {
            if (wantAutoStart)
            {
                var autoRes = AutoStartService.SetEnabled(true, granted, dataDirectory: paths.DataDirectory, intervalSeconds: settings.CollectorIntervalSeconds);
                wantAutoStart = autoRes.IsEnabled;
            }
            else if (AutoStartService.IsSupported)
            {
                AutoStartService.SetEnabled(false, collectionConsentGranted: false);
            }
        }

        settings = settingsStore.Update(s => s with
        {
            OnboardingCompleted = true,
            CollectionConsentGranted = granted,
            AutoStartEnabled = wantAutoStart,
            UpdateCheckEnabled = false,     // Inactive in private beta builds until M8
            PerAppMonitoringEnabled = false, // Opt-in only (ETW privileges)
            DesktopWidgetEnabled = false,    // Disabled by default
            AutomaticUpdateInstall = false
        });

        suppressCollectionToggleHandler = true;
        IsCollectionEnabled = granted;
        suppressCollectionToggleHandler = false;
        suppressAutoStartToggleHandler = true;
        IsAutoStartEnabled = wantAutoStart;
        suppressAutoStartToggleHandler = false;

        OnPropertyChanged(nameof(SettingsCollectionConsentText));
        OnPropertyChanged(nameof(CollectionStatusText));

        if (liveRuntimeEnabled)
        {
            if (granted)
            {
                var ok = await collectorManager.EnsureStartedAsync(settings.CollectorIntervalSeconds);
                IsCollectorRunning = ok;
                ShowToast(ok ? L.Get("Onboarding.SavedWithStart") : L.Get("Settings.Collection.StartFailed"));
                if (ok)
                {
                    await collectorManager.SampleNowAsync();
                    await PollLiveMetricsAsync(forceHistoryRefresh: true);
                }
            }
            else
            {
                await collectorManager.PauseAsync();
                IsCollectorRunning = false;
                ShowToast(L.Get("Onboarding.SavedWithoutStart"));
            }
            UpdateCollectorDiagnosticText();
        }
        else
        {
            ShowToast(L.Get("Onboarding.SavedNotice"));
        }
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
        WidgetSettingsChanged?.Invoke(settings);
    }

    partial void OnSelectedAppPeriodChanged(PeriodChoice? value)
    {
        if (suppressFilterRefreshHandlers || value is null) return;
        if (liveRuntimeEnabled) _ = RefreshAppsViewAsync();
        else RefreshAppsView();
    }

    partial void OnShowHiddenAppsChanged(bool value)
    {
        ApplyAppsFilterAndSort();
    }

    partial void OnSelectedAppRowChanged(AppRowView? value)
    {
        OnPropertyChanged(nameof(HasSelectedApp));
        OnPropertyChanged(nameof(SelectedAppHideButtonLabel));
        OnPropertyChanged(nameof(CanHideSelectedApp));
    }

    partial void OnIsPerAppMonitoringEnabledChanged(bool value)
    {
        if (suppressPerAppToggleHandler) return;
        settings = settingsStore.Update(s => s with { PerAppMonitoringEnabled = value });
        if (liveRuntimeEnabled)
        {
            _ = ApplyPerAppToggleAsync(value);
        }
        else
        {
            ShowToast(L.Get(value ? "Settings.Collection.PerAppToggledOn" : "Settings.Collection.PerAppToggledOff"));
            RefreshAppsView();
            UpdateAppStatusDiagnosticText();
        }
    }

    private async Task ApplyPerAppToggleAsync(bool enabled)
    {
        await collectorManager.ReloadSettingsAsync();
        lastAppMonitoringSnapshot = await collectorManager.GetAppMonitoringStatusAsync();
        if (enabled && lastAppMonitoringSnapshot is { HasRequiredPrivileges: false })
        {
            ShowToast(L.Get("Applications.State.InsufficientPrivileges.Title"));
        }
        else
        {
            ShowToast(L.Get(enabled ? "Settings.Collection.PerAppToggledOn" : "Settings.Collection.PerAppToggledOff"));
        }
        RefreshAppsView();
        UpdateAppStatusDiagnosticText();
    }

    private void UpdateAppStatusDiagnosticText()
    {
        if (!settings.PerAppMonitoringEnabled)
        {
            AppStatusDiagnosticText = L.Get("Applications.State.Disabled.Title");
            return;
        }
        if (lastAppMonitoringSnapshot is { } s)
        {
            var stateLabel = GetAppStateTitle(s.State);
            AppStatusDiagnosticText = s.NativeErrorCode != 0
                ? $"{s.BackendName} · {stateLabel} (code {s.NativeErrorCode})"
                : $"{s.BackendName} · {stateLabel} · {s.TrackedApplications} app(s) · lost={s.EventsLost}";
            return;
        }
        AppStatusDiagnosticText = IsCollectorRunning
            ? L.Get("Applications.State.ActiveNoData.Title")
            : L.Get("Applications.State.CollectorStopped.Title");
    }

    private static string GetAppStateTitle(AppMonitoringState state) => state switch
    {
        AppMonitoringState.Disabled => L.Get("Applications.State.Disabled.Title"),
        AppMonitoringState.ActiveNoData => L.Get("Applications.State.ActiveNoData.Title"),
        AppMonitoringState.CollectorStopped => L.Get("Applications.State.CollectorStopped.Title"),
        AppMonitoringState.InsufficientPrivileges => L.Get("Applications.State.InsufficientPrivileges.Title"),
        AppMonitoringState.Partial => L.Get("Applications.State.Partial.Title"),
        AppMonitoringState.Unavailable => L.Get("Applications.State.Unavailable.Title"),
        AppMonitoringState.Error => L.Get("Applications.State.Error.Title"),
        _ => L.Get("Applications.Title")
    };

    partial void OnReduceAnimationsChanged(bool value)
    {
        settings = settingsStore.Update(s => s with { ReduceAnimations = value });
    }

    partial void OnAutoUnitsEnabledChanged(bool value)
    {
        settings = settingsStore.Update(s => s with { AutoUnitsEnabled = value });
        RefreshFormattedValues();
        WidgetSettingsChanged?.Invoke(settings);
    }

    partial void OnSelectedUnitSystemChoiceChanged(UnitSystemChoice? value)
    {
        if (value is null || value.System == SelectedUnitSystem) return;
        SelectedUnitSystem = value.System;
        settings = settingsStore.Update(s => s with { UnitSystem = value.System });
        RefreshFormattedValues();
        WidgetSettingsChanged?.Invoke(settings);
    }

    partial void OnUseBitsForRatesChanged(bool value)
    {
        settings = settingsStore.Update(s => s with { UseBitsForRates = value });
        RefreshFormattedValues();
        WidgetSettingsChanged?.Invoke(settings);
    }

    partial void OnIsCollectionEnabledChanged(bool value)
    {
        if (suppressCollectionToggleHandler) return;
        settings = settingsStore.Update(s => s with { CollectionConsentGranted = value });
        OnPropertyChanged(nameof(SettingsCollectionConsentText));
        OnPropertyChanged(nameof(CollectionStatusText));
        if (liveRuntimeEnabled)
        {
            _ = ApplyCollectionToggleAsync(value);
        }
    }

    partial void OnIsManualInterfaceSelectionChanged(bool value)
    {
        settings = settingsStore.Update(s => s with { ManualInterfaceSelection = value });
        RefreshAdapters();
        RefreshRealHistoryIfPresent();
        RefreshDataViews();
    }

    partial void OnSelectedPeriodChanged(PeriodChoice? value)
    {
        IsCustomPeriodSelected = value?.Period == StatsPeriod.Custom;
        if (suppressFilterRefreshHandlers) return;
        if (liveRuntimeEnabled) _ = RefreshStatsViewAsync();
        else RefreshStatsView();
    }

    partial void OnCustomStartDateChanged(DateTimeOffset? value)
    {
        if (suppressFilterRefreshHandlers) return;
        if (IsCustomPeriodSelected)
        {
            if (liveRuntimeEnabled) _ = RefreshStatsViewAsync();
            else RefreshStatsView();
        }
    }

    partial void OnCustomEndDateChanged(DateTimeOffset? value)
    {
        if (suppressFilterRefreshHandlers) return;
        if (IsCustomPeriodSelected)
        {
            if (liveRuntimeEnabled) _ = RefreshStatsViewAsync();
            else RefreshStatsView();
        }
    }

    partial void OnSelectedInterfaceChanged(InterfaceChoice? value)
    {
        if (suppressFilterRefreshHandlers) return;
        if (liveRuntimeEnabled) _ = RefreshStatsViewAsync();
        else RefreshStatsView();
    }

    partial void OnAppSearchQueryChanged(string value) => ApplyAppsFilterAndSort();
    partial void OnSelectedAppSortChanged(AppSortChoice? value) => ApplyAppsFilterAndSort();

    private async Task InitializeLiveCollectorAsync()
    {
        try
        {
            // Kick off initial adapter detection + active section SQLite load in parallel off the UI thread.
            var adaptersTask = RefreshAdaptersAsync();
            var sectionTask = RefreshActiveSectionAsync();

            var running = await collectorManager.IsRunningAsync();
            if (!running && settings.CollectionConsentGranted && settings.OnboardingCompleted)
            {
                running = await collectorManager.EnsureStartedAsync(settings.CollectorIntervalSeconds, skipRunningCheck: true, ct: CancellationToken.None);
            }
            if (isDisposed) return;
            IsCollectorRunning = running;

            await Task.WhenAll(adaptersTask, sectionTask);
            if (isDisposed) return;
            isInitialDataLoading = false;
            await PollLiveMetricsAsync(forceHistoryRefresh: false);
        }
        catch
        {
            isInitialDataLoading = false;
            // Collector startup errors are surfaced honestly in status.
        }
    }

    private async Task ApplyCollectionToggleAsync(bool enabled)
    {
        if (enabled)
        {
            var started = await collectorManager.EnsureStartedAsync(settings.CollectorIntervalSeconds);
            IsCollectorRunning = started;
            ShowToast(started ? L.Get("Settings.Collection.ToggledOn") : L.Get("Settings.Collection.StartFailed"));
            if (started)
            {
                await collectorManager.SampleNowAsync();
                await PollLiveMetricsAsync(forceHistoryRefresh: true);
            }
        }
        else
        {
            await collectorManager.PauseAsync();
            await collectorManager.RequestShutdownAsync();
            IsCollectorRunning = false;
            lastCollectorSnapshot = null;
            liveRatesAvailable = false;
            liveDownloadBps = 0;
            liveUploadBps = 0;
            ShowToast(L.Get("Settings.Collection.ToggledOff"));
        }
        UpdateCollectorDiagnosticText();
        OnPropertyChanged(nameof(CollectionStatusText));
        OnPropertyChanged(nameof(DownloadRateText));
        OnPropertyChanged(nameof(UploadRateText));
        OnPropertyChanged(nameof(DownloadRateHint));
        OnPropertyChanged(nameof(UploadRateHint));
    }

    private string lastDownloadRateText = "—";
    private string lastUploadRateText = "—";
    private string lastCollectionStatusText = string.Empty;
    private string lastDbStatsText = string.Empty;
    private bool lastLiveRatesAvailable;

    private async Task PollLiveMetricsAsync(bool forceHistoryRefresh = false)
    {
        if (isDisposed || isPollingBusy || !isWindowActive) return;
        isPollingBusy = true;
        try
        {
            // 1. Query collector IPC if running
            var snap = await collectorManager.GetStatusAsync();
            if (isDisposed) return;
            var prevRunning = IsCollectorRunning;
            lastCollectorSnapshot = snap;
            IsCollectorRunning = snap is not null;
            if (prevRunning != IsCollectorRunning)
            {
                OnPropertyChanged(nameof(SettingsCollectionAuthorizedValue));
                OnPropertyChanged(nameof(SettingsCollectionActiveCollectorValue));
            }

            if (snap is not null && settings.PerAppMonitoringEnabled)
            {
                lastAppMonitoringSnapshot = await collectorManager.GetAppMonitoringStatusAsync();
                if (IsApplicationsSelected && !IsDemoMode)
                {
                    var appRates = await collectorManager.GetAppLiveRatesAsync();
                    lastAppLiveRates = appRates?.ToDictionary(r => r.AppKey, StringComparer.Ordinal);
                }
            }
            else if (!settings.PerAppMonitoringEnabled && lastAppMonitoringSnapshot is not null)
            {
                lastAppMonitoringSnapshot = null;
                lastAppLiveRates = null;
            }
            UpdateAppStatusDiagnosticText();

            // 2. Periodically refresh cached network adapters off the UI thread (at most every 30s)
            if (allDetectedInterfaces.Count == 0 || (DateTimeOffset.UtcNow - lastAdapterRefreshUtc).TotalSeconds >= 30)
            {
                await RefreshAdaptersAsync();
                if (isDisposed) return;
            }

            // 3. Live instant rates (only queried when Home is visible so background tabs incur zero rate-polling IPC)
            if (snap is not null && IsHomeSelected && !IsDemoMode)
            {
                var rates = await collectorManager.GetLiveRatesAsync();
                if (isDisposed) return;
                if (rates is not null && rates.Count > 0 && allDetectedInterfaces.Count > 0)
                {
                    (liveDownloadBps, liveUploadBps, liveRatesAvailable) = LiveTrafficRateService.AggregateSelected(
                        rates, allDetectedInterfaces, settings.ManualInterfaceSelection, settings.SelectedInterfaceIds, settings.PreferredInterfaceId);
                }
            }
            else if (snap is null && IsHomeSelected && !IsDemoMode)
            {
                var ifaces = await Task.Run(() => networkMonitor.ReadInterfaces(includeFilterDuplicates: false));
                if (isDisposed) return;
                var rates = localRateService.Update(ifaces);
                (liveDownloadBps, liveUploadBps, liveRatesAvailable) = LiveTrafficRateService.AggregateSelected(
                    rates, ifaces, settings.ManualInterfaceSelection, settings.SelectedInterfaceIds, settings.PreferredInterfaceId);
            }

            // 4. Refresh SQLite history ONLY when data actually changed (collector wrote a new sample or DB file mtime changed)
            var nowUtc = DateTimeOffset.UtcNow;
            var collectorAdvanced = snap?.LastSuccessUtc is DateTimeOffset suc && suc != lastObservedCollectorSuccessUtc;
            var dbModified = false;
            if (!collectorAdvanced && (nowUtc - lastHistoryRefreshUtc).TotalSeconds >= 10)
            {
                try
                {
                    if (File.Exists(paths.DatabasePath))
                    {
                        var mtime = File.GetLastWriteTimeUtc(paths.DatabasePath);
                        if (mtime != lastObservedDbWriteUtc)
                        {
                            dbModified = true;
                            lastObservedDbWriteUtc = mtime;
                        }
                    }
                }
                catch { }
            }

            if (forceHistoryRefresh || collectorAdvanced || dbModified || (isInitialDataLoading && lastHistoryRefreshUtc == DateTimeOffset.MinValue))
            {
                if (snap?.LastSuccessUtc is DateTimeOffset sUtc)
                    lastObservedCollectorSuccessUtc = sUtc;
                try
                {
                    if (File.Exists(paths.DatabasePath))
                        lastObservedDbWriteUtc = File.GetLastWriteTimeUtc(paths.DatabasePath);
                }
                catch { }
                lastHistoryRefreshUtc = nowUtc;
                await RefreshActiveSectionAsync();
                if (isDisposed) return;
            }

            UpdateCollectorDiagnosticText();

            // Notify UI ONLY for properties whose rendered text actually changed.
            var curStatus = CollectionStatusText;
            if (!string.Equals(curStatus, lastCollectionStatusText, StringComparison.Ordinal))
            {
                lastCollectionStatusText = curStatus;
                OnPropertyChanged(nameof(CollectionStatusText));
            }
            var curDl = DownloadRateText;
            if (!string.Equals(curDl, lastDownloadRateText, StringComparison.Ordinal))
            {
                lastDownloadRateText = curDl;
                OnPropertyChanged(nameof(DownloadRateText));
            }
            var curUl = UploadRateText;
            if (!string.Equals(curUl, lastUploadRateText, StringComparison.Ordinal))
            {
                lastUploadRateText = curUl;
                OnPropertyChanged(nameof(UploadRateText));
            }
            if (liveRatesAvailable != lastLiveRatesAvailable)
            {
                lastLiveRatesAvailable = liveRatesAvailable;
                OnPropertyChanged(nameof(DownloadRateHint));
                OnPropertyChanged(nameof(UploadRateHint));
            }
            var curDb = SettingsDataDbStatsValue;
            if (!string.Equals(curDb, lastDbStatsText, StringComparison.Ordinal))
            {
                lastDbStatsText = curDb;
                OnPropertyChanged(nameof(SettingsDataDbStatsValue));
            }
        }
        catch
        {
            // Keep UI responsive on transient IPC/read failures.
        }
        finally
        {
            isPollingBusy = false;
        }
    }

    private async Task RefreshAdaptersAsync()
    {
        try
        {
            var detected = await Task.Run(() => networkMonitor.ReadInterfaces(includeFilterDuplicates: false).ToList());
            if (isDisposed) return;
            lastAdapterRefreshUtc = DateTimeOffset.UtcNow;
            ApplyAdaptersToUi(detected);
            RebuildInterfaceChoices();
            OnPropertyChanged(nameof(HomeConnectionSummary));
        }
        catch
        {
            // Keep existing cached adapters on transient OS error.
        }
    }

    private async Task RefreshDbStatusOnlyAsync()
    {
        if (!File.Exists(paths.DatabasePath))
        {
            dbBytes = 0;
            dbTrackedInterfaces = 0;
            dbStoredMinutes = 0;
            OnPropertyChanged(nameof(SettingsDataDbStatsValue));
            return;
        }
        try
        {
            var st = await Task.Run(() => OctetLedgerTrafficHistoryStore.ReadQuickStatus(paths.DatabasePath));
            if (isDisposed || st is null) return;
            dbBytes = st.DatabaseBytes;
            dbTrackedInterfaces = st.TrackedInterfaces;
            dbStoredMinutes = st.StoredMinutes;
            OnPropertyChanged(nameof(SettingsDataDbStatsValue));
        }
        catch { }
    }

    private Task RefreshActiveSectionAsync()
    {
        if (IsDemoMode)
        {
            RefreshDataViews();
            return Task.CompletedTask;
        }

        return SelectedSection switch
        {
            AppSection.Home => RefreshHomeAndSummaryAsync(),
            AppSection.Statistics => RefreshStatsViewAsync(),
            AppSection.Applications => RefreshAppsViewAsync(),
            AppSection.Budgets => RefreshBudgetsViewAsync(),
            AppSection.Settings => SelectedSettingsCategory == SettingsCategory.Data
                ? RefreshDbStatusOnlyAsync()
                : Task.CompletedTask,
            _ => RefreshHomeAndSummaryAsync()
        };
    }

    private async Task RefreshHomeAndSummaryAsync()
    {
        homeRefreshCts?.Cancel();
        homeRefreshCts?.Dispose();
        var cts = new CancellationTokenSource();
        homeRefreshCts = cts;
        var token = cts.Token;

        var dbPath = paths.DatabasePath;
        var budgetsPath = paths.BudgetsDatabasePath;
        var appsPath = paths.AppsDatabasePath;
        var currentSettings = settings;
        var culture = L.FormatCulture;

        if (!File.Exists(dbPath))
        {
            hasRealTodayData = false;
            hasRealMonthData = false;
            realTodayDownload = 0;
            realTodayUpload = 0;
            realMonthTotal = 0;
            HomeChartPoints = [];
            HomeDownloadTotal = 0;
            HomeUploadTotal = 0;
            NotifyHomeAndSummaryChanged();
            return;
        }

        try
        {
            var computed = await Task.Run(() =>
            {
                token.ThrowIfCancellationRequested();
                using var store = new OctetLedgerTrafficHistoryStore(dbPath);
                var st = OctetLedgerTrafficHistoryStore.ReadQuickStatus(dbPath);
                var nowUtc = DateTimeOffset.UtcNow;
                var manualIds = currentSettings.ManualInterfaceSelection ? currentSettings.SelectedInterfaceIds : null;

                var todayRes = TrafficStatisticsService.Compute(
                    store,
                    new StatsQueryRequest(StatsPeriod.Today, nowUtc, ManualInterfaceIds: manualIds),
                    TimeZoneInfo.Local,
                    culture);
                token.ThrowIfCancellationRequested();

                var monthRes = TrafficStatisticsService.Compute(
                    store,
                    new StatsQueryRequest(StatsPeriod.CurrentMonth, nowUtc, ManualInterfaceIds: manualIds),
                    TimeZoneInfo.Local,
                    culture);
                token.ThrowIfCancellationRequested();

                IReadOnlyList<BudgetEvaluation>? budgetEvals = null;
                if (File.Exists(budgetsPath))
                {
                    using var bStore = new BudgetStore(budgetsPath);
                    var defs = bStore.GetAllBudgets();
                    if (defs.Count > 0)
                    {
                        budgetEvals = BudgetEvaluationService.EvaluateAll(defs, store, nowUtc, TimeZoneInfo.Local, currentSettings);
                    }
                }

                return (st, todayRes, monthRes, budgetEvals);
            }, token);

            if (token.IsCancellationRequested || isDisposed || IsDemoMode) return;

            if (computed.st is { } st)
            {
                dbBytes = st.DatabaseBytes;
                dbTrackedInterfaces = st.TrackedInterfaces;
                dbStoredMinutes = st.StoredMinutes;
            }
            realTodayDownload = computed.todayRes.TotalDownloadBytes;
            realTodayUpload = computed.todayRes.TotalUploadBytes;
            hasRealTodayData = computed.todayRes.HasAnyData;
            realMonthTotal = computed.monthRes.TotalBytes;
            hasRealMonthData = computed.monthRes.HasAnyData;

            HomeChartPoints = computed.todayRes.ChartPoints;
            HomeDownloadTotal = computed.todayRes.TotalDownloadBytes;
            HomeUploadTotal = computed.todayRes.TotalUploadBytes;

            HomeBudgetCards.Clear();
            if (computed.budgetEvals is not null)
            {
                foreach (var e in computed.budgetEvals)
                {
                    if (e.Budget.IsEnabled && HomeBudgetCards.Count < 4)
                    {
                        HomeBudgetCards.Add(ToBudgetCardView(e));
                    }
                }
            }

            if (currentSettings.PerAppMonitoringEnabled && File.Exists(appsPath))
            {
                await RefreshAppsViewAsync();
            }

            NotifyHomeAndSummaryChanged();
        }
        catch (OperationCanceledException)
        {
            // Superseded by a newer refresh.
        }
        catch
        {
            // Keep UI honest and responsive on transient SQLite read error.
        }
    }

    private void NotifyHomeAndSummaryChanged()
    {
        OnPropertyChanged(nameof(SplitHasData));
        OnPropertyChanged(nameof(SplitCenterLabel));
        OnPropertyChanged(nameof(HomeDownloadShareText));
        OnPropertyChanged(nameof(HomeUploadShareText));
        OnPropertyChanged(nameof(TodayTotalText));
        OnPropertyChanged(nameof(MonthTotalText));
        OnPropertyChanged(nameof(DownloadRateText));
        OnPropertyChanged(nameof(UploadRateText));
        OnPropertyChanged(nameof(ShowHomeBudgetsEmpty));
        OnPropertyChanged(nameof(SettingsDataDbStatsValue));
    }

    private async Task RefreshStatsViewAsync()
    {
        if (IsDemoMode)
        {
            RefreshStatsView();
            return;
        }

        statsRefreshCts?.Cancel();
        statsRefreshCts?.Dispose();
        var cts = new CancellationTokenSource();
        statsRefreshCts = cts;
        var token = cts.Token;

        var dbPath = paths.DatabasePath;
        if (!File.Exists(dbPath))
        {
            RefreshStatsView();
            return;
        }

        var period = SelectedPeriod?.Period ?? StatsPeriod.Last7Days;
        var ifaceChoice = SelectedInterface;
        var direction = SelectedDirection;
        var customStart = CustomStartDate;
        var customEnd = CustomEndDate;
        var currentSettings = settings;
        var culture = L.FormatCulture;

        try
        {
            var result = await Task.Run(() =>
            {
                token.ThrowIfCancellationRequested();
                using var store = new OctetLedgerTrafficHistoryStore(dbPath);
                var req = new StatsQueryRequest(
                    period,
                    DateTimeOffset.UtcNow,
                    CustomStartLocal: customStart,
                    CustomEndLocal: customEnd,
                    SpecificInterfaceId: ifaceChoice?.IsAllDetected == true ? null : ifaceChoice?.Id,
                    ManualInterfaceIds: ifaceChoice?.Id is null && ifaceChoice?.IsAllDetected != true && currentSettings.ManualInterfaceSelection
                        ? currentSettings.SelectedInterfaceIds
                        : null,
                    IncludeAllInterfaces: ifaceChoice?.IsAllDetected == true,
                    Direction: direction);
                return TrafficStatisticsService.Compute(store, req, TimeZoneInfo.Local, culture);
            }, token);

            if (token.IsCancellationRequested || isDisposed || IsDemoMode) return;
            ApplyStatsResultToUi(result);
        }
        catch (OperationCanceledException)
        {
            // Superseded by a newer filter change.
        }
        catch
        {
            if (isDisposed) return;
            currentRealStats = null;
            StatsChartPoints = [];
            OnPropertyChanged(nameof(ShowStatsEmptyState));
            OnPropertyChanged(nameof(CanExportStats));
        }
    }

    private async Task RefreshAppsViewAsync()
    {
        if (IsDemoMode)
        {
            RefreshAppsView();
            return;
        }

        appsRefreshCts?.Cancel();
        appsRefreshCts?.Dispose();
        var cts = new CancellationTokenSource();
        appsRefreshCts = cts;
        var token = cts.Token;

        var dbPath = paths.DatabasePath;
        var appsPath = paths.AppsDatabasePath;
        var period = SelectedAppPeriod?.Period ?? StatsPeriod.Today;
        var currentSettings = settings;
        var culture = L.FormatCulture;
        var liveRates = lastAppLiveRates;
        var baseState = ResolveBaseAppMonitoringState();

        try
        {
            var computed = await Task.Run(() =>
            {
                token.ThrowIfCancellationRequested();
                long? globalRef = null;
                if (File.Exists(dbPath))
                {
                    try
                    {
                        using var globalStore = new OctetLedgerTrafficHistoryStore(dbPath);
                        var manualIds = currentSettings.ManualInterfaceSelection ? currentSettings.SelectedInterfaceIds : null;
                        var globalRes = TrafficStatisticsService.Compute(
                            globalStore,
                            new StatsQueryRequest(period, DateTimeOffset.UtcNow, ManualInterfaceIds: manualIds),
                            TimeZoneInfo.Local,
                            culture);
                        if (globalRes.HasAnyData) globalRef = globalRes.TotalBytes;
                    }
                    catch { }
                }

                token.ThrowIfCancellationRequested();
                AppTrafficQueryResult? appsRes = null;
                string? errorMsg = null;
                if (File.Exists(appsPath))
                {
                    try
                    {
                        using var appStore = new AppTrafficHistoryStore(appsPath);
                        appsRes = appStore.Query(period, DateTimeOffset.UtcNow, baseState, globalRef, liveRates, TimeZoneInfo.Local);
                    }
                    catch (Exception ex)
                    {
                        errorMsg = ex.Message;
                    }
                }
                return (appsRes, errorMsg);
            }, token);

            if (token.IsCancellationRequested || isDisposed || IsDemoMode) return;

            TopAppsPreview.Clear();
            rawDemoApps = [];
            if (computed.errorMsg is not null)
            {
                currentRealApps = null;
                CurrentAppMonitoringState = AppMonitoringState.Error;
                AppTrendPoints = [];
                AppMonitoringBannerTitle = L.Get("Applications.State.Error.Title");
                AppMonitoringBannerBody = L.Format("Applications.State.Error.Body", computed.errorMsg);
            }
            else if (computed.appsRes is not null)
            {
                currentRealApps = computed.appsRes;
                CurrentAppMonitoringState = computed.appsRes.State;
                AppTrendPoints = computed.appsRes.TrendPoints;
            }
            else
            {
                currentRealApps = null;
                CurrentAppMonitoringState = baseState;
                AppTrendPoints = [];
            }

            UpdateAppBanner(CurrentAppMonitoringState);
            ApplyAppsFilterAndSort();
            foreach (var app in FilteredApps.Where(a => !a.IsVpnProcess && !a.IsUnidentified && !a.IsHidden).Take(3))
            {
                TopAppsPreview.Add(app);
            }
            NotifyAppSummaryChanged();
        }
        catch (OperationCanceledException)
        {
            // Superseded.
        }
    }

    private async Task RefreshBudgetsViewAsync()
    {
        if (IsDemoMode)
        {
            RefreshBudgetsView();
            return;
        }

        var budgetsPath = paths.BudgetsDatabasePath;
        var dbPath = paths.DatabasePath;
        var currentSettings = settings;

        if (!File.Exists(budgetsPath))
        {
            BudgetCards.Clear();
            HomeBudgetCards.Clear();
            BudgetHistoryRows.Clear();
            OnPropertyChanged(nameof(ShowBudgetsEmptyState));
            OnPropertyChanged(nameof(ShowHomeBudgetsEmpty));
            OnPropertyChanged(nameof(HasBudgetHistory));
            return;
        }

        try
        {
            var computed = await Task.Run(() =>
            {
                using var bStore = new BudgetStore(budgetsPath);
                var defs = bStore.GetAllBudgets();
                IReadOnlyList<BudgetEvaluation> evals = [];
                if (defs.Count > 0)
                {
                    using OctetLedgerTrafficHistoryStore? tStore = File.Exists(dbPath)
                        ? new OctetLedgerTrafficHistoryStore(dbPath)
                        : null;
                    evals = BudgetEvaluationService.EvaluateAll(defs, tStore, DateTimeOffset.UtcNow, TimeZoneInfo.Local, currentSettings);
                }
                var history = bStore.GetHistory(20);
                return (evals, history);
            });

            if (isDisposed || IsDemoMode) return;

            BudgetCards.Clear();
            HomeBudgetCards.Clear();
            BudgetHistoryRows.Clear();

            foreach (var e in computed.evals)
            {
                var card = ToBudgetCardView(e);
                BudgetCards.Add(card);
                if (e.Budget.IsEnabled && HomeBudgetCards.Count < 4)
                {
                    HomeBudgetCards.Add(card);
                }
            }

            foreach (var h in computed.history)
            {
                var title = h.EventKind switch
                {
                    "exceeded" => $"{h.BudgetName} — {L.Format("Budgets.History.exceeded", h.ThresholdPercent ?? 100)}",
                    "threshold_reached" => $"{h.BudgetName} — {L.Format("Budgets.History.threshold_reached", h.ThresholdPercent ?? 0)}",
                    "period_reset" => $"{h.BudgetName} — {L.Get("Budgets.History.period_reset")}",
                    _ => $"{h.BudgetName} — {h.EventKind}"
                };
                var detail = $"{FormatService.FormatBytes(h.ConsumedBytes, AutoUnitsEnabled, SelectedUnitSystem)} / {FormatService.FormatBytes(h.LimitBytes, AutoUnitsEnabled, SelectedUnitSystem)}";
                var ts = L.FormatDate(h.CreatedUtc.ToLocalTime(), "g");
                BudgetHistoryRows.Add(new BudgetHistoryRowView(title, detail, ts, h.EventKind == "exceeded", h.IsPartialData));
            }
        }
        catch (Exception ex) when (ex is Microsoft.Data.Sqlite.SqliteException or InvalidDataException or IOException)
        {
            if (!isDisposed) ShowToast(ex.Message);
        }

        OnPropertyChanged(nameof(ShowBudgetsEmptyState));
        OnPropertyChanged(nameof(ShowHomeBudgetsEmpty));
        OnPropertyChanged(nameof(HasBudgetHistory));
    }

    private void RefreshAdapters()
    {
        try
        {
            var detected = networkMonitor.ReadInterfaces(includeFilterDuplicates: false).ToList();
            lastAdapterRefreshUtc = DateTimeOffset.UtcNow;
            ApplyAdaptersToUi(detected);
        }
        catch
        {
            allDetectedInterfaces = [];
            physicalInterfaces = [];
            activeAdapterCount = 0;
            primaryAdapterName = string.Empty;
            DetectedInterfaces.Clear();
        }
    }

    private void ApplyAdaptersToUi(List<NetworkInterfaceInfo> detected)
    {
        allDetectedInterfaces = detected;
        physicalInterfaces = allDetectedInterfaces
            .Where(i => string.Equals(i.Status, "Up", StringComparison.OrdinalIgnoreCase) &&
                        i.IsPhysicalByEngine)
            .ToList();
        activeAdapterCount = physicalInterfaces.Count;
        var primary = networkMonitor.SelectPrimary(allDetectedInterfaces, settings.PreferredInterfaceId);
        primaryAdapterName = primary?.Name ?? (physicalInterfaces.Count > 0 ? physicalInterfaces[0].Name : string.Empty);

        var described = OctetLedgerNetworkMonitor.DescribeInterfaces(
            allDetectedInterfaces,
            settings.ManualInterfaceSelection,
            settings.SelectedInterfaceIds,
            settings.PreferredInterfaceId);

        DetectedInterfaces.Clear();
        foreach (var d in described)
        {
            DetectedInterfaces.Add(new InterfaceListRowView
            {
                Id = d.Id,
                Name = d.Name,
                Description = d.Description,
                Status = d.Status switch
                {
                    "Up" => L.Get("Interface.Status.Up"),
                    "Down" => L.Get("Interface.Status.Down"),
                    _ => d.Status
                },
                ClassificationLabel = L.Get($"Interface.Class.{d.Classification}"),
                InclusionLabel = d.IsIncludedInTotal ? L.Get("Settings.Collection.Included") : L.Get("Settings.Collection.Excluded"),
                ReasonLabel = L.Get($"Interface.Reason.{d.ReasonCode}"),
                IsIncluded = d.IsIncludedInTotal,
                IsPhysical = d.IsPhysicalByEngine,
                IsManuallySelected = settings.SelectedInterfaceIds?.Contains(d.Id, StringComparer.OrdinalIgnoreCase)
                                     ?? d.IsIncludedInTotal
            });
        }
    }

    private void RefreshDbStatusOnly()
    {
        if (!File.Exists(paths.DatabasePath))
        {
            dbBytes = 0;
            dbTrackedInterfaces = 0;
            dbStoredMinutes = 0;
            OnPropertyChanged(nameof(SettingsDataDbStatsValue));
            return;
        }
        try
        {
            var st = OctetLedgerTrafficHistoryStore.ReadQuickStatus(paths.DatabasePath);
            if (st is not null)
            {
                dbBytes = st.DatabaseBytes;
                dbTrackedInterfaces = st.TrackedInterfaces;
                dbStoredMinutes = st.StoredMinutes;
                OnPropertyChanged(nameof(SettingsDataDbStatsValue));
            }
        }
        catch { }
    }

    private void RefreshRealHistoryIfPresent()
    {
        if (!File.Exists(paths.DatabasePath))
        {
            hasRealTodayData = false;
            hasRealMonthData = false;
            realTodayDownload = 0;
            realTodayUpload = 0;
            realMonthTotal = 0;
            currentRealStats = null;
            return;
        }

        try
        {
            using var store = new OctetLedgerTrafficHistoryStore(paths.DatabasePath);
            var st = store.GetStatus();
            dbBytes = st.DatabaseBytes;
            dbTrackedInterfaces = st.TrackedInterfaces;
            dbStoredMinutes = st.StoredMinutes;

            var nowUtc = DateTimeOffset.UtcNow;
            var manualIds = settings.ManualInterfaceSelection ? settings.SelectedInterfaceIds : null;

            var todayResult = TrafficStatisticsService.Compute(
                store,
                new StatsQueryRequest(StatsPeriod.Today, nowUtc, ManualInterfaceIds: manualIds),
                TimeZoneInfo.Local,
                L.FormatCulture);
            realTodayDownload = todayResult.TotalDownloadBytes;
            realTodayUpload = todayResult.TotalUploadBytes;
            hasRealTodayData = todayResult.HasAnyData;

            var monthResult = TrafficStatisticsService.Compute(
                store,
                new StatsQueryRequest(StatsPeriod.CurrentMonth, nowUtc, ManualInterfaceIds: manualIds),
                TimeZoneInfo.Local,
                L.FormatCulture);
            realMonthTotal = monthResult.TotalBytes;
            hasRealMonthData = monthResult.HasAnyData;

            if (!IsDemoMode)
            {
                HomeChartPoints = todayResult.ChartPoints;
                HomeDownloadTotal = todayResult.TotalDownloadBytes;
                HomeUploadTotal = todayResult.TotalUploadBytes;
            }
        }
        catch
        {
            // Corrupted DB is never deleted; errors remain visible in diagnostics.
        }
    }

    private void RefreshFormattedValues()
    {
        RefreshDataViews();
        OnPropertyChanged(nameof(LocalePreview));
        OnPropertyChanged(nameof(DownloadRateText));
        OnPropertyChanged(nameof(UploadRateText));
        OnPropertyChanged(nameof(TodayTotalText));
        OnPropertyChanged(nameof(MonthTotalText));
        OnPropertyChanged(nameof(SettingsDataDbStatsValue));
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
        OnPropertyChanged(nameof(MonthTotalText));
        OnPropertyChanged(nameof(DownloadRateText));
        OnPropertyChanged(nameof(UploadRateText));
        OnPropertyChanged(nameof(ShowAppsEmptyState));
        OnPropertyChanged(nameof(ShowBudgetsEmptyState));
        OnPropertyChanged(nameof(ShowStatsEmptyState));
        OnPropertyChanged(nameof(CanExportStats));
        OnPropertyChanged(nameof(StatsExportTooltip));
    }

    private void RefreshHomeView()
    {
        if (!IsDemoMode)
        {
            if (!hasRealTodayData)
            {
                HomeChartPoints = [];
                HomeDownloadTotal = 0;
                HomeUploadTotal = 0;
            }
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
        var period = SelectedPeriod?.Period ?? StatsPeriod.Last7Days;

        if (IsDemoMode)
        {
            currentRealStats = null;
            var pts = DemoDataProvider.GetTrafficSeries(period);
            StatsChartPoints = pts;
            StatsHasMissingData = false;
            StatsGranularityLabel = L.Get(period is StatsPeriod.Today or StatsPeriod.Yesterday
                ? "Statistics.Granularity.Hour"
                : period is StatsPeriod.CurrentYear or StatsPeriod.PreviousYear or StatsPeriod.AllHistory
                    ? "Statistics.Granularity.Month"
                    : "Statistics.Granularity.Day");
            StatsComparisonText = string.Empty;

            var totalDl = pts.Sum(p => p.DownloadBytes);
            var totalUl = pts.Sum(p => p.UploadBytes);
            var total = totalDl + totalUl;
            var peak = pts.Count > 0 ? pts.Max(p => p.TotalBytes) : 0;
            var avg = pts.Count > 0 ? total / pts.Count : 0;

            StatsTotalText = FormatService.FormatBytes(total, AutoUnitsEnabled, SelectedUnitSystem);
            StatsDownloadText = FormatService.FormatBytes(totalDl, AutoUnitsEnabled, SelectedUnitSystem);
            StatsUploadText = FormatService.FormatBytes(totalUl, AutoUnitsEnabled, SelectedUnitSystem);
            StatsPeakText = FormatService.FormatBytes(peak, AutoUnitsEnabled, SelectedUnitSystem);
            StatsAverageText = FormatService.FormatBytes(avg, AutoUnitsEnabled, SelectedUnitSystem);

            foreach (var p in pts)
            {
                StatRows.Add(new StatTableRowView(
                    p.Label,
                    FormatService.FormatBytes(p.DownloadBytes, AutoUnitsEnabled, SelectedUnitSystem),
                    FormatService.FormatBytes(p.UploadBytes, AutoUnitsEnabled, SelectedUnitSystem),
                    FormatService.FormatBytes(p.TotalBytes, AutoUnitsEnabled, SelectedUnitSystem),
                    L.Get("Statistics.Precision.Demo"),
                    IsGap: false,
                    IsDemo: true));
            }
            OnPropertyChanged(nameof(ShowStatsEmptyState));
            OnPropertyChanged(nameof(CanExportStats));
            return;
        }

        if (!File.Exists(paths.DatabasePath))
        {
            currentRealStats = null;
            StatsChartPoints = [];
            StatsTotalText = "—";
            StatsDownloadText = "—";
            StatsUploadText = "—";
            StatsPeakText = "—";
            StatsAverageText = "—";
            StatsGranularityLabel = string.Empty;
            StatsComparisonText = string.Empty;
            StatsHasMissingData = false;
            OnPropertyChanged(nameof(ShowStatsEmptyState));
            OnPropertyChanged(nameof(CanExportStats));
            return;
        }

        try
        {
            using var store = new OctetLedgerTrafficHistoryStore(paths.DatabasePath);
            var ifaceChoice = SelectedInterface;
            var req = new StatsQueryRequest(
                period,
                DateTimeOffset.UtcNow,
                CustomStartLocal: CustomStartDate,
                CustomEndLocal: CustomEndDate,
                SpecificInterfaceId: ifaceChoice?.IsAllDetected == true ? null : ifaceChoice?.Id,
                ManualInterfaceIds: ifaceChoice?.Id is null && ifaceChoice?.IsAllDetected != true && settings.ManualInterfaceSelection
                    ? settings.SelectedInterfaceIds
                    : null,
                IncludeAllInterfaces: ifaceChoice?.IsAllDetected == true,
                Direction: SelectedDirection);

            var result = TrafficStatisticsService.Compute(store, req, TimeZoneInfo.Local, L.FormatCulture);
            ApplyStatsResultToUi(result);
            return;
        }
        catch
        {
            currentRealStats = null;
            StatsChartPoints = [];
        }

        OnPropertyChanged(nameof(ShowStatsEmptyState));
        OnPropertyChanged(nameof(CanExportStats));
    }

    private void ApplyStatsResultToUi(StatsQueryResult result)
    {
        StatRows.Clear();
        currentRealStats = result;
        StatsChartPoints = result.ChartPoints;
        StatsHasMissingData = result.HasMissingData && result.HasAnyData;
        StatsGranularityLabel = L.Get($"Statistics.Granularity.{result.Granularity}");
        StatsComparisonText = result.Comparison?.PercentDeltaTotal is double pct
            ? L.Format("Statistics.Comparison.Label", FormatService.FormatSignedPercent(pct))
            : L.Get("Statistics.Comparison.Unavailable");

        StatsTotalText = result.HasAnyData ? FormatService.FormatBytes(result.TotalBytes, AutoUnitsEnabled, SelectedUnitSystem) : "—";
        StatsDownloadText = result.HasAnyData ? FormatService.FormatBytes(result.TotalDownloadBytes, AutoUnitsEnabled, SelectedUnitSystem) : "—";
        StatsUploadText = result.HasAnyData ? FormatService.FormatBytes(result.TotalUploadBytes, AutoUnitsEnabled, SelectedUnitSystem) : "—";
        StatsPeakText = result.HasAnyData ? FormatService.FormatBytes(result.PeakBucketBytes, AutoUnitsEnabled, SelectedUnitSystem) : "—";
        StatsAverageText = result.HasAnyData ? FormatService.FormatBytes(result.AverageBucketBytes, AutoUnitsEnabled, SelectedUnitSystem) : "—";

        if (result.HasAnyData)
        {
            foreach (var b in result.Buckets)
            {
                var statusText = b.IsGap
                    ? L.Get("Statistics.Precision.Gap")
                    : b.Precision switch
                    {
                        "daily_archives" => L.Get("Statistics.Precision.Archive"),
                        "mixed" => L.Get("Statistics.Precision.Mixed"),
                        "no_traffic" => L.Get("Statistics.Precision.NoTraffic"),
                        _ => L.Get("Statistics.Precision.Raw")
                    };

                StatRows.Add(new StatTableRowView(
                    b.Label,
                    b.IsGap ? "—" : FormatService.FormatBytes(b.BytesReceived, AutoUnitsEnabled, SelectedUnitSystem),
                    b.IsGap ? "—" : FormatService.FormatBytes(b.BytesSent, AutoUnitsEnabled, SelectedUnitSystem),
                    b.IsGap ? "—" : FormatService.FormatBytes(b.TotalBytes, AutoUnitsEnabled, SelectedUnitSystem),
                    statusText,
                    b.IsGap,
                    IsDemo: false));
            }
        }

        OnPropertyChanged(nameof(ShowStatsEmptyState));
        OnPropertyChanged(nameof(CanExportStats));
    }

    private void RefreshAppsView()
    {
        TopAppsPreview.Clear();
        if (IsDemoMode)
        {
            rawDemoApps = DemoDataProvider.GetSampleApplications();
            currentRealApps = null;
            CurrentAppMonitoringState = AppMonitoringState.Active;
            ShowAppBanner = false;
            ShowAppOpenSettingsButton = false;
            AppTrendPoints = DemoDataProvider.GetTrafficSeries(SelectedAppPeriod?.Period ?? StatsPeriod.Last7Days);
            ApplyAppsFilterAndSort();
            foreach (var app in FilteredApps.Take(3)) TopAppsPreview.Add(app);
            NotifyAppSummaryChanged();
            return;
        }

        rawDemoApps = [];
        var period = SelectedAppPeriod?.Period ?? StatsPeriod.Today;
        var baseState = ResolveBaseAppMonitoringState();
        long? globalRef = null;
        if (File.Exists(paths.DatabasePath))
        {
            try
            {
                using var globalStore = new OctetLedgerTrafficHistoryStore(paths.DatabasePath);
                var manualIds = settings.ManualInterfaceSelection ? settings.SelectedInterfaceIds : null;
                var globalRes = TrafficStatisticsService.Compute(
                    globalStore,
                    new StatsQueryRequest(period, DateTimeOffset.UtcNow, ManualInterfaceIds: manualIds),
                    TimeZoneInfo.Local,
                    L.FormatCulture);
                if (globalRes.HasAnyData) globalRef = globalRes.TotalBytes;
            }
            catch { }
        }

        if (File.Exists(paths.AppsDatabasePath))
        {
            try
            {
                using var appStore = new AppTrafficHistoryStore(paths.AppsDatabasePath);
                currentRealApps = appStore.Query(period, DateTimeOffset.UtcNow, baseState, globalRef, lastAppLiveRates, TimeZoneInfo.Local);
                CurrentAppMonitoringState = currentRealApps.State;
                AppTrendPoints = currentRealApps.TrendPoints;
            }
            catch (Exception ex)
            {
                currentRealApps = null;
                CurrentAppMonitoringState = AppMonitoringState.Error;
                AppTrendPoints = [];
                AppMonitoringBannerTitle = L.Get("Applications.State.Error.Title");
                AppMonitoringBannerBody = L.Format("Applications.State.Error.Body", ex.Message);
            }
        }
        else
        {
            currentRealApps = null;
            CurrentAppMonitoringState = baseState;
            AppTrendPoints = [];
        }

        UpdateAppBanner(CurrentAppMonitoringState);
        ApplyAppsFilterAndSort();

        foreach (var app in FilteredApps.Where(a => !a.IsVpnProcess && !a.IsUnidentified && !a.IsHidden).Take(3))
        {
            TopAppsPreview.Add(app);
        }

        NotifyAppSummaryChanged();
    }

    private AppMonitoringState ResolveBaseAppMonitoringState()
    {
        if (!OperatingSystem.IsWindows())
            return AppMonitoringState.Unavailable;
        if (!settings.PerAppMonitoringEnabled)
            return AppMonitoringState.Disabled;
        if (lastAppMonitoringSnapshot is { } snap)
            return snap.State;
        if (liveRuntimeEnabled && !IsCollectorRunning)
            return AppMonitoringState.CollectorStopped;
        if (!WindowsEtwAppTrafficCollector.CanStartKernelNetworkTrace(out _))
            return AppMonitoringState.InsufficientPrivileges;
        return AppMonitoringState.ActiveNoData;
    }

    private void UpdateAppBanner(AppMonitoringState state)
    {
        ShowAppOpenSettingsButton = state is AppMonitoringState.Disabled or AppMonitoringState.CollectorStopped or AppMonitoringState.InsufficientPrivileges;
        switch (state)
        {
            case AppMonitoringState.Disabled:
                ShowAppBanner = true;
                IsAppBannerInfo = true;
                IsAppBannerWarning = false;
                AppMonitoringBannerTitle = L.Get("Applications.State.Disabled.Title");
                AppMonitoringBannerBody = L.Get("Applications.State.Disabled.Body");
                break;
            case AppMonitoringState.ActiveNoData:
                ShowAppBanner = true;
                IsAppBannerInfo = true;
                IsAppBannerWarning = false;
                AppMonitoringBannerTitle = L.Get("Applications.State.ActiveNoData.Title");
                AppMonitoringBannerBody = L.Get("Applications.State.ActiveNoData.Body");
                break;
            case AppMonitoringState.CollectorStopped:
                ShowAppBanner = true;
                IsAppBannerInfo = false;
                IsAppBannerWarning = true;
                AppMonitoringBannerTitle = L.Get("Applications.State.CollectorStopped.Title");
                AppMonitoringBannerBody = L.Get("Applications.State.CollectorStopped.Body");
                break;
            case AppMonitoringState.InsufficientPrivileges:
                ShowAppBanner = true;
                IsAppBannerInfo = false;
                IsAppBannerWarning = true;
                AppMonitoringBannerTitle = L.Get("Applications.State.InsufficientPrivileges.Title");
                AppMonitoringBannerBody = L.Get("Applications.State.InsufficientPrivileges.Body");
                break;
            case AppMonitoringState.Partial:
                ShowAppBanner = true;
                IsAppBannerInfo = false;
                IsAppBannerWarning = true;
                AppMonitoringBannerTitle = L.Get("Applications.State.Partial.Title");
                AppMonitoringBannerBody = L.Get("Applications.State.Partial.Body");
                break;
            case AppMonitoringState.Unavailable:
                ShowAppBanner = true;
                IsAppBannerInfo = true;
                IsAppBannerWarning = false;
                AppMonitoringBannerTitle = L.Get("Applications.State.Unavailable.Title");
                AppMonitoringBannerBody = L.Get("Applications.State.Unavailable.Body");
                break;
            case AppMonitoringState.Error:
                ShowAppBanner = true;
                IsAppBannerInfo = false;
                IsAppBannerWarning = true;
                if (string.IsNullOrEmpty(AppMonitoringBannerTitle))
                {
                    AppMonitoringBannerTitle = L.Get("Applications.State.Error.Title");
                    AppMonitoringBannerBody = L.Format("Applications.State.Error.Body", lastAppMonitoringSnapshot?.StatusDetail ?? "Unknown error");
                }
                break;
            default:
                ShowAppBanner = false;
                break;
        }
    }

    private void NotifyAppSummaryChanged()
    {
        OnPropertyChanged(nameof(ShowAppsEmptyState));
        OnPropertyChanged(nameof(CanExportApps));
        OnPropertyChanged(nameof(AppsExportTooltip));
        OnPropertyChanged(nameof(HasAppTrendData));
        OnPropertyChanged(nameof(HasAppGlobalReference));
        OnPropertyChanged(nameof(HasAppVpnTraffic));
        OnPropertyChanged(nameof(HasAppUnidentifiedTraffic));
        OnPropertyChanged(nameof(AppAttributedTotalText));
        OnPropertyChanged(nameof(AppGlobalReferenceText));
        OnPropertyChanged(nameof(AppVpnSeparateText));
        OnPropertyChanged(nameof(AppUnidentifiedText));
        OnPropertyChanged(nameof(CanHideSelectedApp));
        OnPropertyChanged(nameof(SelectedAppHideButtonLabel));
    }

    private void ApplyAppsFilterAndSort()
    {
        FilteredApps.Clear();
        var prevId = SelectedAppRow?.AppId;
        var q = AppSearchQuery?.Trim() ?? string.Empty;

        if (IsDemoMode)
        {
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
                "share" => items.OrderByDescending(a => a.SharePercent),
                "name" => items.OrderBy(a => a.DisplayName, StringComparer.OrdinalIgnoreCase),
                _ => items.OrderByDescending(a => a.TotalBytes)
            };

            foreach (var a in items)
            {
                var initials = BuildInitials(a.DisplayName);
                FilteredApps.Add(new AppRowView(
                    a.AppId,
                    a.DisplayName,
                    TranslateAppCategory(a.Category),
                    initials,
                    FormatService.FormatBytes(a.DownloadBytes, AutoUnitsEnabled, SelectedUnitSystem),
                    FormatService.FormatBytes(a.UploadBytes, AutoUnitsEnabled, SelectedUnitSystem),
                    FormatService.FormatBytes(a.TotalBytes, AutoUnitsEnabled, SelectedUnitSystem),
                    FormatService.FormatPercent(a.SharePercent),
                    a.SharePercent,
                    a.DownloadBytes,
                    a.UploadBytes,
                    a.SparklineSamples,
                    IsDemo: true));
            }

            SelectedAppRow = FilteredApps.FirstOrDefault(x => x.AppId == prevId) ?? FilteredApps.FirstOrDefault();
            OnPropertyChanged(nameof(ShowAppsEmptyState));
            return;
        }

        if (currentRealApps is null || currentRealApps.Items.Count == 0)
        {
            SelectedAppRow = null;
            OnPropertyChanged(nameof(ShowAppsEmptyState));
            return;
        }

        IEnumerable<AppTrafficSummaryItem> realItems = currentRealApps.Items;
        if (!ShowHiddenApps)
        {
            realItems = realItems.Where(a => !a.IsHidden);
        }
        if (!string.IsNullOrEmpty(q))
        {
            realItems = realItems.Where(a =>
                a.DisplayName.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                a.ExecutableName.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                a.Category.Contains(q, StringComparison.OrdinalIgnoreCase));
        }

        realItems = (SelectedAppSort?.SortKey ?? "total") switch
        {
            "download" => realItems.OrderByDescending(a => a.BytesReceived),
            "upload" => realItems.OrderByDescending(a => a.BytesSent),
            "share" => realItems.OrderByDescending(a => a.ShareOfAttributedPercent),
            "name" => realItems.OrderBy(a => a.DisplayName, StringComparer.OrdinalIgnoreCase),
            _ => realItems.OrderByDescending(a => a.TotalBytes)
        };

        var period = SelectedAppPeriod?.Period ?? StatsPeriod.Today;
        using var historyStore = File.Exists(paths.AppsDatabasePath)
            ? new AppTrafficHistoryStore(paths.AppsDatabasePath)
            : null;
        foreach (var a in realItems)
        {
            var icon = AppIconService.GetIcon(a.ExecutablePath);
            var badges = new List<string>();
            if (a.IsVpnProcess) badges.Add(L.Get("Applications.Badge.Vpn"));
            else if (a.IsUnidentified) badges.Add(L.Get("Applications.Badge.Unidentified"));
            else if (a.IsSystemProcess) badges.Add(L.Get("Applications.Badge.System"));
            if (a.IsPartial) badges.Add(L.Get("Applications.Badge.Partial"));
            if (a.IsHidden) badges.Add(L.Get("Applications.Badge.Hidden"));
            var badgeText = string.Join(" · ", badges);

            IReadOnlyList<TrafficChartPoint>? history = null;
            if (historyStore is not null)
            {
                try
                {
                    history = historyStore.QueryAppHistory(a.AppKey, period, DateTimeOffset.UtcNow, TimeZoneInfo.Local);
                }
                catch { }
            }

            var liveRateText = a.RatesAvailable
                ? $"↓ {FormatService.FormatBytesPerSecond(a.DownloadRateBps, AutoUnitsEnabled, SelectedUnitSystem, UseBitsForRates)}  ↑ {FormatService.FormatBytesPerSecond(a.UploadRateBps, AutoUnitsEnabled, SelectedUnitSystem, UseBitsForRates)}"
                : "—";

            var tcpText = $"↓ {FormatService.FormatBytes(a.TcpBytesReceived, AutoUnitsEnabled, SelectedUnitSystem)}  ↑ {FormatService.FormatBytes(a.TcpBytesSent, AutoUnitsEnabled, SelectedUnitSystem)}";
            var udpText = $"↓ {FormatService.FormatBytes(a.UdpBytesReceived, AutoUnitsEnabled, SelectedUnitSystem)}  ↑ {FormatService.FormatBytes(a.UdpBytesSent, AutoUnitsEnabled, SelectedUnitSystem)}";

            FilteredApps.Add(new AppRowView(
                a.AppKey,
                a.DisplayName,
                TranslateAppCategory(a.Category),
                BuildInitials(a.DisplayName),
                FormatService.FormatBytes(a.BytesReceived, AutoUnitsEnabled, SelectedUnitSystem),
                FormatService.FormatBytes(a.BytesSent, AutoUnitsEnabled, SelectedUnitSystem),
                FormatService.FormatBytes(a.TotalBytes, AutoUnitsEnabled, SelectedUnitSystem),
                a.IsVpnProcess || a.IsUnidentified ? "—" : FormatService.FormatPercent(a.ShareOfAttributedPercent),
                a.ShareOfAttributedPercent,
                a.BytesReceived,
                a.BytesSent,
                a.SparklineSamples,
                IsDemo: false,
                ExecutableName: a.ExecutableName,
                Publisher: a.Publisher ?? string.Empty,
                IconBitmap: icon,
                HasIcon: icon is not null,
                TcpBreakdownText: tcpText,
                UdpBreakdownText: udpText,
                LiveRateText: liveRateText,
                RatesAvailable: a.RatesAvailable,
                IsSystemProcess: a.IsSystemProcess,
                IsVpnProcess: a.IsVpnProcess,
                IsUnidentified: a.IsUnidentified,
                IsHidden: a.IsHidden,
                IsPartial: a.IsPartial,
                BadgeText: badgeText,
                HasBadge: badgeText.Length > 0,
                HistoryPoints: history));
        }

        SelectedAppRow = FilteredApps.FirstOrDefault(x => x.AppId == prevId) ?? FilteredApps.FirstOrDefault();
        OnPropertyChanged(nameof(ShowAppsEmptyState));
    }

    private static string TranslateAppCategory(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return L.Get("Applications.Category.Other");
        var key = $"Applications.Category.{raw}";
        var val = L.Get(key);
        return string.Equals(val, key, StringComparison.Ordinal) ? raw : val;
    }

    private static string BuildInitials(string name)
    {
        var chars = name.Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(2).Select(w => char.ToUpperInvariant(w[0]));
        var s = string.Concat(chars);
        return string.IsNullOrEmpty(s) ? "?" : s;
    }

    private void RefreshBudgetsView()
    {
        if (!IsDemoMode)
        {
            RefreshRealBudgets();
            return;
        }

        BudgetCards.Clear();
        HomeBudgetCards.Clear();
        BudgetHistoryRows.Clear();

        foreach (var b in DemoDataProvider.GetSampleBudgets())
        {
            var periodLabel = b.Period switch
            {
                BudgetPeriodKind.Daily => L.Get("Budgets.Period.Daily"),
                BudgetPeriodKind.Weekly => L.Get("Budgets.Period.Weekly"),
                _ => L.Get("Budgets.Period.Monthly")
            };
            var card = new BudgetCardView(
                BudgetId: b.BudgetId,
                Name: b.Name,
                PeriodLabel: periodLabel,
                UsedText: FormatService.FormatBytes(b.UsedBytes, AutoUnitsEnabled, SelectedUnitSystem),
                LimitText: FormatService.FormatBytes(b.LimitBytes, AutoUnitsEnabled, SelectedUnitSystem),
                RemainingText: FormatService.FormatBytes(b.RemainingBytes, AutoUnitsEnabled, SelectedUnitSystem),
                ThresholdText: L.Format("Budgets.ThresholdsLabel", FormatService.FormatPercent(b.AlertThresholdPercent)),
                ForecastText: L.Format("Budgets.ForecastEstimate", FormatService.FormatBytes(b.ForecastBytes, AutoUnitsEnabled, SelectedUnitSystem)),
                StatusText: b.IsExceeded ? L.Get("Budgets.Status.Exceeded") : b.IsWarning ? L.Get("Budgets.Status.NearThreshold") : L.Get("Budgets.Status.Normal"),
                UsagePercent: b.UsagePercent,
                IsWarning: b.IsWarning && !b.IsExceeded,
                IsDemo: true,
                IsExceeded: b.IsExceeded,
                IsEnabled: true,
                PercentText: FormatService.FormatPercent(b.UsagePercent),
                RemainingLabel: L.Get("Budgets.Remaining"),
                ResetDateText: L.Format("Budgets.ResetDateLabel", L.FormatDate(DateTimeOffset.Now.AddDays(7), "d")),
                ScopeAndDirectionText: L.Get("Budgets.Direction.Total"));
            BudgetCards.Add(card);
            if (HomeBudgetCards.Count < 4) HomeBudgetCards.Add(card);
        }
        OnPropertyChanged(nameof(ShowBudgetsEmptyState));
        OnPropertyChanged(nameof(ShowHomeBudgetsEmpty));
        OnPropertyChanged(nameof(HasBudgetHistory));
        OnPropertyChanged(nameof(CanCreateRealBudget));
    }

    private void UpdateCollectorDiagnosticText()
    {
        if (lastCollectorSnapshot is { } s)
        {
            var last = s.LastSuccessUtc.HasValue ? L.FormatDate(s.LastSuccessUtc.Value, "g") : "—";
            CollectorDiagnosticText = $"PID {s.ProcessId} · v{s.Version} · {s.State} · {last}" +
                                      (string.IsNullOrWhiteSpace(s.LastError) ? string.Empty : $" · {s.LastError}");
        }
        else
        {
            CollectorDiagnosticText = $"{CollectionStatusText} · {paths.IpcEndpointName}";
        }
    }

    private void RebuildLocalizedChoices()
    {
        var prevSuppress = suppressFilterRefreshHandlers;
        suppressFilterRefreshHandlers = true;
        try
        {
            RebuildThemeAndPaletteChoices();
            RebuildChartOptionChoices();
            RebuildInterfaceChoices();
            RebuildBudgetFormChoices();

            UnitSystemChoices.Clear();
            UnitSystemChoices.Add(new(UnitSystem.BinaryIec, L.Get("Settings.UnitSystem.Binary")));
            UnitSystemChoices.Add(new(UnitSystem.DecimalSi, L.Get("Settings.UnitSystem.Decimal")));
            SelectedUnitSystemChoice = UnitSystemChoices.FirstOrDefault(u => u.System == SelectedUnitSystem) ?? UnitSystemChoices[0];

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
            var curAppPeriod = SelectedAppPeriod?.Period ?? StatsPeriod.Today;
            SelectedAppPeriod = PeriodChoices.FirstOrDefault(p => p.Period == curAppPeriod) ?? PeriodChoices[0];

            var curSort = SelectedAppSort?.SortKey ?? "total";
            AppSortChoices.Clear();
            AppSortChoices.Add(new("total", L.Get("Applications.Sort.Total")));
            AppSortChoices.Add(new("download", L.Get("Applications.Sort.Download")));
            AppSortChoices.Add(new("upload", L.Get("Applications.Sort.Upload")));
            AppSortChoices.Add(new("share", L.Get("Applications.Sort.Share")));
            AppSortChoices.Add(new("name", L.Get("Applications.Sort.Name")));
            SelectedAppSort = AppSortChoices.FirstOrDefault(s => s.SortKey == curSort) ?? AppSortChoices[0];
        }
        finally
        {
            suppressFilterRefreshHandlers = prevSuppress;
        }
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
        DirectionChoices.Add(new(TrafficDirectionFilter.Total, L.Get("Metric.TotalBoth"), SelectedDirection == TrafficDirectionFilter.Total));
        DirectionChoices.Add(new(TrafficDirectionFilter.Download, L.Get("Metric.Download"), SelectedDirection == TrafficDirectionFilter.Download));
        DirectionChoices.Add(new(TrafficDirectionFilter.Upload, L.Get("Metric.Upload"), SelectedDirection == TrafficDirectionFilter.Upload));

        ChartStyleChoices.Clear();
        ChartStyleChoices.Add(new(ChartStyleMode.Area, L.Get("Statistics.ChartStyle.Area"), SelectedChartStyle == ChartStyleMode.Area));
        ChartStyleChoices.Add(new(ChartStyleMode.Line, L.Get("Statistics.ChartStyle.Line"), SelectedChartStyle == ChartStyleMode.Line));
        ChartStyleChoices.Add(new(ChartStyleMode.Bar, L.Get("Statistics.ChartStyle.Bar"), SelectedChartStyle == ChartStyleMode.Bar));
    }

    private void RebuildInterfaceChoices()
    {
        var prevSuppress = suppressFilterRefreshHandlers;
        suppressFilterRefreshHandlers = true;
        try
        {
            var prevId = SelectedInterface?.Id;
            var prevAll = SelectedInterface?.IsAllDetected ?? false;
            InterfaceChoices.Clear();
            InterfaceChoices.Add(new(null, L.Get("Common.AllInterfaces"), IsAllDetected: false));
            foreach (var iface in allDetectedInterfaces.Where(i => i.Classification != InterfaceClassification.Loopback))
            {
                var tag = iface.IsPhysicalByEngine ? string.Empty : $" [{L.Get($"Interface.Class.{iface.Classification}")}]";
                InterfaceChoices.Add(new(iface.Id, $"{iface.Name}{tag}"));
            }
            InterfaceChoices.Add(new(null, L.Get("Common.AllDetectedInterfaces"), IsAllDetected: true));
            SelectedInterface = InterfaceChoices.FirstOrDefault(i => i.Id == prevId && i.IsAllDetected == prevAll) ?? InterfaceChoices[0];
        }
        finally
        {
            suppressFilterRefreshHandlers = prevSuppress;
        }
    }

    public void Dispose()
    {
        if (isDisposed) return;
        isDisposed = true;
        L.LanguageChanged -= languageChangedHandler;
        liveTimer?.Stop();
        statsRefreshCts?.Cancel();
        statsRefreshCts?.Dispose();
        homeRefreshCts?.Cancel();
        homeRefreshCts?.Dispose();
        appsRefreshCts?.Cancel();
        appsRefreshCts?.Dispose();
        var vt = collectorManager.DisposeAsync();
        if (!vt.IsCompletedSuccessfully)
        {
            _ = vt.AsTask();
        }
    }
}
