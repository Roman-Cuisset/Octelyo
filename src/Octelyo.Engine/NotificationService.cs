using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Channels;
using Octelyo.Abstractions;

namespace Octelyo.Engine;

/// <summary>
/// Cross-platform notification factory returning the cleanest native backend available on the current OS
/// without paid certificates, custom drivers, extra permanent processes, or system policy changes.
/// </summary>
public static class PlatformNotificationServiceFactory
{
    public static INotificationService Create() =>
        OperatingSystem.IsWindows()
            ? new WindowsShellNotificationService()
            : new UnsupportedPlatformNotificationService();
}

/// <summary>
/// Fallback implementation for Linux/macOS (native backends planned for M9/M11)
/// and environments without a desktop notification session.
/// </summary>
public sealed class UnsupportedPlatformNotificationService : INotificationService
{
    public string BackendName => OperatingSystem.IsLinux()
        ? "Linux (M9 planned)"
        : OperatingSystem.IsMacOS()
            ? "macOS (M11 planned)"
            : "Unsupported";

    public bool IsNativeSupported => false;

    public NotificationDeliveryResult Send(NotificationMessage message) =>
        new(NotificationDeliveryStatus.Unavailable, BackendName, "native_notifications_not_implemented_on_platform");
}

/// <summary>
/// Native Windows Shell notification service using <c>Shell_NotifyIconW</c> (<c>NIF_INFO</c>).
/// Hardened for M6:
/// - Static pinned <c>WndProc</c> delegate with proper ref-counted <c>RegisterClassExW</c> / <c>UnregisterClassW</c>.
/// - Explicit handling of <c>ERROR_CLASS_ALREADY_EXISTS</c> (1410); never ignores real registration failures.
/// - Deterministic FNV-1a 32-bit notification ID hash (immune to <c>Math.Abs(int.MinValue)</c> overflow).
/// - Unicode Rune-safe truncation that never splits UTF-16 surrogate pairs.
/// - Tracks native <c>NIN_BALLOONSHOW</c> / <c>NIN_BALLOONHIDE</c> / <c>NIN_BALLOONTIMEOUT</c> / <c>NIN_BALLOONUSERCLICK</c>
///   callbacks so <c>AcceptedBySystem</c> is strictly distinguished from <c>Displayed</c> (never claiming
///   that the user actually read the notification).
/// - Supports a bounded async background queue with cancellation and expiry via <see cref="Enqueue"/> so callers
///   (collector loop, IPC, DB writes, UI) are never blocked.
/// </summary>
public sealed class WindowsShellNotificationService : INotificationService, IDisposable
{
    public const string WindowClassName = "OctelyoNotifyWndClass";
    public string BackendName => "Windows Shell (Shell_NotifyIconW)";
    public bool IsNativeSupported => OperatingSystem.IsWindows();

    // Win32 constants
    private const uint NimAdd = 0x00000000;
    private const uint NimModify = 0x00000001;
    private const uint NimDelete = 0x00000002;
    private const uint NifMessage = 0x00000001;
    private const uint NifIcon = 0x00000002;
    private const uint NifTip = 0x00000004;
    private const uint NifInfo = 0x00000010;
    private const uint NiifInfo = 0x00000001;
    private const uint NiifWarning = 0x00000002;
    private const uint NiifError = 0x00000003;
    private const uint NiifUser = 0x00000004;
    private const uint NiifLargeIcon = 0x00000020;
    private const uint NiifRespectQuietTime = 0x00000080;
    private const uint ImageIcon = 1;
    private const uint LrLoadFromFile = 0x0010;
    private const uint LrDefaultSize = 0x0040;
    private const uint WmUser = 0x0400;
    private const uint WmDestroy = 0x0002;
    private const uint NotifyMessage = WmUser + 0x42;
    private const int NinBalloonShow = 0x0402;
    private const int NinBalloonHide = 0x0403;
    private const int NinBalloonTimeout = 0x0404;
    private const int NinBalloonUserClick = 0x0405;
    private const uint WsPopup = 0x80000000;
    private const int ErrorClassAlreadyExists = 1410;
    private const int DisplayWaitMaxMs = 6000;
    private const int DefaultQueueCapacity = 16;
    private static readonly IntPtr IdiApplication = new(32512);

    // Static delegate kept alive for the entire process lifetime so the registered window class
    // can never point to a garbage-collected thunk across notifications or instances.
    private static readonly WndProcDelegate SharedWndProc = StaticWndProc;
    private static readonly IntPtr SharedWndProcPtr = Marshal.GetFunctionPointerForDelegate(SharedWndProc);
    private static readonly ConcurrentDictionary<IntPtr, CallbackState> ActiveWindows = new();
    private static readonly Lock ClassSync = new();
    private static int RegisteredRefCount;
    private static bool IsClassRegistered;
    private static IntPtr RegisteredInstance;

    private readonly Lock sendSync = new();
    private readonly SemaphoreSlim activeStaGate = new(1, 1);
    private readonly Channel<QueuedNotification> queue;
    private readonly CancellationTokenSource disposeCts = new();
    private readonly Task workerTask;
    private int disposed;

    public WindowsShellNotificationService(int queueCapacity = DefaultQueueCapacity)
    {
        queue = Channel.CreateBounded<QueuedNotification>(new BoundedChannelOptions(Math.Clamp(queueCapacity, 1, 64))
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = true,
            SingleWriter = false
        });
        workerTask = Task.Run(ProcessQueueAsync);
    }

    /// <summary>Exposes verified Win32 struct sizes for automated x64/ARM64 ABI tests.</summary>
    public static (int WndClassExWSize, int NotifyIconDataWSize) GetNativeStructSizes() =>
        (Marshal.SizeOf<WndClassExW>(), Marshal.SizeOf<NotifyIconDataW>());

    /// <summary>Exposes exact field offsets of <c>NOTIFYICONDATAW</c> for x64/ARM64 ABI verification.</summary>
    public static IReadOnlyDictionary<string, int> GetNotifyIconDataFieldOffsets() => new Dictionary<string, int>(StringComparer.Ordinal)
    {
        ["cbSize"] = Marshal.OffsetOf<NotifyIconDataW>(nameof(NotifyIconDataW.cbSize)).ToInt32(),
        ["hWnd"] = Marshal.OffsetOf<NotifyIconDataW>(nameof(NotifyIconDataW.hWnd)).ToInt32(),
        ["uID"] = Marshal.OffsetOf<NotifyIconDataW>(nameof(NotifyIconDataW.uID)).ToInt32(),
        ["uFlags"] = Marshal.OffsetOf<NotifyIconDataW>(nameof(NotifyIconDataW.uFlags)).ToInt32(),
        ["uCallbackMessage"] = Marshal.OffsetOf<NotifyIconDataW>(nameof(NotifyIconDataW.uCallbackMessage)).ToInt32(),
        ["hIcon"] = Marshal.OffsetOf<NotifyIconDataW>(nameof(NotifyIconDataW.hIcon)).ToInt32(),
        ["szTip"] = Marshal.OffsetOf<NotifyIconDataW>(nameof(NotifyIconDataW.szTip)).ToInt32(),
        ["dwState"] = Marshal.OffsetOf<NotifyIconDataW>(nameof(NotifyIconDataW.dwState)).ToInt32(),
        ["dwStateMask"] = Marshal.OffsetOf<NotifyIconDataW>(nameof(NotifyIconDataW.dwStateMask)).ToInt32(),
        ["szInfo"] = Marshal.OffsetOf<NotifyIconDataW>(nameof(NotifyIconDataW.szInfo)).ToInt32(),
        ["uTimeoutOrVersion"] = Marshal.OffsetOf<NotifyIconDataW>(nameof(NotifyIconDataW.uTimeoutOrVersion)).ToInt32(),
        ["szInfoTitle"] = Marshal.OffsetOf<NotifyIconDataW>(nameof(NotifyIconDataW.szInfoTitle)).ToInt32(),
        ["dwInfoFlags"] = Marshal.OffsetOf<NotifyIconDataW>(nameof(NotifyIconDataW.dwInfoFlags)).ToInt32(),
        ["guidItem"] = Marshal.OffsetOf<NotifyIconDataW>(nameof(NotifyIconDataW.guidItem)).ToInt32(),
        ["hBalloonIcon"] = Marshal.OffsetOf<NotifyIconDataW>(nameof(NotifyIconDataW.hBalloonIcon)).ToInt32()
    };

    /// <summary>Deterministic FNV-1a 32-bit notification ID in [1, 60000], immune to int.MinValue overflow.</summary>
    public static uint ComputeNotificationId(string tag)
    {
        ArgumentNullException.ThrowIfNull(tag);
        uint hash = 2166136261u;
        foreach (var b in Encoding.UTF8.GetBytes(tag))
        {
            hash ^= b;
            hash *= 16777619u;
        }
        return (hash % 60_000u) + 1u;
    }

    /// <summary>Unicode Rune-safe truncation that never splits UTF-16 surrogate pairs.</summary>
    public static string TruncateUnicodeSafe(string? value, int maxUtf16Units)
    {
        if (string.IsNullOrEmpty(value) || maxUtf16Units <= 0) return string.Empty;
        if (value.Length <= maxUtf16Units) return value;

        const char ellipsis = '…';
        var budget = Math.Max(0, maxUtf16Units - 1);
        var sb = new StringBuilder(maxUtf16Units);
        var usedUnits = 0;

        foreach (var rune in value.EnumerateRunes())
        {
            var len = rune.Utf16SequenceLength;
            if (usedUnits + len > budget) break;
            sb.Append(rune);
            usedUnits += len;
        }

        if (maxUtf16Units >= 1)
        {
            sb.Append(ellipsis);
        }
        return sb.ToString();
    }

    /// <summary>
    /// Non-blocking enqueue onto the bounded background notification queue.
    /// Returns immediately; never blocks collection, DB writes, IPC, or UI.
    /// </summary>
    public bool Enqueue(NotificationMessage message, Action<NotificationDeliveryResult>? onCompleted = null)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (Volatile.Read(ref disposed) != 0) return false;
        if (message.ExpiresAtUtc.HasValue && message.ExpiresAtUtc.Value <= DateTimeOffset.UtcNow)
        {
            SafeInvokeCallback(onCompleted, new NotificationDeliveryResult(NotificationDeliveryStatus.Expired, BackendName, "expired_before_enqueue"));
            return false;
        }
        return queue.Writer.TryWrite(new QueuedNotification(message, onCompleted));
    }

    public NotificationDeliveryResult Send(NotificationMessage message) =>
        Send(message, CancellationToken.None);

    public NotificationDeliveryResult Send(NotificationMessage message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (Volatile.Read(ref disposed) != 0)
        {
            return new NotificationDeliveryResult(NotificationDeliveryStatus.Unavailable, BackendName, "service_disposed");
        }
        if (message.ExpiresAtUtc.HasValue && message.ExpiresAtUtc.Value <= DateTimeOffset.UtcNow)
        {
            return new NotificationDeliveryResult(NotificationDeliveryStatus.Expired, BackendName, "expired_before_dispatch");
        }
        if (!OperatingSystem.IsWindows())
        {
            return new NotificationDeliveryResult(NotificationDeliveryStatus.Unavailable, BackendName, "not_windows");
        }
        if (!Environment.UserInteractive)
        {
            return new NotificationDeliveryResult(NotificationDeliveryStatus.Unavailable, BackendName, "non_interactive_session");
        }
        if (cancellationToken.IsCancellationRequested)
        {
            return new NotificationDeliveryResult(NotificationDeliveryStatus.Unknown, BackendName, "cancelled_before_dispatch");
        }

        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, disposeCts.Token);
        var token = linkedCts.Token;

        // Bound active STA notification threads to at most 1 so a hung Explorer can never spawn unbounded threads.
        if (!activeStaGate.Wait(TimeSpan.FromMilliseconds(250), token))
        {
            return new NotificationDeliveryResult(NotificationDeliveryStatus.TemporaryFailure, BackendName, "notification_worker_busy");
        }

        var dispatchState = new DispatchProgress();
        try
        {
            var tcs = new TaskCompletionSource<NotificationDeliveryResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            var thread = new Thread(() =>
            {
                try
                {
                    var result = SendOnStaThread(message, dispatchState, token);
                    tcs.TrySetResult(result);
                }
                catch (Exception ex)
                {
                    tcs.TrySetResult(new NotificationDeliveryResult(
                        dispatchState.HandedOffToShell ? NotificationDeliveryStatus.Unknown : NotificationDeliveryStatus.Failed,
                        BackendName,
                        ex.Message));
                }
                finally
                {
                    try { activeStaGate.Release(); }
                    catch (ObjectDisposedException) { }
                }
            })
            {
                IsBackground = true,
                Name = "Octelyo.WinNotify"
            };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();

            using var timeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            using var waitCts = CancellationTokenSource.CreateLinkedTokenSource(token, timeoutCts.Token);
            try
            {
                return tcs.Task.WaitAsync(waitCts.Token).GetAwaiter().GetResult();
            }
            catch (OperationCanceledException)
            {
                // Critical duplicate-prevention invariant: once Shell_NotifyIconW(NIM_MODIFY) has been called,
                // Windows may already display the notification. Returning Unknown prevents automatic retries.
                if (dispatchState.HandedOffToShell)
                {
                    return new NotificationDeliveryResult(
                        NotificationDeliveryStatus.Unknown,
                        BackendName,
                        timeoutCts.IsCancellationRequested ? "indeterminate_timeout_after_handoff" : "indeterminate_cancelled_after_handoff");
                }
                return timeoutCts.IsCancellationRequested
                    ? new NotificationDeliveryResult(NotificationDeliveryStatus.TemporaryFailure, BackendName, "notification_timeout_before_handoff")
                    : new NotificationDeliveryResult(NotificationDeliveryStatus.Unknown, BackendName, "cancelled_before_handoff");
            }
        }
        catch (Exception ex)
        {
            return new NotificationDeliveryResult(
                dispatchState.HandedOffToShell ? NotificationDeliveryStatus.Unknown : NotificationDeliveryStatus.TemporaryFailure,
                BackendName,
                ex.Message);
        }
    }

    private async Task ProcessQueueAsync()
    {
        try
        {
            await foreach (var item in queue.Reader.ReadAllAsync(disposeCts.Token).ConfigureAwait(false))
            {
                try
                {
                    if (item.Message.ExpiresAtUtc.HasValue && item.Message.ExpiresAtUtc.Value <= DateTimeOffset.UtcNow)
                    {
                        SafeInvokeCallback(item.OnCompleted, new NotificationDeliveryResult(NotificationDeliveryStatus.Expired, BackendName, "expired_in_queue"));
                        continue;
                    }

                    var result = Send(item.Message, disposeCts.Token);
                    SafeInvokeCallback(item.OnCompleted, result);
                }
                catch
                {
                    // Isolate per-item errors so the queue worker continues processing subsequent notifications.
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Clean shutdown.
        }
    }

    private static void SafeInvokeCallback(Action<NotificationDeliveryResult>? callback, NotificationDeliveryResult result)
    {
        if (callback is null) return;
        try { callback(result); }
        catch { /* Isolate callback exceptions. */ }
    }

    private NotificationDeliveryResult SendOnStaThread(NotificationMessage message, DispatchProgress dispatchState, CancellationToken cancellationToken)
    {
        lock (sendSync)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return new NotificationDeliveryResult(NotificationDeliveryStatus.Unknown, BackendName, "cancelled_before_window");
            }

            if (!AcquireWindowClass(out var hInstance, out var classErr))
            {
                return new NotificationDeliveryResult(NotificationDeliveryStatus.Failed, BackendName, $"register_class_failed_{classErr}");
            }

            var customIcon = TryLoadAppIcon();
            var sharedSystemIcon = customIcon == IntPtr.Zero ? LoadIconW(IntPtr.Zero, IdiApplication) : IntPtr.Zero;
            var iconHandle = customIcon != IntPtr.Zero ? customIcon : sharedSystemIcon;

            var severityFlag = message.Severity switch
            {
                NotificationSeverity.Critical => NiifError,
                NotificationSeverity.Warning => NiifWarning,
                _ => customIcon != IntPtr.Zero ? (NiifUser | NiifLargeIcon) : NiifInfo
            };

            var cbState = new CallbackState();
            var iconAdded = false;

            IntPtr hwnd = IntPtr.Zero;
            var nid = new NotifyIconDataW
            {
                cbSize = (uint)Marshal.SizeOf<NotifyIconDataW>(),
                uID = ComputeNotificationId(message.Tag),
                uFlags = NifMessage | NifIcon | NifTip,
                uCallbackMessage = NotifyMessage,
                // Shared system icon from LoadIconW must NOT be passed to DestroyIcon per Win32 docs.
                hIcon = iconHandle,
                hBalloonIcon = customIcon,
                szTip = "Octelyo",
                szInfoTitle = TruncateUnicodeSafe(message.Title, 63),
                szInfo = TruncateUnicodeSafe(message.Body, 255),
                dwInfoFlags = NiifRespectQuietTime | severityFlag,
                uTimeoutOrVersion = 4000
            };

            try
            {
                hwnd = CreateWindowExW(0, WindowClassName, "Octelyo", WsPopup, 0, 0, 0, 0, IntPtr.Zero, IntPtr.Zero, hInstance, IntPtr.Zero);
                if (hwnd == IntPtr.Zero)
                {
                    var err = Marshal.GetLastWin32Error();
                    return new NotificationDeliveryResult(NotificationDeliveryStatus.Failed, BackendName, $"create_window_failed_{err}");
                }

                ActiveWindows[hwnd] = cbState;
                nid.hWnd = hwnd;

                if (!Shell_NotifyIconW(NimAdd, ref nid))
                {
                    var addErr = Marshal.GetLastWin32Error();
                    // Transient shell restart / busy Explorer can return error; mark TemporaryFailure if retryable.
                    return new NotificationDeliveryResult(NotificationDeliveryStatus.Unavailable, BackendName, $"shell_notify_add_failed_{addErr}");
                }
                iconAdded = true;

                nid.uFlags = NifInfo;
                // Mark handoff BEFORE calling NIM_MODIFY so any subsequent timeout/cancellation returns Unknown
                // instead of TemporaryFailure (preventing automatic duplicate notifications).
                dispatchState.HandedOffToShell = true;
                if (!Shell_NotifyIconW(NimModify, ref nid))
                {
                    var modErr = Marshal.GetLastWin32Error();
                    return new NotificationDeliveryResult(NotificationDeliveryStatus.Unknown, BackendName, $"shell_notify_mod_failed_{modErr}");
                }

                // Pump window messages so Explorer can emit NIN_BALLOON* callbacks and complete Action Center handoff.
                // Exits early as soon as the notification is hidden/timed-out/clicked, or on cancellation.
                var deadline = Environment.TickCount64 + DisplayWaitMaxMs;
                while (Environment.TickCount64 < deadline && !cancellationToken.IsCancellationRequested)
                {
                    while (PeekMessageW(out var msg, hwnd, 0, 0, 1))
                    {
                        if (msg.message == WmDestroy) break;
                        TranslateMessage(ref msg);
                        DispatchMessageW(ref msg);
                    }

                    if (cbState.Closed) break;
                    Thread.Sleep(50);
                }

                if (cbState.Shown)
                {
                    return new NotificationDeliveryResult(
                        NotificationDeliveryStatus.Displayed,
                        BackendName,
                        cbState.Clicked ? "nin_balloon_shown_and_clicked" : "nin_balloon_shown");
                }

                if (cbState.HiddenWithoutShow)
                {
                    return new NotificationDeliveryResult(NotificationDeliveryStatus.SuppressedOrQuiet, BackendName, "nin_balloon_hidden_or_quiet");
                }

                // Shell accepted the call, but did not emit a display confirmation callback.
                // Never claim the user saw or read it.
                return new NotificationDeliveryResult(NotificationDeliveryStatus.AcceptedBySystem, BackendName, "shell_accepted_display_unconfirmed");
            }
            finally
            {
                if (iconAdded)
                {
                    Shell_NotifyIconW(NimDelete, ref nid);
                }
                if (hwnd != IntPtr.Zero)
                {
                    ActiveWindows.TryRemove(hwnd, out _);
                    DestroyWindow(hwnd);
                }
                if (customIcon != IntPtr.Zero)
                {
                    DestroyIcon(customIcon);
                }
                ReleaseWindowClass();
            }
        }
    }

    private static IntPtr TryLoadAppIcon()
    {
        try
        {
            var candidates = new[]
            {
                Path.Combine(AppContext.BaseDirectory, "octelyo.ico"),
                Path.Combine(AppContext.BaseDirectory, "Assets", "octelyo.ico")
            };
            foreach (var path in candidates)
            {
                if (File.Exists(path))
                {
                    var handle = LoadImageW(IntPtr.Zero, path, ImageIcon, 0, 0, LrLoadFromFile | LrDefaultSize);
                    if (handle != IntPtr.Zero) return handle;
                }
            }
        }
        catch { }
        return IntPtr.Zero;
    }

    private static bool AcquireWindowClass(out IntPtr hInstance, out int win32Error)
    {
        win32Error = 0;
        lock (ClassSync)
        {
            hInstance = GetModuleHandleW(null);
            if (IsClassRegistered)
            {
                RegisteredRefCount++;
                return true;
            }

            var wc = new WndClassExW
            {
                cbSize = (uint)Marshal.SizeOf<WndClassExW>(),
                lpfnWndProc = SharedWndProcPtr,
                hInstance = hInstance,
                lpszClassName = WindowClassName
            };

            var atom = RegisterClassExW(ref wc);
            if (atom == 0)
            {
                var err = Marshal.GetLastWin32Error();
                if (err != ErrorClassAlreadyExists)
                {
                    win32Error = err;
                    return false;
                }
            }

            IsClassRegistered = true;
            RegisteredInstance = hInstance;
            RegisteredRefCount = 1;
            return true;
        }
    }

    private static void ReleaseWindowClass()
    {
        lock (ClassSync)
        {
            if (RegisteredRefCount > 0)
            {
                RegisteredRefCount--;
            }
            if (RegisteredRefCount == 0 && IsClassRegistered)
            {
                // Unregister only when no window is using the class.
                if (ActiveWindows.IsEmpty && UnregisterClassW(WindowClassName, RegisteredInstance))
                {
                    IsClassRegistered = false;
                    RegisteredInstance = IntPtr.Zero;
                }
            }
        }
    }

    private static IntPtr StaticWndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        try
        {
            if (msg == NotifyMessage && ActiveWindows.TryGetValue(hWnd, out var state))
            {
                var code = unchecked((int)(lParam.ToInt64() & 0xFFFF));
                switch (code)
                {
                    case NinBalloonShow:
                        state.Shown = true;
                        break;
                    case NinBalloonUserClick:
                        state.Shown = true;
                        state.Clicked = true;
                        state.Closed = true;
                        break;
                    case NinBalloonTimeout:
                        if (!state.Shown) state.HiddenWithoutShow = true;
                        state.Closed = true;
                        break;
                    case NinBalloonHide:
                        if (!state.Shown) state.HiddenWithoutShow = true;
                        state.Closed = true;
                        break;
                }
                return IntPtr.Zero;
            }
        }
        catch
        {
            // Never let a managed exception cross the native Win32 WndProc boundary.
        }

        return DefWindowProcW(hWnd, msg, wParam, lParam);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        queue.Writer.TryComplete();
        try { disposeCts.Cancel(); } catch (ObjectDisposedException) { }
        try { workerTask.Wait(TimeSpan.FromSeconds(2)); } catch { }
        disposeCts.Dispose();
        if (activeStaGate.CurrentCount > 0)
        {
            activeStaGate.Dispose();
        }
    }

    private sealed class DispatchProgress
    {
        public volatile bool HandedOffToShell;
    }

    private sealed class CallbackState
    {
        public volatile bool Shown;
        public volatile bool Clicked;
        public volatile bool HiddenWithoutShow;
        public volatile bool Closed;
    }

    private sealed record QueuedNotification(NotificationMessage Message, Action<NotificationDeliveryResult>? OnCompleted);

    private delegate IntPtr WndProcDelegate(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WndClassExW
    {
        public uint cbSize;
        public uint style;
        public IntPtr lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public IntPtr hInstance;
        public IntPtr hIcon;
        public IntPtr hCursor;
        public IntPtr hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
        public IntPtr hIconSm;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeMsg
    {
        public IntPtr hwnd;
        public uint message;
        public IntPtr wParam;
        public IntPtr lParam;
        public uint time;
        public int ptX;
        public int ptY;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NotifyIconDataW
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szTip;
        public uint dwState;
        public uint dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string szInfo;
        public uint uTimeoutOrVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true, CallingConvention = CallingConvention.Winapi)]
    private static extern bool Shell_NotifyIconW(uint dwMessage, ref NotifyIconDataW lpData);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true, CallingConvention = CallingConvention.Winapi)]
    private static extern ushort RegisterClassExW(ref WndClassExW lpWndClass);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true, CallingConvention = CallingConvention.Winapi)]
    private static extern bool UnregisterClassW(string lpClassName, IntPtr hInstance);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true, CallingConvention = CallingConvention.Winapi)]
    private static extern IntPtr CreateWindowExW(
        uint dwExStyle, string lpClassName, string lpWindowName, uint dwStyle,
        int x, int y, int nWidth, int nHeight,
        IntPtr hWndParent, IntPtr hMenu, IntPtr hInstance, IntPtr lpParam);

    [DllImport("user32.dll", SetLastError = true, CallingConvention = CallingConvention.Winapi)]
    private static extern bool DestroyWindow(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Winapi)]
    private static extern IntPtr DefWindowProcW(IntPtr hWnd, uint uMsg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Winapi)]
    private static extern IntPtr LoadIconW(IntPtr hInstance, IntPtr lpIconName);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Winapi)]
    private static extern bool PeekMessageW(out NativeMsg lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax, uint wRemoveMsg);

    [DllImport("user32.dll", CallingConvention = CallingConvention.Winapi)]
    private static extern bool TranslateMessage(ref NativeMsg lpMsg);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Winapi)]
    private static extern IntPtr DispatchMessageW(ref NativeMsg lpMsg);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true, CallingConvention = CallingConvention.Winapi)]
    private static extern IntPtr LoadImageW(IntPtr hInst, string name, uint type, int cx, int cy, uint fuLoad);

    [DllImport("user32.dll", SetLastError = true, CallingConvention = CallingConvention.Winapi)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Winapi)]
    private static extern IntPtr GetModuleHandleW(string? lpModuleName);
}
