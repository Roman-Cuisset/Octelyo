using System.Runtime.InteropServices;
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
/// On Windows 10/11, the Shell automatically presents <c>NIF_INFO</c> notifications through the native
/// Toast / Notification Center pipeline while respecting Focus Assist / Do Not Disturb
/// (<c>NIIF_RESPECT_QUIET_TIME</c>). Requires no paid certificate, no MSIX identity,
/// no registry modification, no NuGet package, and no permanent background process.
/// </summary>
public sealed class WindowsShellNotificationService : INotificationService
{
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
    private const uint NiifRespectQuietTime = 0x00000080;
    private const uint WmUser = 0x0400;
    private const uint WmDestroy = 0x0002;
    private const uint NotifyMessage = WmUser + 0x42;
    private const uint WsPopup = 0x80000000;
    private const int QuietDisplayHoldMs = 4500;
    private static readonly IntPtr IdiApplication = new(32512);

    private readonly Lock sync = new();

    public NotificationDeliveryResult Send(NotificationMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (!OperatingSystem.IsWindows())
        {
            return new NotificationDeliveryResult(NotificationDeliveryStatus.Unavailable, BackendName, "not_windows");
        }

        // Session 0 / non-interactive hosts cannot display Shell notifications reliably.
        if (!Environment.UserInteractive)
        {
            return new NotificationDeliveryResult(NotificationDeliveryStatus.Unavailable, BackendName, "non_interactive_session");
        }

        try
        {
            var tcs = new TaskCompletionSource<NotificationDeliveryResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            var thread = new Thread(() =>
            {
                try
                {
                    var result = SendOnStaThread(message);
                    tcs.TrySetResult(result);
                }
                catch (Exception ex)
                {
                    tcs.TrySetResult(new NotificationDeliveryResult(NotificationDeliveryStatus.Failed, BackendName, ex.Message));
                }
            })
            {
                IsBackground = true,
                Name = "Octelyo.WinNotify"
            };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();

            return tcs.Task.Wait(TimeSpan.FromSeconds(8))
                ? tcs.Task.Result
                : new NotificationDeliveryResult(NotificationDeliveryStatus.Failed, BackendName, "notification_timeout");
        }
        catch (Exception ex)
        {
            return new NotificationDeliveryResult(NotificationDeliveryStatus.Failed, BackendName, ex.Message);
        }
    }

    private NotificationDeliveryResult SendOnStaThread(NotificationMessage message)
    {
        lock (sync)
        {
            var className = "OctelyoNotifyWndClass";
            var hInstance = GetModuleHandleW(null);
            WndProcDelegate wndProc = DefWindowProcW;

            var wc = new WndClassExW
            {
                cbSize = (uint)Marshal.SizeOf<WndClassExW>(),
                lpfnWndProc = Marshal.GetFunctionPointerForDelegate(wndProc),
                hInstance = hInstance,
                lpszClassName = className
            };
            RegisterClassExW(ref wc); // Returns 0 if already registered; safe to ignore.

            var hwnd = CreateWindowExW(0, className, "Octelyo", WsPopup, 0, 0, 0, 0, IntPtr.Zero, IntPtr.Zero, hInstance, IntPtr.Zero);
            if (hwnd == IntPtr.Zero)
            {
                var err = Marshal.GetLastWin32Error();
                return new NotificationDeliveryResult(NotificationDeliveryStatus.Failed, BackendName, $"create_window_failed_{err}");
            }

            var nid = new NotifyIconDataW
            {
                cbSize = (uint)Marshal.SizeOf<NotifyIconDataW>(),
                hWnd = hwnd,
                uID = (uint)(Math.Abs(message.Tag.GetHashCode(StringComparison.Ordinal)) % 60_000 + 1),
                uFlags = NifMessage | NifIcon | NifTip,
                uCallbackMessage = NotifyMessage,
                hIcon = LoadIconW(IntPtr.Zero, IdiApplication),
                szTip = "Octelyo",
                szInfoTitle = Truncate(message.Title, 63),
                szInfo = Truncate(message.Body, 255),
                dwInfoFlags = NiifRespectQuietTime | message.Severity switch
                {
                    NotificationSeverity.Critical => NiifError,
                    NotificationSeverity.Warning => NiifWarning,
                    _ => NiifInfo
                },
                uTimeoutOrVersion = 4000
            };

            try
            {
                if (!Shell_NotifyIconW(NimAdd, ref nid))
                {
                    var addErr = Marshal.GetLastWin32Error();
                    return new NotificationDeliveryResult(NotificationDeliveryStatus.Unavailable, BackendName, $"shell_notify_add_failed_{addErr}");
                }

                // Trigger NIF_INFO delivery cleanly.
                nid.uFlags = NifInfo;
                var modified = Shell_NotifyIconW(NimModify, ref nid);
                if (!modified)
                {
                    var modErr = Marshal.GetLastWin32Error();
                    return new NotificationDeliveryResult(NotificationDeliveryStatus.Failed, BackendName, $"shell_notify_mod_failed_{modErr}");
                }

                // Pump window messages briefly so Explorer hands off the notification to Action Center before cleanup.
                var deadline = Environment.TickCount64 + QuietDisplayHoldMs;
                while (Environment.TickCount64 < deadline)
                {
                    while (PeekMessageW(out var msg, hwnd, 0, 0, 1))
                    {
                        if (msg.message == WmDestroy) break;
                        TranslateMessage(ref msg);
                        DispatchMessageW(ref msg);
                    }
                    Thread.Sleep(50);
                }

                return new NotificationDeliveryResult(NotificationDeliveryStatus.Delivered, BackendName);
            }
            finally
            {
                Shell_NotifyIconW(NimDelete, ref nid);
                DestroyWindow(hwnd);
                GC.KeepAlive(wndProc);
            }
        }
    }

    private static string Truncate(string? value, int maxLen)
    {
        if (string.IsNullOrEmpty(value)) return string.Empty;
        return value.Length <= maxLen ? value : value[..(maxLen - 1)] + "…";
    }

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

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool Shell_NotifyIconW(uint dwMessage, ref NotifyIconDataW lpData);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ushort RegisterClassExW(ref WndClassExW lpWndClass);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowExW(
        uint dwExStyle, string lpClassName, string lpWindowName, uint dwStyle,
        int x, int y, int nWidth, int nHeight,
        IntPtr hWndParent, IntPtr hMenu, IntPtr hInstance, IntPtr lpParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyWindow(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr DefWindowProcW(IntPtr hWnd, uint uMsg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr LoadIconW(IntPtr hInstance, IntPtr lpIconName);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool PeekMessageW(out NativeMsg lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax, uint wRemoveMsg);

    [DllImport("user32.dll")]
    private static extern bool TranslateMessage(ref NativeMsg lpMsg);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr DispatchMessageW(ref NativeMsg lpMsg);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandleW(string? lpModuleName);
}
