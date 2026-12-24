using System.Collections.ObjectModel;
using System.Runtime.InteropServices;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Octelyo.Abstractions;
using Octelyo.App.Services;
using Octelyo.Engine;
using Octelyo.Localization;

namespace Octelyo.App.ViewModels;

public sealed record DataDbSummaryRow(string FileName, string SizeText, string StatusText, bool IsHealthy);

public sealed partial class MainWindowViewModel
{
    private bool suppressDataSettingHandlers;
    private string? pendingDeleteAction; // "global" | "apps" | "budgets" | "full_reset"
    private string? pendingRestoreArchivePath;
    private int? pendingAppRetentionRawDays;
    private int? pendingAppRetentionDailyDays;
    private LocalDiagnosticsReport? lastDiagnosticsReport;

    public ObservableCollection<DataDbSummaryRow> DataDbSummaries { get; } = new();

    // --- Backup & Restore Observable State ---
    [ObservableProperty]
    private bool isAutomaticBackupsEnabled;

    [ObservableProperty]
    private string autoBackupDirectoryText = string.Empty;

    [ObservableProperty]
    private string backupSummaryText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPendingRestore))]
    private string pendingRestorePreviewText = string.Empty;

    [ObservableProperty]
    private bool isBackupBusy;

    public bool HasPendingRestore => !string.IsNullOrWhiteSpace(pendingRestoreArchivePath);

    // --- Retention Observable State ---
    [ObservableProperty]
    private int appRetentionRawDays = AppTrafficHistoryStore.DefaultRawMinuteRetentionDays;

    [ObservableProperty]
    private int appRetentionDailyDays = AppTrafficHistoryStore.DefaultDailyRetentionDays;

    [ObservableProperty]
    private int appRetentionIntervalDays = AppTrafficHistoryStore.DefaultIntervalRetentionDays;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPendingRetentionConfirm))]
    private string pendingRetentionConfirmText = string.Empty;

    public bool HasPendingRetentionConfirm => pendingAppRetentionRawDays.HasValue || pendingAppRetentionDailyDays.HasValue;

    // --- Selective Delete Confirmation State ---
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPendingDeleteConfirm))]
    private string pendingDeleteConfirmText = string.Empty;

    public bool HasPendingDeleteConfirm => !string.IsNullOrWhiteSpace(pendingDeleteAction);

    // --- Local Diagnostics State ---
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDiagnosticsPreview))]
    private string diagnosticsPreviewText = string.Empty;

    public bool HasDiagnosticsPreview => !string.IsNullOrWhiteSpace(DiagnosticsPreviewText);

    // --- Localized M6 Labels ---
#pragma warning disable CA1822
    public string SettingsDataBackupTitle => L.Get("Settings.Data.Backup.Title");
    public string SettingsDataBackupDesc => L.Get("Settings.Data.Backup.Desc");
    public string SettingsDataBackupNowButton => L.Get("Settings.Data.Backup.NowButton");
    public string SettingsDataAutoBackupLabel => L.Get("Settings.Data.Backup.AutoLabel");
    public string SettingsDataAutoBackupDesc => L.Get("Settings.Data.Backup.AutoDesc");
    public string SettingsDataAutoBackupDirLabel => L.Get("Settings.Data.Backup.DirLabel");
    public string SettingsDataAutoBackupDirPlaceholder => L.Get("Settings.Data.Backup.DirPlaceholder");
    public string SettingsDataAutoBackupBrowse => L.Get("Settings.Data.Backup.BrowseButton");
    public string SettingsDataRestoreTitle => L.Get("Settings.Data.Restore.Title");
    public string SettingsDataRestoreDesc => L.Get("Settings.Data.Restore.Desc");
    public string SettingsDataRestorePickButton => L.Get("Settings.Data.Restore.PickButton");
    public string SettingsDataRestoreConfirmButton => L.Get("Settings.Data.Restore.ConfirmButton");
    public string SettingsDataRestoreCancelButton => L.Get("Settings.Data.Restore.CancelButton");
    public string SettingsDataIntegrityNote => L.Get("Settings.Data.Backup.IntegrityNote");

    public string SettingsDataExportTitle => L.Get("Settings.Data.Export.Title");
    public string SettingsDataExportDesc => L.Get("Settings.Data.Export.Desc");
    public string SettingsDataExportBudgetsCsv => L.Get("Settings.Data.Export.BudgetsCsv");
    public string SettingsDataExportBudgetsJson => L.Get("Settings.Data.Export.BudgetsJson");

    public string SettingsDataRetentionTitle => L.Get("Settings.Data.Retention.Title");
    public string SettingsDataRetentionGlobalNote => L.Get("Settings.Data.Retention.GlobalNote");
    public string SettingsDataRetentionAppsRawLabel => L.Get("Settings.Data.Retention.AppsRawLabel");
    public string SettingsDataRetentionAppsDailyLabel => L.Get("Settings.Data.Retention.AppsDailyLabel");
    public string SettingsDataRetentionApplyButton => L.Get("Settings.Data.Retention.ApplyButton");
    public string SettingsDataRetentionConfirmButton => L.Get("Settings.Data.Retention.ConfirmButton");
    public string SettingsDataRetentionCancelButton => L.Get("Settings.Data.Retention.CancelButton");

    public string SettingsDataDeleteTitle => L.Get("Settings.Data.Delete.Title");
    public string SettingsDataDeleteDesc => L.Get("Settings.Data.Delete.Desc");
    public string SettingsDataDeleteGlobalButton => L.Get("Settings.Data.Delete.GlobalButton");
    public string SettingsDataDeleteAppsButton => L.Get("Settings.Data.Delete.AppsButton");
    public string SettingsDataDeleteBudgetsButton => L.Get("Settings.Data.Delete.BudgetsButton");
    public string SettingsDataDeleteAllButton => L.Get("Settings.Data.Delete.AllButton");
    public string SettingsDataDeleteConfirmButton => L.Get("Settings.Data.Delete.ConfirmButton");
    public string SettingsDataDeleteCancelButton => L.Get("Settings.Data.Delete.CancelButton");

    public string SettingsDataDiagnosticsTitle => L.Get("Settings.Data.Diagnostics.Title");
    public string SettingsDataDiagnosticsDesc => L.Get("Settings.Data.Diagnostics.Desc");
    public string SettingsDataDiagnosticsPreviewButton => L.Get("Settings.Data.Diagnostics.PreviewButton");
    public string SettingsDataDiagnosticsExportButton => L.Get("Settings.Data.Diagnostics.ExportButton");

    public string SettingsAboutArchitectureLabel => L.Get("Settings.About.ArchitectureLabel");
    public string SettingsAboutArchitectureValue =>
        $"{RuntimeInformation.OSDescription} — {RuntimeInformation.ProcessArchitecture} / OS {RuntimeInformation.OSArchitecture}";
    public string SettingsAboutRepoLabel => L.Get("Settings.About.RepoLabel");
    public string SettingsAboutRepoValue => L.Get("Settings.About.RepoValue");

    public string ApplicationsDonutLegend => L.Get("Applications.Detail.DonutLegend");
#pragma warning restore CA1822

    private OctelyoBackupService CreateBackupService()
    {
        var platformPaths = paths as OctelyoPlatformPaths ?? new OctelyoPlatformPaths(paths.DataDirectory);
        return new OctelyoBackupService(platformPaths, settingsStore);
    }

    private void InitializeM6DataState(AppSettings initial)
    {
        suppressDataSettingHandlers = true;
        IsAutomaticBackupsEnabled = initial.AutomaticBackups;
        AutoBackupDirectoryText = initial.AutoBackupDirectory ?? string.Empty;
        AppRetentionRawDays = Math.Clamp(initial.AppRetentionRawDays, 1, 365);
        AppRetentionDailyDays = Math.Clamp(initial.AppRetentionDailyDays, 30, 3650);
        AppRetentionIntervalDays = Math.Clamp(initial.AppRetentionIntervalDays, 7, 730);
        suppressDataSettingHandlers = false;
        RefreshDataSummaries();
    }

    partial void OnIsAutomaticBackupsEnabledChanged(bool value)
    {
        if (suppressDataSettingHandlers) return;
        settings = settingsStore.Update(s => s with { AutomaticBackups = value });
        if (liveRuntimeEnabled) _ = collectorManager.ReloadSettingsAsync();
        RefreshDataSummaries();
    }

    public void SetAutoBackupDirectory(string? directory)
    {
        var clean = string.IsNullOrWhiteSpace(directory) ? null : Path.GetFullPath(directory.Trim());
        AutoBackupDirectoryText = clean ?? string.Empty;
        settings = settingsStore.Update(s => s with { AutoBackupDirectory = clean });
        if (liveRuntimeEnabled) _ = collectorManager.ReloadSettingsAsync();
        RefreshDataSummaries();
    }

    public void RefreshDataSummaries()
    {
        DataDbSummaries.Clear();
        var p = paths as OctelyoPlatformPaths ?? new OctelyoPlatformPaths(paths.DataDirectory);
        AddDbRow(OctelyoPlatformPaths.DatabaseFileName, p.DatabasePath);
        AddDbRow(OctelyoPlatformPaths.AppsDatabaseFileName, p.AppsDatabasePath);
        AddDbRow(OctelyoPlatformPaths.BudgetsDatabaseFileName, p.BudgetsDatabasePath);

        try
        {
            var svc = CreateBackupService();
            var list = svc.ListBackups(settings.AutoBackupDirectory);
            var last = settings.AutoBackupLastUtc.HasValue
                ? L.FormatDate(settings.AutoBackupLastUtc.Value.ToLocalTime(), "g")
                : L.Get("Common.None");
            var countText = L.FormatPlural("Settings.Data.Backup.Count", list.Count);
            BackupSummaryText = L.Format("Settings.Data.Backup.Summary", countText, last, svc.ResolveBackupsDirectory(settings.AutoBackupDirectory));
        }
        catch (Exception ex)
        {
            BackupSummaryText = ex.Message;
        }
    }

    private void AddDbRow(string fileName, string fullPath)
    {
        if (!File.Exists(fullPath))
        {
            DataDbSummaries.Add(new DataDbSummaryRow(fileName, "—", L.Get("Settings.Data.DbNotCreated"), true));
            return;
        }

        try
        {
            var size = new FileInfo(fullPath).Length;
            var sizeText = FormatService.FormatBytes(size, AutoUnitsEnabled, SelectedUnitSystem);
            DataDbSummaries.Add(new DataDbSummaryRow(fileName, sizeText, L.Get("Settings.Data.DbPresent"), true));
        }
        catch (IOException)
        {
            DataDbSummaries.Add(new DataDbSummaryRow(fileName, "—", L.Get("Settings.Data.DbUnreadable"), false));
        }
    }

    [RelayCommand]
    public async Task CreateManualBackupAsync()
    {
        if (IsBackupBusy) return;
        IsBackupBusy = true;
        try
        {
            // Coordinate briefly with collector so pending app batches are flushed and all 3 SQLite DBs +
            // settings.json represent a mutually consistent snapshot.
            var wasRunning = liveRuntimeEnabled && IsCollectionEnabled;
            if (wasRunning)
            {
                await collectorManager.PauseAsync();
                await Task.Delay(120);
            }

            try
            {
                var customDir = string.IsNullOrWhiteSpace(AutoBackupDirectoryText) ? null : AutoBackupDirectoryText;
                var result = await Task.Run(() => CreateBackupService().CreateBackup(isAutomatic: false, customDirectory: customDir));
                if (result.Succeeded)
                {
                    RefreshDataSummaries();
                    ShowToast(L.Format("Settings.Data.Backup.CreatedToast", Path.GetFileName(result.ArchivePath ?? "")));
                }
                else
                {
                    ShowToast(L.Format("Settings.Data.Backup.FailedToast", result.Error ?? "unknown"));
                }
            }
            finally
            {
                if (wasRunning)
                {
                    await collectorManager.ResumeAsync();
                }
            }
        }
        finally
        {
            IsBackupBusy = false;
        }
    }

    public void PreviewRestoreBackup(string archivePath)
    {
        pendingRestoreArchivePath = null;
        PendingRestorePreviewText = string.Empty;

        var val = OctelyoBackupService.ValidateArchive(archivePath, runSqliteIntegrityChecks: true);
        if (!val.IsValid || val.Manifest is null)
        {
            PendingRestorePreviewText = L.Format("Settings.Data.Restore.Invalid", val.Error ?? "invalid");
            return;
        }

        pendingRestoreArchivePath = archivePath;
        var dateText = L.FormatDate(val.Manifest.CreatedUtc.ToLocalTime(), "g");
        var files = string.Join(", ", val.Manifest.Files.Select(f => f.Name));
        PendingRestorePreviewText = L.Format("Settings.Data.Restore.Preview", Path.GetFileName(archivePath), dateText, val.Manifest.ProductVersion, files);
        OnPropertyChanged(nameof(HasPendingRestore));
    }

    [RelayCommand]
    public async Task ConfirmRestoreBackupAsync()
    {
        if (string.IsNullOrWhiteSpace(pendingRestoreArchivePath) || IsBackupBusy) return;
        var path = pendingRestoreArchivePath;
        IsBackupBusy = true;
        try
        {
            // Coordinate briefly with collector so active SQLite handles are paused/closed before file swap.
            var wasRunning = liveRuntimeEnabled && IsCollectionEnabled;
            if (wasRunning)
            {
                await collectorManager.PauseAsync();
                await Task.Delay(120);
            }

            var res = await Task.Run(() => CreateBackupService().RestoreBackup(path, preserveCurrentConsent: true));
            pendingRestoreArchivePath = null;
            PendingRestorePreviewText = string.Empty;
            OnPropertyChanged(nameof(HasPendingRestore));

            if (res.Succeeded)
            {
                settings = settingsStore.Load();
                InitializeM5SettingsState(settings);
                InitializeM6DataState(settings);
                RefreshBudgetsView();
                RefreshDataSummaries();
                if (wasRunning)
                {
                    await collectorManager.ReloadSettingsAsync();
                    await collectorManager.ResumeAsync();
                }
                var filesText = L.FormatPlural("Settings.Data.Restore.Files", res.FilesRestored);
                ShowToast(L.Format("Settings.Data.Restore.SucceededToast", filesText));
            }
            else
            {
                if (wasRunning) await collectorManager.ResumeAsync();
                ShowToast(L.Format("Settings.Data.Restore.FailedToast", res.Error ?? "unknown"));
            }
        }
        finally
        {
            IsBackupBusy = false;
        }
    }

    [RelayCommand]
    public void CancelRestoreBackup()
    {
        pendingRestoreArchivePath = null;
        PendingRestorePreviewText = string.Empty;
        OnPropertyChanged(nameof(HasPendingRestore));
    }

    [RelayCommand]
    public void RequestApplyAppRetention()
    {
        var newRaw = Math.Clamp(AppRetentionRawDays, 1, 365);
        var newDaily = Math.Clamp(AppRetentionDailyDays, 30, 3650);
        if (newRaw < settings.AppRetentionRawDays || newDaily < settings.AppRetentionDailyDays)
        {
            pendingAppRetentionRawDays = newRaw;
            pendingAppRetentionDailyDays = newDaily;
            PendingRetentionConfirmText = L.Format("Settings.Data.Retention.ShrinkWarning", newRaw, newDaily);
            OnPropertyChanged(nameof(HasPendingRetentionConfirm));
            return;
        }

        CommitAppRetention(newRaw, newDaily);
    }

    [RelayCommand]
    public void ConfirmAppRetention()
    {
        if (!pendingAppRetentionRawDays.HasValue || !pendingAppRetentionDailyDays.HasValue) return;
        CommitAppRetention(pendingAppRetentionRawDays.Value, pendingAppRetentionDailyDays.Value);
    }

    [RelayCommand]
    public void CancelAppRetention()
    {
        pendingAppRetentionRawDays = null;
        pendingAppRetentionDailyDays = null;
        PendingRetentionConfirmText = string.Empty;
        OnPropertyChanged(nameof(HasPendingRetentionConfirm));
    }

    private void CommitAppRetention(int rawDays, int dailyDays)
    {
        pendingAppRetentionRawDays = null;
        pendingAppRetentionDailyDays = null;
        PendingRetentionConfirmText = string.Empty;
        OnPropertyChanged(nameof(HasPendingRetentionConfirm));

        settings = settingsStore.Update(s => s with
        {
            AppRetentionRawDays = rawDays,
            AppRetentionDailyDays = dailyDays
        });

        var p = paths as OctelyoPlatformPaths ?? new OctelyoPlatformPaths(paths.DataDirectory);
        if (File.Exists(p.AppsDatabasePath))
        {
            try
            {
                using var apps = new AppTrafficHistoryStore(p.AppsDatabasePath);
                apps.ApplyRetention(DateTimeOffset.UtcNow, rawDays, dailyDays, settings.AppRetentionIntervalDays);
            }
            catch { }
        }

        if (liveRuntimeEnabled) _ = collectorManager.ReloadSettingsAsync();
        RefreshDataSummaries();
        ShowToast(L.Get("Settings.Data.Retention.SavedToast"));
    }

    [RelayCommand]
    public void RequestSelectiveDelete(string target)
    {
        pendingDeleteAction = target;
        PendingDeleteConfirmText = target switch
        {
            "global" => L.Get("Settings.Data.Delete.ConfirmGlobal"),
            "apps" => L.Get("Settings.Data.Delete.ConfirmApps"),
            "budgets" => L.Get("Settings.Data.Delete.ConfirmBudgets"),
            "full_reset" => L.Get("Settings.Data.Delete.ConfirmAll"),
            _ => string.Empty
        };
        OnPropertyChanged(nameof(HasPendingDeleteConfirm));
    }

    [RelayCommand]
    public void CancelSelectiveDelete()
    {
        pendingDeleteAction = null;
        PendingDeleteConfirmText = string.Empty;
        OnPropertyChanged(nameof(HasPendingDeleteConfirm));
    }

    [RelayCommand]
    public async Task ConfirmSelectiveDeleteAsync()
    {
        var action = pendingDeleteAction;
        CancelSelectiveDelete();
        if (string.IsNullOrWhiteSpace(action)) return;

        var wasRunning = liveRuntimeEnabled && IsCollectionEnabled;
        if (wasRunning)
        {
            await collectorManager.PauseAsync();
            await Task.Delay(100);
        }

        var p = paths as OctelyoPlatformPaths ?? new OctelyoPlatformPaths(paths.DataDirectory);
        try
        {
            switch (action)
            {
                case "global":
                    OctetLedgerTrafficHistoryStore.ClearAllGlobalHistory(p.DatabasePath);
                    break;
                case "apps":
                    if (File.Exists(p.AppsDatabasePath))
                    {
                        using var apps = new AppTrafficHistoryStore(p.AppsDatabasePath);
                        apps.ClearAllHistory();
                    }
                    break;
                case "budgets":
                    if (File.Exists(p.BudgetsDatabasePath))
                    {
                        using var b = new BudgetStore(p.BudgetsDatabasePath);
                        b.ClearHistoryAndNotifications();
                    }
                    break;
                case "full_reset":
                    OctetLedgerTrafficHistoryStore.ClearAllGlobalHistory(p.DatabasePath);
                    if (File.Exists(p.AppsDatabasePath))
                    {
                        using var apps = new AppTrafficHistoryStore(p.AppsDatabasePath);
                        apps.ClearAllHistory();
                    }
                    if (File.Exists(p.BudgetsDatabasePath))
                    {
                        using var b = new BudgetStore(p.BudgetsDatabasePath);
                        b.ClearHistoryAndNotifications();
                        foreach (var def in b.GetAllBudgets()) b.DeleteBudget(def.Id);
                    }
                    settings = settingsStore.Update(_ => new AppSettings { LanguageCode = settings.LanguageCode, ThemeMode = settings.ThemeMode, AccentPalette = settings.AccentPalette });
                    InitializeM5SettingsState(settings);
                    InitializeM6DataState(settings);
                    break;
            }

            RefreshBudgetsView();
            RefreshDataSummaries();
            ShowToast(L.Get("Settings.Data.Delete.DoneToast"));
        }
        catch (Exception ex)
        {
            ShowToast(ex.Message);
        }
        finally
        {
            if (wasRunning && settings.CollectionConsentGranted)
            {
                await collectorManager.ResumeAsync();
            }
        }
    }

    public void ExportBudgetsCsv(string path, bool allowOverwrite = true)
    {
        var p = paths as OctelyoPlatformPaths ?? new OctelyoPlatformPaths(paths.DataDirectory);
        if (!File.Exists(p.BudgetsDatabasePath))
        {
            ShowToast(L.Get("Budgets.HistoryEmpty"));
            return;
        }
        using var b = new BudgetStore(p.BudgetsDatabasePath);
        TrafficExportService.WriteBudgetsHistoryCsvFile(path, b.GetHistory(5000), allowOverwrite);
        ShowToast(L.Format("Statistics.Export.Saved", Path.GetFileName(path)));
    }

    public void ExportBudgetsJson(string path, bool allowOverwrite = true)
    {
        var p = paths as OctelyoPlatformPaths ?? new OctelyoPlatformPaths(paths.DataDirectory);
        if (!File.Exists(p.BudgetsDatabasePath))
        {
            ShowToast(L.Get("Budgets.HistoryEmpty"));
            return;
        }
        using var b = new BudgetStore(p.BudgetsDatabasePath);
        TrafficExportService.WriteBudgetsJsonFile(path, b.GetAllBudgets(), b.GetHistory(5000), allowOverwrite);
        ShowToast(L.Format("Statistics.Export.Saved", Path.GetFileName(path)));
    }

    [RelayCommand]
    public async Task GenerateDiagnosticsPreviewAsync()
    {
        CollectorIpcSnapshot? snap = null;
        AppMonitoringStatusSnapshot? appSnap = null;
        if (liveRuntimeEnabled)
        {
            try { snap = await collectorManager.GetStatusAsync(); } catch { }
            try { appSnap = await collectorManager.GetAppMonitoringStatusAsync(); } catch { }
        }
        var p = paths as OctelyoPlatformPaths ?? new OctelyoPlatformPaths(paths.DataDirectory);
        lastDiagnosticsReport = LocalDiagnosticsService.Build(p, settings, snap, appSnap, notificationService);
        DiagnosticsPreviewText = LocalDiagnosticsService.ToReadablePreview(lastDiagnosticsReport);
    }

    public void ExportDiagnosticsJson(string path)
    {
        var p = paths as OctelyoPlatformPaths ?? new OctelyoPlatformPaths(paths.DataDirectory);
        var report = lastDiagnosticsReport ?? LocalDiagnosticsService.Build(p, settings, null, null, notificationService);
        LocalDiagnosticsService.WriteJsonFile(path, report);
        ShowToast(L.Format("Statistics.Export.Saved", Path.GetFileName(path)));
    }
}
