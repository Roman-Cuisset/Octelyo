using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Octelyo.Abstractions;
using Octelyo.App.Services;
using Octelyo.Engine;
using Octelyo.Localization;

namespace Octelyo.App.ViewModels;

public sealed record BudgetUnitChoice(BudgetDisplayUnit Unit, string Label);
public sealed record BudgetPeriodOption(BudgetPeriodKind Period, string Label);
public sealed record BudgetDirectionOption(BudgetDirectionKind Direction, string Label);
public sealed record BudgetWeekdayOption(int IsoDay, string Label);
public sealed record BudgetInterfaceOption(string? Id, string Label);
public sealed record BudgetHistoryRowView(string Title, string Detail, string TimestampText, bool IsExceeded, bool IsPartial);

public sealed partial class MainWindowViewModel
{
    private readonly INotificationService notificationService = PlatformNotificationServiceFactory.Create();
    private bool suppressWidgetSettingHandlers;
    private string? editingBudgetId;
    private string? pendingDeleteBudgetId;

    public event Action<AppSettings>? WidgetSettingsChanged;
    public event Action? ResetWidgetPositionRequested;

    public ObservableCollection<BudgetUnitChoice> BudgetUnitChoices { get; } = new();
    public ObservableCollection<BudgetPeriodOption> BudgetPeriodChoices { get; } = new();
    public ObservableCollection<BudgetDirectionOption> BudgetDirectionChoices { get; } = new();
    public ObservableCollection<BudgetWeekdayOption> BudgetWeekdayChoices { get; } = new();
    public ObservableCollection<BudgetInterfaceOption> BudgetInterfaceChoices { get; } = new();
    public ObservableCollection<BudgetHistoryRowView> BudgetHistoryRows { get; } = new();
    public ObservableCollection<BudgetCardView> HomeBudgetCards { get; } = new();

    // --- Budget Form Observable State ---
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowBudgetsEmptyState))]
    private bool isBudgetFormOpen;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPendingDeleteBudget))]
    private string pendingDeleteBudgetName = string.Empty;

    public bool HasPendingDeleteBudget => !string.IsNullOrWhiteSpace(pendingDeleteBudgetId);

    [ObservableProperty]
    private string budgetFormTitle = string.Empty;

    [ObservableProperty]
    private string budgetFormName = string.Empty;

    [ObservableProperty]
    private string budgetFormLimitText = "100";

    [ObservableProperty]
    private BudgetUnitChoice? budgetFormUnit;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBudgetFormWeekly))]
    [NotifyPropertyChangedFor(nameof(IsBudgetFormMonthly))]
    private BudgetPeriodOption? budgetFormPeriod;

    [ObservableProperty]
    private int budgetFormMonthlyResetDay = 1;

    [ObservableProperty]
    private BudgetWeekdayOption? budgetFormWeeklyResetDay;

    [ObservableProperty]
    private BudgetDirectionOption? budgetFormDirection;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBudgetFormSpecificInterface))]
    private bool budgetFormUseSpecificInterface;

    [ObservableProperty]
    private BudgetInterfaceOption? budgetFormInterface;

    [ObservableProperty]
    private string budgetFormThresholdsText = "50, 80, 100";

    [ObservableProperty]
    private bool budgetFormNotificationsEnabled = true;

    [ObservableProperty]
    private bool budgetFormEnabled = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasBudgetFormError))]
    private string budgetFormError = string.Empty;

    public bool IsBudgetFormWeekly => BudgetFormPeriod?.Period == BudgetPeriodKind.Weekly;
    public bool IsBudgetFormMonthly => BudgetFormPeriod?.Period == BudgetPeriodKind.Monthly;
    public bool IsBudgetFormSpecificInterface => BudgetFormUseSpecificInterface;
    public bool HasBudgetFormError => !string.IsNullOrWhiteSpace(BudgetFormError);
    public bool HasBudgetHistory => BudgetHistoryRows.Count > 0;
    public bool ShowHomeBudgetsEmpty => HomeBudgetCards.Count == 0;
    public bool CanCreateRealBudget => !IsDemoMode;

    // --- Notification & Widget Settings Observable State ---
    [ObservableProperty]
    private bool budgetNotificationsEnabled = true;

    [ObservableProperty]
    private bool isDesktopWidgetEnabled;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsWidgetCompactMode))]
    [NotifyPropertyChangedFor(nameof(IsWidgetGraphMode))]
    private WidgetDisplayMode selectedWidgetMode = WidgetDisplayMode.Compact;

    [ObservableProperty]
    private bool widgetAlwaysOnTop = true;

    public bool IsWidgetCompactMode => SelectedWidgetMode == WidgetDisplayMode.Compact;
    public bool IsWidgetGraphMode => SelectedWidgetMode == WidgetDisplayMode.Graph;

    // --- Localized M5 Labels ---
#pragma warning disable CA1822
    public string BudgetsEditButton => L.Get("Budgets.EditButton");
    public string BudgetsDeleteButton => L.Get("Budgets.DeleteButton");
    public string BudgetsSaveButton => L.Get("Budgets.SaveButton");
    public string BudgetsCancelButton => L.Get("Budgets.CancelButton");
    public string BudgetsFormNameLabel => L.Get("Budgets.Form.Name");
    public string BudgetsFormNamePlaceholder => L.Get("Budgets.Form.NamePlaceholder");
    public string BudgetsFormLimitLabel => L.Get("Budgets.Form.Limit");
    public string BudgetsFormUnitLabel => L.Get("Budgets.Form.Unit");
    public string BudgetsFormPeriodLabel => L.Get("Budgets.Form.Period");
    public string BudgetsFormResetDayMonthlyLabel => L.Get("Budgets.Form.ResetDayMonthly");
    public string BudgetsFormResetDayWeeklyLabel => L.Get("Budgets.Form.ResetDayWeekly");
    public string BudgetsFormDirectionLabel => L.Get("Budgets.Form.Direction");
    public string BudgetsFormScopeSpecificLabel => L.Get("Budgets.Form.ScopeSpecific");
    public string BudgetsFormInterfaceLabel => L.Get("Budgets.Form.Interface");
    public string BudgetsFormThresholdsLabel => L.Get("Budgets.Form.Thresholds");
    public string BudgetsFormThresholdsHint => L.Get("Budgets.Form.ThresholdsHint");
    public string BudgetsFormNotificationsLabel => L.Get("Budgets.Form.NotificationsEnabled");
    public string BudgetsFormEnabledLabel => L.Get("Budgets.Form.Enabled");
    public string BudgetsLimitLabel => L.Get("Budgets.LimitLabel");
    public string BudgetsForecastNote => L.Get("Budgets.ForecastNote");
    public string BudgetsPartialDataNote => L.Get("Budgets.PartialDataNote");
    public string BudgetsPerAppDeferredNote => L.Get("Budgets.PerAppDeferredNote");
    public string BudgetsPassiveNotice => L.Get("Budgets.PassiveNotice");
    public string BudgetsHistoryTitle => L.Get("Budgets.HistoryTitle");
    public string BudgetsHistoryEmpty => L.Get("Budgets.HistoryEmpty");
    public string BudgetsEmptyHint => L.Get("Budgets.EmptyHint");
    public string BudgetsDeleteConfirmPrompt => L.Format("Budgets.DeleteConfirmPrompt", PendingDeleteBudgetName);
    public string BudgetsDeleteConfirmButton => L.Get("Budgets.DeleteConfirmButton");

    public string SettingsNotificationsTitle => L.Get("Settings.Notifications.Title");
    public string SettingsNotificationsDesc => L.Get("Settings.Notifications.Desc");
    public string SettingsNotificationsBackend => L.Format(
        "Settings.Notifications.BackendLabel",
        notificationService.IsNativeSupported
            ? OperatingSystem.IsWindows() ? "Windows" : notificationService.BackendName
            : notificationService.BackendName);
    public string SettingsNotificationsTestButton => L.Get("Settings.Notifications.TestButton");
    public string SettingsWidgetEnabledLabel => L.Get("Settings.Widget.EnabledLabel");
    public string SettingsWidgetEnabledDesc => L.Get("Settings.Widget.EnabledDesc");
    public string SettingsWidgetModeLabel => L.Get("Settings.Widget.ModeLabel");
    public string SettingsWidgetModeCompact => L.Get("Settings.Widget.ModeCompact");
    public string SettingsWidgetModeGraph => L.Get("Settings.Widget.ModeGraph");
    public string SettingsWidgetAlwaysOnTopLabel => L.Get("Settings.Widget.AlwaysOnTopLabel");
    public string SettingsWidgetAlwaysOnTopDesc => L.Get("Settings.Widget.AlwaysOnTopDesc");
    public string SettingsWidgetResetPositionLabel => L.Get("Settings.Widget.ResetPosition");
#pragma warning restore CA1822

    private void InitializeM5SettingsState(AppSettings initial)
    {
        suppressWidgetSettingHandlers = true;
        BudgetNotificationsEnabled = initial.BudgetNotificationsEnabled;
        IsDesktopWidgetEnabled = initial.DesktopWidgetEnabled;
        var wp = initial.WidgetPlacement ?? new WidgetPlacement();
        SelectedWidgetMode = wp.Mode;
        WidgetAlwaysOnTop = wp.AlwaysOnTop;
        suppressWidgetSettingHandlers = false;
    }

    public void SyncWidgetEnabledFromExternal(bool enabled, AppSettings updated)
    {
        settings = updated;
        suppressWidgetSettingHandlers = true;
        IsDesktopWidgetEnabled = enabled;
        suppressWidgetSettingHandlers = false;
    }

    partial void OnBudgetNotificationsEnabledChanged(bool value)
    {
        if (suppressWidgetSettingHandlers) return;
        settings = settingsStore.Update(s => s with { BudgetNotificationsEnabled = value });
        if (liveRuntimeEnabled)
        {
            _ = collectorManager.ReloadBudgetsAsync();
        }
    }

    partial void OnIsDesktopWidgetEnabledChanged(bool value)
    {
        if (suppressWidgetSettingHandlers) return;
        settings = settingsStore.Update(s => s with { DesktopWidgetEnabled = value });
        WidgetSettingsChanged?.Invoke(settings);
    }

    partial void OnWidgetAlwaysOnTopChanged(bool value)
    {
        if (suppressWidgetSettingHandlers) return;
        settings = settingsStore.Update(s =>
        {
            var cur = s.WidgetPlacement ?? new WidgetPlacement();
            return s with { WidgetPlacement = cur with { AlwaysOnTop = value } };
        });
        WidgetSettingsChanged?.Invoke(settings);
    }

    [RelayCommand]
    public void SelectWidgetMode(WidgetDisplayMode mode)
    {
        SelectedWidgetMode = mode;
        settings = settingsStore.Update(s =>
        {
            var cur = s.WidgetPlacement ?? new WidgetPlacement();
            return s with { WidgetPlacement = cur with { Mode = mode } };
        });
        WidgetSettingsChanged?.Invoke(settings);
    }

    [RelayCommand]
    public void ResetWidgetPosition()
    {
        settings = settingsStore.Update(s =>
        {
            var cur = s.WidgetPlacement ?? new WidgetPlacement();
            return s with { WidgetPlacement = cur with { X = 0, Y = 0, HasPosition = false } };
        });
        ResetWidgetPositionRequested?.Invoke();
        ShowToast(L.Get("Settings.Widget.PositionResetToast"));
    }

    [RelayCommand]
    public void SendTestNotification()
    {
        var result = notificationService.Send(new NotificationMessage(
            Tag: "octelyo-test",
            Title: L.Get("Settings.Notifications.TestTitle"),
            Body: L.Get("Settings.Notifications.TestBody"),
            Severity: NotificationSeverity.Info,
            TimestampUtc: DateTimeOffset.UtcNow));

        if (result.Status is NotificationDeliveryStatus.AcceptedBySystem or NotificationDeliveryStatus.Displayed)
        {
            ShowToast(L.Format("Settings.Notifications.TestSent", result.Channel));
        }
        else
        {
            ShowToast(L.Format("Settings.Notifications.TestUnavailable", result.Detail ?? result.Status.ToString()));
        }
    }

    private void RebuildBudgetFormChoices()
    {
        var prevUnit = BudgetFormUnit?.Unit;
        BudgetUnitChoices.Clear();
        foreach (var u in Enum.GetValues<BudgetDisplayUnit>())
        {
            var label = u switch
            {
                BudgetDisplayUnit.MiB => L.Get("Unit.MiB"),
                BudgetDisplayUnit.GiB => L.Get("Unit.GiB"),
                BudgetDisplayUnit.TiB => L.Get("Unit.TiB"),
                BudgetDisplayUnit.MB => L.Get("Unit.MB"),
                BudgetDisplayUnit.GB => L.Get("Unit.GB"),
                BudgetDisplayUnit.TB => L.Get("Unit.TB"),
                _ => u.ToString()
            };
            BudgetUnitChoices.Add(new(u, label));
        }
        var defaultUnit = SelectedUnitSystem == UnitSystem.DecimalSi ? BudgetDisplayUnit.GB : BudgetDisplayUnit.GiB;
        BudgetFormUnit = BudgetUnitChoices.FirstOrDefault(x => x.Unit == (prevUnit ?? defaultUnit)) ?? BudgetUnitChoices[1];

        var prevPeriod = BudgetFormPeriod?.Period ?? BudgetPeriodKind.Monthly;
        BudgetPeriodChoices.Clear();
        BudgetPeriodChoices.Add(new(BudgetPeriodKind.Daily, L.Get("Budgets.Period.Daily")));
        BudgetPeriodChoices.Add(new(BudgetPeriodKind.Weekly, L.Get("Budgets.Period.Weekly")));
        BudgetPeriodChoices.Add(new(BudgetPeriodKind.Monthly, L.Get("Budgets.Period.Monthly")));
        BudgetFormPeriod = BudgetPeriodChoices.FirstOrDefault(x => x.Period == prevPeriod) ?? BudgetPeriodChoices[2];

        var prevDir = BudgetFormDirection?.Direction ?? BudgetDirectionKind.Total;
        BudgetDirectionChoices.Clear();
        BudgetDirectionChoices.Add(new(BudgetDirectionKind.Total, L.Get("Budgets.Direction.Total")));
        BudgetDirectionChoices.Add(new(BudgetDirectionKind.Download, L.Get("Budgets.Direction.Download")));
        BudgetDirectionChoices.Add(new(BudgetDirectionKind.Upload, L.Get("Budgets.Direction.Upload")));
        BudgetFormDirection = BudgetDirectionChoices.FirstOrDefault(x => x.Direction == prevDir) ?? BudgetDirectionChoices[0];

        var prevDay = BudgetFormWeeklyResetDay?.IsoDay ?? 1;
        BudgetWeekdayChoices.Clear();
        for (var d = 1; d <= 7; d++)
        {
            BudgetWeekdayChoices.Add(new(d, L.Get($"Budgets.Weekday.{d}")));
        }
        BudgetFormWeeklyResetDay = BudgetWeekdayChoices.FirstOrDefault(x => x.IsoDay == prevDay) ?? BudgetWeekdayChoices[0];

        var prevIface = BudgetFormInterface?.Id;
        BudgetInterfaceChoices.Clear();
        foreach (var iface in allDetectedInterfaces.Where(i => i.Classification != InterfaceClassification.Loopback))
        {
            BudgetInterfaceChoices.Add(new(iface.Id, iface.Name));
        }
        BudgetFormInterface = BudgetInterfaceChoices.FirstOrDefault(x => x.Id == prevIface) ?? BudgetInterfaceChoices.FirstOrDefault();
    }

    [RelayCommand]
    public void OpenCreateBudgetForm()
    {
        if (IsDemoMode) return;
        RebuildBudgetFormChoices();
        editingBudgetId = null;
        BudgetFormTitle = L.Get("Budgets.Form.CreateTitle");
        BudgetFormName = string.Empty;
        BudgetFormLimitText = "100";
        var defaultUnit = SelectedUnitSystem == UnitSystem.DecimalSi ? BudgetDisplayUnit.GB : BudgetDisplayUnit.GiB;
        BudgetFormUnit = BudgetUnitChoices.FirstOrDefault(x => x.Unit == defaultUnit) ?? BudgetUnitChoices[1];
        BudgetFormPeriod = BudgetPeriodChoices.FirstOrDefault(x => x.Period == BudgetPeriodKind.Monthly);
        BudgetFormMonthlyResetDay = 1;
        BudgetFormWeeklyResetDay = BudgetWeekdayChoices.FirstOrDefault(x => x.IsoDay == 1);
        BudgetFormDirection = BudgetDirectionChoices.FirstOrDefault(x => x.Direction == BudgetDirectionKind.Total);
        BudgetFormUseSpecificInterface = false;
        BudgetFormInterface = BudgetInterfaceChoices.FirstOrDefault();
        BudgetFormThresholdsText = "50, 80, 100";
        BudgetFormNotificationsEnabled = true;
        BudgetFormEnabled = true;
        BudgetFormError = string.Empty;
        IsBudgetFormOpen = true;
    }

    [RelayCommand]
    public void EditBudget(string budgetId)
    {
        if (IsDemoMode || string.IsNullOrWhiteSpace(budgetId) || !File.Exists(paths.BudgetsDatabasePath)) return;
        using var bStore = new BudgetStore(paths.BudgetsDatabasePath);
        var b = bStore.GetBudget(budgetId);
        if (b is null) return;

        RebuildBudgetFormChoices();
        editingBudgetId = b.Id;
        BudgetFormTitle = L.Get("Budgets.Form.EditTitle");
        BudgetFormName = b.Name;
        var val = BudgetUnitHelper.ConvertFromBytes(b.LimitBytes, b.DisplayUnit);
        BudgetFormLimitText = val.ToString("0.##", CultureInfo.CurrentCulture);
        BudgetFormUnit = BudgetUnitChoices.FirstOrDefault(x => x.Unit == b.DisplayUnit) ?? BudgetUnitChoices[1];
        BudgetFormPeriod = BudgetPeriodChoices.FirstOrDefault(x => x.Period == b.PeriodKind);
        if (b.PeriodKind == BudgetPeriodKind.Weekly)
            BudgetFormWeeklyResetDay = BudgetWeekdayChoices.FirstOrDefault(x => x.IsoDay == b.ResetDay) ?? BudgetWeekdayChoices[0];
        else
            BudgetFormMonthlyResetDay = Math.Clamp(b.ResetDay, 1, 31);
        BudgetFormDirection = BudgetDirectionChoices.FirstOrDefault(x => x.Direction == b.Direction);
        BudgetFormUseSpecificInterface = b.ScopeKind == BudgetScopeKind.SpecificInterface;
        BudgetFormInterface = BudgetInterfaceChoices.FirstOrDefault(x => string.Equals(x.Id, b.InterfaceId, StringComparison.OrdinalIgnoreCase))
                              ?? BudgetInterfaceChoices.FirstOrDefault();
        BudgetFormThresholdsText = string.Join(", ", b.ThresholdsPercent);
        BudgetFormNotificationsEnabled = b.NotificationsEnabled;
        BudgetFormEnabled = b.IsEnabled;
        BudgetFormError = string.Empty;
        IsBudgetFormOpen = true;
    }

    [RelayCommand]
    public void CancelBudgetForm()
    {
        IsBudgetFormOpen = false;
        BudgetFormError = string.Empty;
        editingBudgetId = null;
    }

    [RelayCommand]
    public void SaveBudgetForm()
    {
        if (IsDemoMode) return;
        BudgetFormError = string.Empty;

        var name = BudgetFormName.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            BudgetFormError = L.Get("Budgets.Form.ValidationName");
            return;
        }

        if (!TryParsePositiveDouble(BudgetFormLimitText, out var limitVal))
        {
            BudgetFormError = L.Get("Budgets.Form.ValidationLimit");
            return;
        }

        var unit = BudgetFormUnit?.Unit ?? BudgetDisplayUnit.GiB;
        if (!BudgetUnitHelper.TryConvertToBytes(limitVal, unit, out var limitBytes))
        {
            BudgetFormError = L.Get("Budgets.Form.ValidationLimit");
            return;
        }

        var thresholds = ParseThresholds(BudgetFormThresholdsText);
        if (thresholds.Length == 0)
        {
            BudgetFormError = L.Get("Budgets.Form.ValidationThresholds");
            return;
        }

        var scope = BudgetFormUseSpecificInterface ? BudgetScopeKind.SpecificInterface : BudgetScopeKind.AllIncludedInterfaces;
        if (scope == BudgetScopeKind.SpecificInterface && string.IsNullOrWhiteSpace(BudgetFormInterface?.Id))
        {
            BudgetFormError = L.Get("Budgets.Form.ValidationInterface");
            return;
        }

        var period = BudgetFormPeriod?.Period ?? BudgetPeriodKind.Monthly;
        var resetDay = period switch
        {
            BudgetPeriodKind.Weekly => BudgetFormWeeklyResetDay?.IsoDay ?? 1,
            BudgetPeriodKind.Monthly => Math.Clamp(BudgetFormMonthlyResetDay, 1, 31),
            _ => 1
        };

        var dir = BudgetFormDirection?.Direction ?? BudgetDirectionKind.Total;
        var now = DateTimeOffset.UtcNow;

        using var bStore = new BudgetStore(paths.BudgetsDatabasePath);
        bStore.SaveBudget(new BudgetDefinition(
            Id: editingBudgetId ?? string.Empty,
            Name: name,
            IsEnabled: BudgetFormEnabled,
            LimitBytes: limitBytes,
            DisplayUnit: unit,
            PeriodKind: period,
            ResetDay: resetDay,
            Direction: dir,
            ScopeKind: scope,
            InterfaceId: scope == BudgetScopeKind.SpecificInterface ? BudgetFormInterface?.Id : null,
            InterfaceName: scope == BudgetScopeKind.SpecificInterface ? BudgetFormInterface?.Label : null,
            ThresholdsPercent: thresholds,
            NotificationsEnabled: BudgetFormNotificationsEnabled,
            LimitRevision: 1,
            CreatedUtc: now,
            UpdatedUtc: now), now);

        IsBudgetFormOpen = false;
        editingBudgetId = null;
        RefreshBudgetsView();
        if (liveRuntimeEnabled)
        {
            _ = collectorManager.ReloadBudgetsAsync();
        }
        ShowToast(L.Get("Budgets.SavedToast"));
    }

    [RelayCommand]
    public void ToggleBudgetEnabled(string budgetId)
    {
        if (IsDemoMode || string.IsNullOrWhiteSpace(budgetId) || !File.Exists(paths.BudgetsDatabasePath)) return;
        using var bStore = new BudgetStore(paths.BudgetsDatabasePath);
        var b = bStore.GetBudget(budgetId);
        if (b is null) return;
        bStore.SetEnabled(budgetId, !b.IsEnabled, DateTimeOffset.UtcNow);
        RefreshBudgetsView();
        if (liveRuntimeEnabled)
        {
            _ = collectorManager.ReloadBudgetsAsync();
        }
    }

    [RelayCommand]
    public void RequestDeleteBudget(string budgetId)
    {
        if (IsDemoMode || string.IsNullOrWhiteSpace(budgetId) || !File.Exists(paths.BudgetsDatabasePath)) return;
        using var bStore = new BudgetStore(paths.BudgetsDatabasePath);
        var b = bStore.GetBudget(budgetId);
        if (b is null) return;
        pendingDeleteBudgetId = budgetId;
        PendingDeleteBudgetName = b.Name;
        OnPropertyChanged(nameof(HasPendingDeleteBudget));
        OnPropertyChanged(nameof(BudgetsDeleteConfirmPrompt));
    }

    [RelayCommand]
    public void CancelDeleteBudget()
    {
        pendingDeleteBudgetId = null;
        PendingDeleteBudgetName = string.Empty;
        OnPropertyChanged(nameof(HasPendingDeleteBudget));
    }

    [RelayCommand]
    public void ConfirmDeleteBudget()
    {
        var id = pendingDeleteBudgetId;
        CancelDeleteBudget();
        if (!string.IsNullOrWhiteSpace(id)) DeleteBudget(id);
    }

    [RelayCommand]
    public void DeleteBudget(string budgetId)
    {
        if (IsDemoMode || string.IsNullOrWhiteSpace(budgetId) || !File.Exists(paths.BudgetsDatabasePath)) return;
        using var bStore = new BudgetStore(paths.BudgetsDatabasePath);
        bStore.DeleteBudget(budgetId);
        RefreshBudgetsView();
        if (liveRuntimeEnabled)
        {
            _ = collectorManager.ReloadBudgetsAsync();
        }
        ShowToast(L.Get("Budgets.DeletedToast"));
    }

    private void RefreshRealBudgets()
    {
        BudgetCards.Clear();
        HomeBudgetCards.Clear();
        BudgetHistoryRows.Clear();

        if (!File.Exists(paths.BudgetsDatabasePath))
        {
            OnPropertyChanged(nameof(ShowBudgetsEmptyState));
            OnPropertyChanged(nameof(ShowHomeBudgetsEmpty));
            OnPropertyChanged(nameof(HasBudgetHistory));
            return;
        }

        try
        {
            using var bStore = new BudgetStore(paths.BudgetsDatabasePath);
            var defs = bStore.GetAllBudgets();
            if (defs.Count > 0)
            {
                using OctetLedgerTrafficHistoryStore? tStore = File.Exists(paths.DatabasePath)
                    ? new OctetLedgerTrafficHistoryStore(paths.DatabasePath)
                    : null;

                var evals = BudgetEvaluationService.EvaluateAll(defs, tStore, DateTimeOffset.UtcNow, TimeZoneInfo.Local, settings);
                foreach (var e in evals)
                {
                    var card = ToBudgetCardView(e);
                    BudgetCards.Add(card);
                    if (e.Budget.IsEnabled && HomeBudgetCards.Count < 4)
                    {
                        HomeBudgetCards.Add(card);
                    }
                }
            }

            foreach (var h in bStore.GetHistory(20))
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
            // Keep UI honest and never crash if DB is temporarily locked or corrupted.
            ShowToast(ex.Message);
        }

        OnPropertyChanged(nameof(ShowBudgetsEmptyState));
        OnPropertyChanged(nameof(ShowHomeBudgetsEmpty));
        OnPropertyChanged(nameof(HasBudgetHistory));
    }

    private BudgetCardView ToBudgetCardView(BudgetEvaluation e)
    {
        var b = e.Budget;
        var periodLabel = b.PeriodKind switch
        {
            BudgetPeriodKind.Daily => L.Get("Budgets.Period.Daily"),
            BudgetPeriodKind.Weekly => L.Get("Budgets.Period.Weekly"),
            _ => L.Get("Budgets.Period.Monthly")
        };
        var dirLabel = b.Direction switch
        {
            BudgetDirectionKind.Download => L.Get("Budgets.Direction.Download"),
            BudgetDirectionKind.Upload => L.Get("Budgets.Direction.Upload"),
            _ => L.Get("Budgets.Direction.Total")
        };
        var scopeLabel = b.ScopeKind == BudgetScopeKind.SpecificInterface && !string.IsNullOrWhiteSpace(b.InterfaceName)
            ? b.InterfaceName
            : L.Get("Budgets.Form.ScopeAuto");

        var usedText = FormatService.FormatBytes(e.ConsumedBytes, AutoUnitsEnabled, SelectedUnitSystem);
        var limitText = FormatService.FormatBytes(b.LimitBytes, AutoUnitsEnabled, SelectedUnitSystem);
        var remainingLabel = e.ExceededBytes > 0 ? L.Get("Budgets.ExceededLabel") : L.Get("Budgets.Remaining");
        var remainingVal = e.ExceededBytes > 0 ? e.ExceededBytes : e.RemainingBytes;
        var remainingText = FormatService.FormatBytes(remainingVal, AutoUnitsEnabled, SelectedUnitSystem);

        var thresholdsText = b.ThresholdsPercent.Count > 0
            ? L.Format("Budgets.ThresholdsLabel", string.Join(" / ", b.ThresholdsPercent.Select(t => $"{t}%")))
            : "—";

        var forecastText = e.Forecast.IsAvailable && e.Forecast.ProjectedTotalBytes.HasValue
            ? L.Format("Budgets.ForecastEstimate", FormatService.FormatBytes(e.Forecast.ProjectedTotalBytes.Value, AutoUnitsEnabled, SelectedUnitSystem))
            : L.Get("Budgets.ForecastInsufficient");

        var statusText = e.Status switch
        {
            BudgetStatusKind.Disabled => L.Get("Budgets.Status.Disabled"),
            BudgetStatusKind.Exceeded => L.Get("Budgets.Status.Exceeded"),
            BudgetStatusKind.NearThreshold => L.Get("Budgets.Status.NearThreshold"),
            _ => L.Get("Budgets.Status.Normal")
        };

        var resetDateText = L.Format("Budgets.ResetDateLabel", L.FormatDate(e.Period.EndLocal, "d"));

        return new BudgetCardView(
            BudgetId: b.Id,
            Name: b.Name,
            PeriodLabel: periodLabel,
            UsedText: usedText,
            LimitText: limitText,
            RemainingText: remainingText,
            ThresholdText: thresholdsText,
            ForecastText: forecastText,
            StatusText: statusText,
            UsagePercent: Math.Clamp(e.UsagePercent, 0, 100),
            IsWarning: e.Status == BudgetStatusKind.NearThreshold,
            IsDemo: false,
            IsExceeded: e.Status == BudgetStatusKind.Exceeded,
            IsEnabled: b.IsEnabled,
            PercentText: FormatService.FormatPercent(e.UsagePercent),
            RemainingLabel: remainingLabel,
            ResetDateText: resetDateText,
            ScopeAndDirectionText: $"{dirLabel} · {scopeLabel}",
            IsPartialData: e.IsPartialData,
            ToggleActionText: b.IsEnabled ? L.Get("Budgets.DisableLabel") : L.Get("Budgets.EnableLabel"));
    }

    private static bool TryParsePositiveDouble(string raw, out double value)
    {
        value = 0;
        var trimmed = raw.Trim();
        if (string.IsNullOrEmpty(trimmed)) return false;

        if (double.TryParse(trimmed, NumberStyles.Float, CultureInfo.CurrentCulture, out var cur) && cur > 0 && double.IsFinite(cur))
        {
            value = cur;
            return true;
        }
        var normalized = trimmed.Replace(',', '.');
        if (double.TryParse(normalized, NumberStyles.Float, CultureInfo.InvariantCulture, out var inv) && inv > 0 && double.IsFinite(inv))
        {
            value = inv;
            return true;
        }
        return false;
    }

    private static int[] ParseThresholds(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return [];
        var list = new List<int>();
        foreach (var part in raw.Split([',', ';', ' ', '/'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var clean = part.TrimEnd('%');
            if (!int.TryParse(clean, NumberStyles.Integer, CultureInfo.InvariantCulture, out var pct) || pct < 1 || pct > 1000)
            {
                return [];
            }
            list.Add(pct);
        }
        return BudgetUnitHelper.NormalizeThresholds(list).ToArray();
    }
}
