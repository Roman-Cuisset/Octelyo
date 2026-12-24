using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Octelyo.Abstractions;
using Octelyo.App.Services;
using Octelyo.Engine;
using Octelyo.Localization;

namespace Octelyo.App.ViewModels;

/// <summary>
/// Minimal independent ViewModel for the floating desktop widget.
/// Reuses the single <c>octelyo-collector</c> IPC endpoint (<c>get_rates</c> / <c>status</c>)
/// without ever starting a second collector or depending on ETW privileges.
/// Holds only a bounded 48-sample in-memory history for Graph mode.
/// </summary>
public sealed partial class WidgetViewModel : ObservableObject, IDisposable
{
    public const int MaxHistorySamples = 48;

    private readonly IPlatformPaths paths;
    private readonly ISettingsStore settingsStore;
    private readonly INetworkMonitor networkMonitor;
    private readonly CollectorProcessManager collectorManager;
    private readonly DispatcherTimer? pollTimer;
    private readonly Action? openMainRequested;
    private readonly Action? closeWidgetRequested;
    private readonly List<double> dlRing = new(MaxHistorySamples);
    private readonly List<double> ulRing = new(MaxHistorySamples);

    private AppSettings settings;
    private bool isPolling;
    private bool isDisposed;
    private bool isVisible = true;

    public WidgetViewModel(
        IPlatformPaths paths,
        ISettingsStore settingsStore,
        INetworkMonitor networkMonitor,
        AppSettings initialSettings,
        Action? openMainRequested = null,
        Action? closeWidgetRequested = null,
        bool enableLivePolling = true)
    {
        this.paths = paths;
        this.settingsStore = settingsStore;
        this.networkMonitor = networkMonitor;
        this.openMainRequested = openMainRequested;
        this.closeWidgetRequested = closeWidgetRequested;
        settings = initialSettings;
        collectorManager = new CollectorProcessManager(paths);

        var placement = initialSettings.WidgetPlacement ?? new WidgetPlacement();
        mode = placement.Mode;
        alwaysOnTop = placement.AlwaysOnTop;

        RefreshLocalizedText();
        if (enableLivePolling)
        {
            pollTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1200) };
            pollTimer.Tick += async (_, _) => await PollOnceAsync();
            pollTimer.Start();
            _ = PollOnceAsync();
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCompactMode))]
    [NotifyPropertyChangedFor(nameof(IsGraphMode))]
    [NotifyPropertyChangedFor(nameof(SwitchModeTooltip))]
    private WidgetDisplayMode mode;

    [ObservableProperty]
    private bool alwaysOnTop;

    [ObservableProperty]
    private string downloadRateText = "—";

    [ObservableProperty]
    private string uploadRateText = "—";

    [ObservableProperty]
    private string statusText = string.Empty;

    [ObservableProperty]
    private bool isLiveAvailable;

    [ObservableProperty]
    private bool isCollectorStopped = true;

    [ObservableProperty]
    private int chartRevision;

    [ObservableProperty]
    private int paletteVersion;

    public IReadOnlyList<double> DownloadSamples => dlRing;
    public IReadOnlyList<double> UploadSamples => ulRing;

    public bool IsCompactMode => Mode == WidgetDisplayMode.Compact;
    public bool IsGraphMode => Mode == WidgetDisplayMode.Graph;

#pragma warning disable CA1822
    public string OpenMainTooltip => L.Get("Widget.OpenMain");
    public string SwitchModeTooltip => IsCompactMode ? L.Get("Widget.SwitchToGraph") : L.Get("Widget.SwitchToCompact");
    public string ToggleTopmostTooltip => L.Get("Widget.ToggleTopmost");
    public string CloseTooltip => L.Get("Widget.Close");
    public string OpenMainLabel => L.Get("Widget.OpenMain");
    public string SwitchToGraphLabel => L.Get("Widget.SwitchToGraph");
    public string SwitchToCompactLabel => L.Get("Widget.SwitchToCompact");
    public string ToggleTopmostLabel => L.Get("Widget.ToggleTopmost");
    public string CloseLabel => L.Get("Widget.Close");
#pragma warning restore CA1822

    public event Action<WidgetDisplayMode>? ModeChanged;
    public event Action<bool>? AlwaysOnTopChanged;

    public void SetVisible(bool visible)
    {
        isVisible = visible;
        if (pollTimer is null) return;
        if (visible && !pollTimer.IsEnabled)
        {
            pollTimer.Start();
            _ = PollOnceAsync();
        }
        else if (!visible && pollTimer.IsEnabled)
        {
            pollTimer.Stop();
        }
    }

    public void ApplySettings(AppSettings updated)
    {
        settings = updated;
        if (updated.WidgetPlacement is { } wp)
        {
            if (Mode != wp.Mode)
            {
                Mode = wp.Mode;
                ModeChanged?.Invoke(wp.Mode);
            }
            if (AlwaysOnTop != wp.AlwaysOnTop)
            {
                AlwaysOnTop = wp.AlwaysOnTop;
                AlwaysOnTopChanged?.Invoke(wp.AlwaysOnTop);
            }
        }
        PaletteVersion++;
        RefreshLocalizedText();
    }

    public void RefreshLocalizedText()
    {
        if (IsCollectorStopped)
        {
            StatusText = !settings.CollectionConsentGranted
                ? L.Get("Widget.Paused")
                : L.Get("Widget.CollectorStopped");
        }
        else if (!IsLiveAvailable)
        {
            StatusText = L.Get("Widget.Unavailable");
        }
        else
        {
            StatusText = L.Get("Widget.Live");
        }

        OnPropertyChanged(nameof(OpenMainTooltip));
        OnPropertyChanged(nameof(SwitchModeTooltip));
        OnPropertyChanged(nameof(ToggleTopmostTooltip));
        OnPropertyChanged(nameof(CloseTooltip));
        OnPropertyChanged(nameof(OpenMainLabel));
        OnPropertyChanged(nameof(SwitchToGraphLabel));
        OnPropertyChanged(nameof(SwitchToCompactLabel));
        OnPropertyChanged(nameof(ToggleTopmostLabel));
        OnPropertyChanged(nameof(CloseLabel));
    }

    /// <summary>
    /// Feeds a sample directly (used by unit/UI tests and live polling).
    /// </summary>
    public void ApplySample(double downloadBps, double uploadBps, bool available, bool collectorRunning, bool isPaused = false)
    {
        IsCollectorStopped = !collectorRunning;
        IsLiveAvailable = available && collectorRunning && !isPaused;

        if (!collectorRunning)
        {
            DownloadRateText = "—";
            UploadRateText = "—";
            StatusText = L.Get("Widget.CollectorStopped");
            return;
        }

        if (isPaused)
        {
            DownloadRateText = "—";
            UploadRateText = "—";
            StatusText = L.Get("Widget.Paused");
            return;
        }

        if (!available)
        {
            DownloadRateText = "—";
            UploadRateText = "—";
            StatusText = L.Get("Widget.Unavailable");
            return;
        }

        DownloadRateText = FormatService.FormatBytesPerSecond(downloadBps, settings.AutoUnitsEnabled, settings.UnitSystem, settings.UseBitsForRates);
        UploadRateText = FormatService.FormatBytesPerSecond(uploadBps, settings.AutoUnitsEnabled, settings.UnitSystem, settings.UseBitsForRates);
        StatusText = L.Get("Widget.Live");

        dlRing.Add(Math.Max(0, downloadBps));
        ulRing.Add(Math.Max(0, uploadBps));
        if (dlRing.Count > MaxHistorySamples) dlRing.RemoveAt(0);
        if (ulRing.Count > MaxHistorySamples) ulRing.RemoveAt(0);
        ChartRevision++;
    }

    public async Task PollOnceAsync()
    {
        if (isDisposed || isPolling || !isVisible) return;
        isPolling = true;
        try
        {
            // Never poll or trigger extra sampling when collection consent is revoked.
            if (!settings.CollectionConsentGranted)
            {
                ApplySample(0, 0, available: false, collectorRunning: true, isPaused: true);
                return;
            }

            var status = await collectorManager.GetStatusAsync().ConfigureAwait(false);
            if (status is null)
            {
                Dispatcher.UIThread.Post(() => ApplySample(0, 0, available: false, collectorRunning: false));
                return;
            }

            if (!status.IsCollecting || status.State == CollectorState.Stopped)
            {
                Dispatcher.UIThread.Post(() => ApplySample(0, 0, available: false, collectorRunning: true, isPaused: true));
                return;
            }

            var rates = await collectorManager.GetLiveRatesAsync().ConfigureAwait(false);
            if (rates is null || rates.Count == 0)
            {
                Dispatcher.UIThread.Post(() => ApplySample(0, 0, available: false, collectorRunning: true));
                return;
            }

            var ifaces = networkMonitor.ReadInterfaces(includeFilterDuplicates: false);
            var (dl, ul, avail) = LiveTrafficRateService.AggregateSelected(
                rates, ifaces, settings.ManualInterfaceSelection, settings.SelectedInterfaceIds, settings.PreferredInterfaceId);

            Dispatcher.UIThread.Post(() => ApplySample(dl, ul, avail, collectorRunning: true));
        }
        catch
        {
            Dispatcher.UIThread.Post(() => ApplySample(0, 0, available: false, collectorRunning: false));
        }
        finally
        {
            isPolling = false;
        }
    }

    [RelayCommand]
    public void ToggleMode()
    {
        var next = Mode == WidgetDisplayMode.Compact ? WidgetDisplayMode.Graph : WidgetDisplayMode.Compact;
        Mode = next;
        PersistWidgetPlacement(wp => wp with { Mode = next });
        ModeChanged?.Invoke(next);
    }

    [RelayCommand]
    public void ToggleAlwaysOnTop()
    {
        var next = !AlwaysOnTop;
        AlwaysOnTop = next;
        PersistWidgetPlacement(wp => wp with { AlwaysOnTop = next });
        AlwaysOnTopChanged?.Invoke(next);
    }

    [RelayCommand]
    public void OpenMainWindow() => openMainRequested?.Invoke();

    [RelayCommand]
    public void CloseWidget() => closeWidgetRequested?.Invoke();

    public void SavePosition(int x, int y) =>
        PersistWidgetPlacement(wp => wp with { X = x, Y = y, HasPosition = true });

    private void PersistWidgetPlacement(Func<WidgetPlacement, WidgetPlacement> update)
    {
        try
        {
            settings = settingsStore.Update(s =>
            {
                var current = s.WidgetPlacement ?? new WidgetPlacement();
                return s with { WidgetPlacement = update(current) };
            });
        }
        catch (IOException) { }
    }

    public void Dispose()
    {
        if (isDisposed) return;
        isDisposed = true;
        pollTimer?.Stop();
        var vt = collectorManager.DisposeAsync();
        if (!vt.IsCompletedSuccessfully)
        {
            _ = vt.AsTask();
        }
    }
}
