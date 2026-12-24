using System.Collections.ObjectModel;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Octelyo.Abstractions;
using Octelyo.App.Services;
using Octelyo.Engine;
using Octelyo.Localization;

namespace Octelyo.App.ViewModels;

public sealed record ThemeChoice(AppThemeMode Mode, string Label);
public sealed record PaletteChoice(AccentPaletteId Palette, string Label, IBrush SwatchBrush);

public sealed partial class MainWindowViewModel : ObservableObject
{
    private readonly IPlatformPaths paths;
    private readonly ISettingsStore settingsStore;
    private readonly INetworkMonitor networkMonitor;
    private AppSettings settings;
    private int activeAdapterCount;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsHomeSelected))]
    [NotifyPropertyChangedFor(nameof(IsStatisticsSelected))]
    [NotifyPropertyChangedFor(nameof(IsApplicationsSelected))]
    [NotifyPropertyChangedFor(nameof(IsBudgetsSelected))]
    [NotifyPropertyChangedFor(nameof(IsSettingsSelected))]
    private AppSection selectedSection = AppSection.Home;

    [ObservableProperty]
    private AppThemeMode selectedThemeMode;

    [ObservableProperty]
    private AccentPaletteId selectedAccentPalette;

    [ObservableProperty]
    private LanguageOption? selectedLanguage;

    public MainWindowViewModel(
        IPlatformPaths paths,
        ISettingsStore settingsStore,
        INetworkMonitor networkMonitor,
        AppSettings initialSettings)
    {
        this.paths = paths;
        this.settingsStore = settingsStore;
        this.networkMonitor = networkMonitor;
        settings = initialSettings;

        selectedThemeMode = initialSettings.ThemeMode;
        selectedAccentPalette = initialSettings.AccentPalette;
        selectedLanguage = L.SupportedLanguages.FirstOrDefault(
            l => string.Equals(l.Code, L.LanguageCode, StringComparison.OrdinalIgnoreCase))
            ?? L.SupportedLanguages[0];

        Languages = new ObservableCollection<LanguageOption>(L.SupportedLanguages);
        ThemeChoices = new ObservableCollection<ThemeChoice>();
        PaletteChoices = new ObservableCollection<PaletteChoice>();

        RefreshAdaptersCount();
        RebuildLocalizedChoices();

        L.LanguageChanged += (_, _) =>
        {
            var matching = Languages.FirstOrDefault(
                l => string.Equals(l.Code, L.LanguageCode, StringComparison.OrdinalIgnoreCase));
            if (matching is not null && !ReferenceEquals(selectedLanguage, matching))
            {
                selectedLanguage = matching;
            }
            RebuildLocalizedChoices();
            OnPropertyChanged(string.Empty);
        };
    }

    public ObservableCollection<LanguageOption> Languages { get; }
    public ObservableCollection<ThemeChoice> ThemeChoices { get; }
    public ObservableCollection<PaletteChoice> PaletteChoices { get; }

    public bool IsHomeSelected => SelectedSection == AppSection.Home;
    public bool IsStatisticsSelected => SelectedSection == AppSection.Statistics;
    public bool IsApplicationsSelected => SelectedSection == AppSection.Applications;
    public bool IsBudgetsSelected => SelectedSection == AppSection.Budgets;
    public bool IsSettingsSelected => SelectedSection == AppSection.Settings;

    // Localized strings (all zero hardcoded UI text; must remain instance properties for MVVM binding)
#pragma warning disable CA1822
    public string WindowTitle => L.Get("App.WindowTitle");
    public string AppName => L.Get("App.Name");
    public string AppTagline => L.Get("App.Tagline");
    public string VersionBadge => L.Get("App.VersionBadge");
    public string PlaceholderLogoNote => L.Get("App.PlaceholderLogoNote");

    public string NavHome => L.Get("Nav.Home");
    public string NavStatistics => L.Get("Nav.Statistics");
    public string NavApplications => L.Get("Nav.Applications");
    public string NavBudgets => L.Get("Nav.Budgets");
    public string NavSettings => L.Get("Nav.Settings");
    public string NavSidebarLabel => L.Get("Nav.SidebarLabel");

    public string HomeTitle => L.Get("Home.Title");
    public string HomeSubtitle => L.Get("Home.Subtitle");
    public string HomeCardEngineTitle => L.Get("Home.CardEngine.Title");
    public string HomeCardEngineStatus => L.Get("Home.CardEngine.Status");
    public string HomeCardPrivacyTitle => L.Get("Home.CardPrivacy.Title");
    public string HomeCardPrivacyBody => L.Get("Home.CardPrivacy.Body");
    public string HomeCardAdaptersTitle => L.Get("Home.CardAdapters.Title");
    public string HomeCardAdaptersSummary => activeAdapterCount <= 0
        ? L.Get("Home.CardAdapters.None")
        : L.FormatPlural("Home.CardAdapters.Summary", activeAdapterCount);
    public string HomeCardStorageTitle => L.Get("Home.CardStorage.Title");
    public string HomeCardStorageBody => L.Get("Home.CardStorage.Body");

    public string StatisticsTitle => L.Get("Statistics.Title");
    public string StatisticsSubtitle => L.Get("Statistics.Subtitle");
    public string StatisticsPlannedLabel => L.Get("Statistics.PlannedLabel");

    public string ApplicationsTitle => L.Get("Applications.Title");
    public string ApplicationsSubtitle => L.Get("Applications.Subtitle");
    public string ApplicationsPlannedLabel => L.Get("Applications.PlannedLabel");

    public string BudgetsTitle => L.Get("Budgets.Title");
    public string BudgetsSubtitle => L.Get("Budgets.Subtitle");
    public string BudgetsPlannedLabel => L.Get("Budgets.PlannedLabel");

    public string SettingsTitle => L.Get("Settings.Title");
    public string SettingsSubtitle => L.Get("Settings.Subtitle");
    public string SettingsThemeLabel => L.Get("Settings.Theme.Label");
    public string SettingsPaletteLabel => L.Get("Settings.Palette.Label");
    public string SettingsLanguageLabel => L.Get("Settings.Language.Label");
    public string SettingsLanguageNote => L.Get("Settings.Language.Note");
    public string SettingsEngineLabel => L.Get("Settings.Engine.Label");
    public string SettingsDataDirLabel => L.Get("Settings.DataDir.Label");
    public string SettingsLocalePreviewLabel => L.Get("Settings.LocalePreview.Label");

    public string EngineDiagnostic =>
        $"OctetLedger.Core {OctetLedgerEngineInfo.PinnedTag} ({OctetLedgerEngineInfo.PinnedCommit[..7]}) — schema v{OctetLedgerEngineInfo.SchemaVersion}";
    public string DataDirectoryPath => paths.DataDirectory;
    public string LocalePreview =>
        $"{L.FormatDate(DateTimeOffset.Now)} · {L.FormatNumber(1234.56)} MiB";
#pragma warning restore CA1822

    [RelayCommand]
    public void Navigate(AppSection section) => SelectedSection = section;

    [RelayCommand]
    public void SelectTheme(AppThemeMode mode)
    {
        SelectedThemeMode = mode;
        ThemeService.ApplyTheme(mode);
        settings = settingsStore.Update(s => s with { ThemeMode = mode });
    }

    [RelayCommand]
    public void SelectPalette(AccentPaletteId palette)
    {
        SelectedAccentPalette = palette;
        ThemeService.ApplyPalette(palette);
        settings = settingsStore.Update(s => s with { AccentPalette = palette });
    }

    partial void OnSelectedLanguageChanged(LanguageOption? value)
    {
        if (value is null || string.Equals(value.Code, L.LanguageCode, StringComparison.OrdinalIgnoreCase))
            return;

        L.SetLanguage(value.Code);
        settings = settingsStore.Update(s => s with { LanguageCode = value.Code });
    }

    partial void OnSelectedThemeModeChanged(AppThemeMode value)
    {
        ThemeService.ApplyTheme(value);
        settings = settings with { ThemeMode = value };
    }

    partial void OnSelectedAccentPaletteChanged(AccentPaletteId value)
    {
        ThemeService.ApplyPalette(value);
        settings = settings with { AccentPalette = value };
    }

    private void RefreshAdaptersCount()
    {
        try
        {
            var interfaces = networkMonitor.ReadInterfaces();
            activeAdapterCount = interfaces.Count(i =>
                string.Equals(i.Status, "Up", StringComparison.OrdinalIgnoreCase) &&
                i.Classification != InterfaceClassification.Loopback);
        }
        catch
        {
            activeAdapterCount = 0;
        }
    }

    private void RebuildLocalizedChoices()
    {
        ThemeChoices.Clear();
        ThemeChoices.Add(new(AppThemeMode.System, L.Get("Settings.Theme.System")));
        ThemeChoices.Add(new(AppThemeMode.Light, L.Get("Settings.Theme.Light")));
        ThemeChoices.Add(new(AppThemeMode.Dark, L.Get("Settings.Theme.Dark")));

        PaletteChoices.Clear();
        PaletteChoices.Add(new(AccentPaletteId.TurquoiseIndigo, L.Get("Settings.Palette.TurquoiseIndigo"), new SolidColorBrush(Color.Parse("#14B8A6"))));
        PaletteChoices.Add(new(AccentPaletteId.Indigo, L.Get("Settings.Palette.Indigo"), new SolidColorBrush(Color.Parse("#818CF8"))));
        PaletteChoices.Add(new(AccentPaletteId.Blue, L.Get("Settings.Palette.Blue"), new SolidColorBrush(Color.Parse("#3B82F6"))));
        PaletteChoices.Add(new(AccentPaletteId.Emerald, L.Get("Settings.Palette.Emerald"), new SolidColorBrush(Color.Parse("#10B981"))));
    }
}
