using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Octelyo.Abstractions;

namespace Octelyo.Engine;

/// <summary>
/// Factory creating the appropriate platform-specific per-app traffic collector.
/// Returns <see cref="WindowsEtwAppTrafficCollector"/> on Windows and an honest unavailable
/// implementation on Linux/macOS until M9/M11 native collectors are implemented.
/// </summary>
public static class PlatformAppTrafficCollectorFactory
{
    public static IAppTrafficCollector Create(string scopeHash, bool excludeLoopback = true)
    {
        if (OperatingSystem.IsWindows())
        {
            return new WindowsEtwAppTrafficCollector(scopeHash, excludeLoopback);
        }

        return new UnsupportedPlatformAppTrafficCollector(
            OperatingSystem.IsLinux() ? "Linux (planned M9: eBPF/proc)" :
            OperatingSystem.IsMacOS() ? "macOS (planned M11: Network Statistics)" :
            "Unsupported OS");
    }
}

public sealed class UnsupportedPlatformAppTrafficCollector(string backendName) : IAppTrafficCollector
{
    public string BackendName { get; } = backendName;
    public bool IsSupported => false;
    public bool IsRunning => false;
    public bool HasRequiredPrivileges => false;
    public int NativeErrorCode => 0;
    public AppMonitoringState State => AppMonitoringState.Unavailable;
    public string? LastError => "Per-application network monitoring is not yet implemented on this platform.";

    public bool StartCapture() => false;
    public void StopCapture() { }
    public AppFlushBatch DrainPendingBatch(DateTimeOffset nowUtc) => new([], []);
    public IReadOnlyList<AppLiveRateSnapshot> GetCurrentRates(DateTimeOffset nowUtc) => [];
    public AppMonitoringStatusSnapshot GetStatusSnapshot(bool enabled, DateTimeOffset? lastFlushUtc) =>
        new(enabled, AppMonitoringState.Unavailable, BackendName, false, 0, LastError, 0, 0, 0, 0, lastFlushUtc, false, 0);
    public void Dispose() { }
}

/// <summary>
/// Native, dependency-free Windows ETW collector subscribing to <c>Microsoft-Windows-Kernel-Network</c>
/// (<c>{7dd42a49-5329-4832-8dfd-43d979153a88}</c>) for IPv4/IPv6 TCP and UDP Send/Recv events.
/// <para>
/// Privacy guarantee: ONLY reads <c>PID</c> (offset 0) and <c>size</c> (offset 4) plus an ephemeral
/// in-memory loopback check. Remote IP addresses, ports, DNS queries, URLs, payloads, and command lines
/// are NEVER copied, logged, formatted, or persisted.
/// </para>
/// <para>
/// Privilege model: Windows requires either Administrator elevation or membership in
/// <c>Performance Log Users</c> to start a real-time kernel network ETW session. When denied
/// (<c>ERROR_ACCESS_DENIED = 5</c>), this collector never modifies Windows groups or security policies;
/// it transitions cleanly to <see cref="AppMonitoringState.InsufficientPrivileges"/> with zero CPU usage.
/// </para>
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsEtwAppTrafficCollector : IAppTrafficCollector
{
    public const string ProviderName = "Microsoft-Windows-Kernel-Network";
    private static readonly Guid KernelNetworkProviderGuid = new("7dd42a49-5329-4832-8dfd-43d979153a88");

    // Confirmed via `wevtutil gp Microsoft-Windows-Kernel-Network`:
    private const ulong KeywordIpv4 = 0x10;
    private const ulong KeywordIpv6 = 0x20;
    private const ulong KeywordAllIp = KeywordIpv4 | KeywordIpv6;
    private const byte TraceLevelInformation = 4;

    private const ushort EventTcpV4Send = 10;
    private const ushort EventTcpV4Recv = 11;
    private const ushort EventTcpV6Send = 26;
    private const ushort EventTcpV6Recv = 27;
    private const ushort EventUdpV4Send = 42;
    private const ushort EventUdpV4Recv = 43;
    private const ushort EventUdpV6Send = 58;
    private const ushort EventUdpV6Recv = 59;

    private const uint ErrorSuccess = 0;
    private const uint ErrorAccessDenied = 5;
    private const uint ErrorAlreadyExists = 183;
    private const uint EventTraceControlStop = 1;
    private const uint EventTraceControlQuery = 0;
    private const uint EventTraceRealTimeMode = 0x00000100;
    private const uint WnodeFlagTracedGuid = 0x00020000;
    private const uint ProcessTraceModeRealTime = 0x00000100;
    private const uint ProcessTraceModeEventRecord = 0x10000000;
    private const uint EnableControlCodeEnableProvider = 1;
    private static readonly ulong InvalidTraceHandle = ulong.MaxValue;

    private readonly string sessionName;
    private readonly bool excludeLoopback;
    private readonly ProcessIdentityResolver resolver = new();
    private readonly AppTrafficAggregator aggregator = new();
    private readonly Lock sync = new();

    private EventRecordCallbackDelegate? eventCallback;
    private ulong sessionHandle;
    private ulong consumerHandle = InvalidTraceHandle;
    private Thread? traceThread;
    private volatile bool running;
    private volatile bool hasRequiredPrivileges = true;
    private int nativeErrorCode;
    private AppMonitoringState state = AppMonitoringState.Disabled;
    private string? lastError;
    private long lastReportedEventsLost;
    private long lastReportedBuffersLost;

    public WindowsEtwAppTrafficCollector(string scopeHash, bool excludeLoopback = true)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(scopeHash);
        sessionName = $"Octelyo-PerApp-{scopeHash[..Math.Min(12, scopeHash.Length)]}";
        this.excludeLoopback = excludeLoopback;
    }

    public string BackendName => $"Windows ETW ({ProviderName})";
    public bool IsSupported => true;
    public bool IsRunning => running;
    public bool HasRequiredPrivileges => hasRequiredPrivileges;
    public int NativeErrorCode => Volatile.Read(ref nativeErrorCode);
    public AppMonitoringState State
    {
        get { lock (sync) return state; }
    }
    public string? LastError
    {
        get { lock (sync) return lastError; }
    }

    /// <summary>
    /// Fast, non-intrusive probe verifying whether the current Windows token can open real-time
    /// kernel network ETW sessions (without modifying any group membership or policy).
    /// </summary>
    public static bool CanStartKernelNetworkTrace(out int errorCode)
    {
        var probeName = $"Octelyo-Probe-{Guid.NewGuid():N}"[..24];
        var buffer = AllocatePropertiesBuffer(probeName, out _);
        try
        {
            var status = NativeStartTraceW(out var handle, probeName, buffer);
            errorCode = (int)status;
            if (status == ErrorSuccess)
            {
                _ = NativeControlTraceW(handle, probeName, buffer, EventTraceControlStop);
                return true;
            }
            return false;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    public bool StartCapture()
    {
        lock (sync)
        {
            if (running) return true;

            lastReportedEventsLost = 0;
            lastReportedBuffersLost = 0;
            nativeErrorCode = 0;
            lastError = null;

            var propsBuffer = AllocatePropertiesBuffer(sessionName, out _);
            try
            {
                // Clean up any stale session with our exact private name (never touches any other app's session).
                var startStatus = NativeStartTraceW(out var handle, sessionName, propsBuffer);
                if (startStatus == ErrorAlreadyExists)
                {
                    _ = NativeControlTraceW(0, sessionName, propsBuffer, EventTraceControlStop);
                    Marshal.FreeHGlobal(propsBuffer);
                    propsBuffer = AllocatePropertiesBuffer(sessionName, out _);
                    startStatus = NativeStartTraceW(out handle, sessionName, propsBuffer);
                }

                if (startStatus == ErrorAccessDenied)
                {
                    hasRequiredPrivileges = false;
                    nativeErrorCode = (int)startStatus;
                    state = AppMonitoringState.InsufficientPrivileges;
                    lastError = "Windows requires Administrator rights or 'Performance Log Users' membership to start a real-time kernel network ETW trace.";
                    return false;
                }

                if (startStatus != ErrorSuccess)
                {
                    nativeErrorCode = (int)startStatus;
                    state = AppMonitoringState.Error;
                    lastError = $"StartTraceW failed with Win32 error {startStatus}.";
                    return false;
                }

                sessionHandle = handle;
                var providerGuid = KernelNetworkProviderGuid;
                var enableStatus = NativeEnableTraceEx2(
                    handle,
                    ref providerGuid,
                    EnableControlCodeEnableProvider,
                    TraceLevelInformation,
                    KeywordAllIp,
                    matchAllKeyword: 0,
                    timeout: 0,
                    enableParameters: IntPtr.Zero);

                if (enableStatus != ErrorSuccess)
                {
                    _ = NativeControlTraceW(handle, sessionName, propsBuffer, EventTraceControlStop);
                    sessionHandle = 0;
                    nativeErrorCode = (int)enableStatus;
                    hasRequiredPrivileges = enableStatus != ErrorAccessDenied;
                    state = enableStatus == ErrorAccessDenied
                        ? AppMonitoringState.InsufficientPrivileges
                        : AppMonitoringState.Error;
                    lastError = $"EnableTraceEx2({ProviderName}) failed with Win32 error {enableStatus}.";
                    return false;
                }

                eventCallback = OnEventRecord;
                var logfile = new EventTraceLogfileW
                {
                    LoggerName = sessionName,
                    ProcessTraceMode = ProcessTraceModeRealTime | ProcessTraceModeEventRecord,
                    LogfileHeader = new byte[280],
                    EventRecordCallback = Marshal.GetFunctionPointerForDelegate(eventCallback)
                };

                consumerHandle = NativeOpenTraceW(ref logfile);
                if (consumerHandle == InvalidTraceHandle)
                {
                    var openErr = Marshal.GetLastWin32Error();
                    _ = NativeControlTraceW(handle, sessionName, propsBuffer, EventTraceControlStop);
                    sessionHandle = 0;
                    nativeErrorCode = openErr;
                    state = AppMonitoringState.Error;
                    lastError = $"OpenTraceW failed with Win32 error {openErr}.";
                    return false;
                }

                hasRequiredPrivileges = true;
                running = true;
                state = AppMonitoringState.ActiveNoData;

                var localHandle = consumerHandle;
                traceThread = new Thread(() => RunProcessTrace(localHandle))
                {
                    IsBackground = true,
                    Name = "Octelyo-ETW"
                };
                traceThread.Start();
                return true;
            }
            finally
            {
                Marshal.FreeHGlobal(propsBuffer);
            }
        }
    }

    public void StopCapture()
    {
        Thread? threadToJoin;
        ulong localSession;
        ulong localConsumer;

        lock (sync)
        {
            if (!running && sessionHandle == 0 && consumerHandle == InvalidTraceHandle)
            {
                state = hasRequiredPrivileges ? AppMonitoringState.Disabled : AppMonitoringState.InsufficientPrivileges;
                return;
            }

            running = false;
            localSession = sessionHandle;
            localConsumer = consumerHandle;
            threadToJoin = traceThread;
            sessionHandle = 0;
            consumerHandle = InvalidTraceHandle;
            traceThread = null;
        }

        if (localSession != 0)
        {
            var stopProps = AllocatePropertiesBuffer(sessionName, out _);
            try
            {
                _ = NativeControlTraceW(localSession, sessionName, stopProps, EventTraceControlStop);
                CaptureLostEventCounts(stopProps, DateTimeOffset.UtcNow);
            }
            finally
            {
                Marshal.FreeHGlobal(stopProps);
            }
        }

        if (localConsumer != InvalidTraceHandle)
        {
            try { _ = NativeCloseTrace(localConsumer); }
            catch { }
        }

        if (threadToJoin is not null && !threadToJoin.Join(TimeSpan.FromSeconds(3)))
        {
            // Thread is still exiting ProcessTrace asynchronously.
        }

        lock (sync)
        {
            if (state is AppMonitoringState.Active or AppMonitoringState.ActiveNoData or AppMonitoringState.Partial)
            {
                state = AppMonitoringState.Disabled;
            }
        }
    }

    public AppFlushBatch DrainPendingBatch(DateTimeOffset nowUtc)
    {
        if (running)
        {
            PollLostEventCounts(nowUtc);
        }
        resolver.PruneExitedProcesses();
        return aggregator.Drain(nowUtc);
    }

    public IReadOnlyList<AppLiveRateSnapshot> GetCurrentRates(DateTimeOffset nowUtc)
    {
        if (!running) return [];
        return aggregator.SnapshotAndResetRates(nowUtc);
    }

    public AppMonitoringStatusSnapshot GetStatusSnapshot(bool enabled, DateTimeOffset? lastFlushUtc)
    {
        if (running)
        {
            PollLostEventCounts(DateTimeOffset.UtcNow);
        }

        var (processed, lost, bufLost, apps, hasVpn, unidBytes) = aggregator.GetTotals();
        AppMonitoringState currentState;
        string? detail;
        int errCode;
        bool privOk;

        lock (sync)
        {
            errCode = nativeErrorCode;
            detail = lastError;
            privOk = hasRequiredPrivileges;
            currentState = !enabled
                ? AppMonitoringState.Disabled
                : state is AppMonitoringState.InsufficientPrivileges or AppMonitoringState.Error or AppMonitoringState.Unavailable
                    ? state
                    : (lost > 0 || bufLost > 0 || unidBytes > 0)
                        ? AppMonitoringState.Partial
                        : processed > 0
                            ? AppMonitoringState.Active
                            : AppMonitoringState.ActiveNoData;
        }

        return new AppMonitoringStatusSnapshot(
            enabled,
            currentState,
            BackendName,
            privOk,
            errCode,
            detail,
            processed,
            lost,
            bufLost,
            apps,
            lastFlushUtc,
            hasVpn,
            unidBytes);
    }

    private void RunProcessTrace(ulong traceHandle)
    {
        try
        {
            var handles = new[] { traceHandle };
            var status = NativeProcessTrace(handles, 1, IntPtr.Zero, IntPtr.Zero);
            if (running && status != ErrorSuccess)
            {
                lock (sync)
                {
                    nativeErrorCode = (int)status;
                    state = AppMonitoringState.Error;
                    lastError = $"ProcessTrace exited with Win32 error {status}.";
                    running = false;
                }
            }
        }
        catch (Exception ex)
        {
            lock (sync)
            {
                state = AppMonitoringState.Error;
                lastError = ex.Message;
                running = false;
            }
        }
    }

    private void OnEventRecord(IntPtr recordPtr)
    {
        if (recordPtr == IntPtr.Zero || !running) return;

        try
        {
            var record = Marshal.PtrToStructure<EventRecord>(recordPtr);
            if (record.EventHeader.ProviderId != KernelNetworkProviderGuid)
            {
                return;
            }

            var eventId = record.EventHeader.EventDescriptor.Id;
            bool isSend, isUdp, isIpv6;
            switch (eventId)
            {
                case EventTcpV4Send: isSend = true; isUdp = false; isIpv6 = false; break;
                case EventTcpV4Recv: isSend = false; isUdp = false; isIpv6 = false; break;
                case EventTcpV6Send: isSend = true; isUdp = false; isIpv6 = true; break;
                case EventTcpV6Recv: isSend = false; isUdp = false; isIpv6 = true; break;
                case EventUdpV4Send: isSend = true; isUdp = true; isIpv6 = false; break;
                case EventUdpV4Recv: isSend = false; isUdp = true; isIpv6 = false; break;
                case EventUdpV6Send: isSend = true; isUdp = true; isIpv6 = true; break;
                case EventUdpV6Recv: isSend = false; isUdp = true; isIpv6 = true; break;
                default:
                    // Explicitly ignore Connect/Disconnect/Retransmit/Accept/Fail events.
                    return;
            }

            // Minimum required payload: PID (4 bytes) + size (4 bytes).
            if (record.UserData == IntPtr.Zero || record.UserDataLength < 8) return;

            var pid = (uint)Marshal.ReadInt32(record.UserData, 0);
            var size = (uint)Marshal.ReadInt32(record.UserData, 4);
            if (size == 0) return;

            // Ephemeral in-memory loopback check ONLY. Remote IPs/ports are NEVER copied, logged, or persisted.
            if (excludeLoopback && IsLoopbackInMemory(record.UserData, record.UserDataLength, isIpv6))
            {
                return;
            }

            var identity = resolver.Resolve(pid);
            var timestampUtc = record.EventHeader.TimeStamp > 0
                ? DateTimeOffset.FromFileTime(record.EventHeader.TimeStamp).ToUniversalTime()
                : DateTimeOffset.UtcNow;

            aggregator.Record(identity, size, isSend, isUdp, timestampUtc);
        }
        catch
        {
            // Never allow a managed exception to escape an unmanaged ETW callback.
        }
    }

    private static bool IsLoopbackInMemory(IntPtr userData, ushort length, bool isIpv6)
    {
        if (!isIpv6)
        {
            if (length < 16) return false;
            var daddr = (uint)Marshal.ReadInt32(userData, 8);
            var saddr = (uint)Marshal.ReadInt32(userData, 12);
            return (daddr & 0xFF) == 127 && (saddr & 0xFF) == 127;
        }

        if (length < 40) return false;
        // IPv6 ::1 is 15 zero bytes followed by 0x01.
        for (var i = 0; i < 15; i++)
        {
            if (Marshal.ReadByte(userData, 8 + i) != 0 || Marshal.ReadByte(userData, 24 + i) != 0)
                return false;
        }
        return Marshal.ReadByte(userData, 8 + 15) == 1 && Marshal.ReadByte(userData, 24 + 15) == 1;
    }

    private void PollLostEventCounts(DateTimeOffset nowUtc)
    {
        ulong localSession;
        lock (sync) localSession = sessionHandle;
        if (localSession == 0) return;

        var propsBuffer = AllocatePropertiesBuffer(sessionName, out _);
        try
        {
            if (NativeControlTraceW(localSession, sessionName, propsBuffer, EventTraceControlQuery) == ErrorSuccess)
            {
                CaptureLostEventCounts(propsBuffer, nowUtc);
            }
        }
        finally
        {
            Marshal.FreeHGlobal(propsBuffer);
        }
    }

    private void CaptureLostEventCounts(IntPtr propsBuffer, DateTimeOffset nowUtc)
    {
        var props = Marshal.PtrToStructure<EventTraceProperties>(propsBuffer);
        var eventsLost = (long)props.EventsLost;
        var buffersLost = (long)props.LogBuffersLost + props.RealTimeBuffersLost;

        var deltaEvents = eventsLost - Interlocked.Exchange(ref lastReportedEventsLost, eventsLost);
        var deltaBuffers = buffersLost - Interlocked.Exchange(ref lastReportedBuffersLost, buffersLost);
        if (deltaEvents > 0 || deltaBuffers > 0)
        {
            aggregator.RecordLossDelta(deltaEvents, deltaBuffers, nowUtc, "etw_events_lost");
        }
    }

    private static IntPtr AllocatePropertiesBuffer(string sessionName, out int totalSize)
    {
        var propsSize = Marshal.SizeOf<EventTraceProperties>();
        const int stringAreaBytes = 1024;
        totalSize = propsSize + stringAreaBytes;
        var buffer = Marshal.AllocHGlobal(totalSize);

        // Zero-initialize buffer cleanly.
        for (var i = 0; i < totalSize; i++) Marshal.WriteByte(buffer, i, 0);

        var props = new EventTraceProperties
        {
            Wnode = new WnodeHeader
            {
                BufferSize = (uint)totalSize,
                Flags = WnodeFlagTracedGuid,
                ClientContext = 1 // QueryPerformanceCounter timestamps
            },
            BufferSize = 64,       // 64 KiB ETW buffers
            MinimumBuffers = 4,    // ~256 KiB baseline
            MaximumBuffers = 16,   // ~1 MiB upper cap
            LogFileMode = EventTraceRealTimeMode,
            FlushTimer = 1,
            LoggerNameOffset = (uint)propsSize
        };
        Marshal.StructureToPtr(props, buffer, fDeleteOld: false);

        var nameBytes = System.Text.Encoding.Unicode.GetBytes(sessionName + "\0");
        Marshal.Copy(nameBytes, 0, buffer + propsSize, Math.Min(nameBytes.Length, stringAreaBytes - 2));
        return buffer;
    }

    public void Dispose()
    {
        StopCapture();
    }

    private delegate void EventRecordCallbackDelegate(IntPtr eventRecord);

    [StructLayout(LayoutKind.Sequential)]
    private struct WnodeHeader
    {
        public uint BufferSize;
        public uint ProviderId;
        public ulong HistoricalContext;
        public long TimeStamp;
        public Guid Guid;
        public uint ClientContext;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct EventTraceProperties
    {
        public WnodeHeader Wnode;
        public uint BufferSize;
        public uint MinimumBuffers;
        public uint MaximumBuffers;
        public uint MaximumFileSize;
        public uint LogFileMode;
        public uint FlushTimer;
        public uint EnableFlags;
        public int AgeLimit;
        public uint NumberOfBuffers;
        public uint FreeBuffers;
        public uint EventsLost;
        public uint BuffersWritten;
        public uint LogBuffersLost;
        public uint RealTimeBuffersLost;
        public IntPtr LoggerThreadId;
        public uint LogFileNameOffset;
        public uint LoggerNameOffset;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct EventDescriptor
    {
        public ushort Id;
        public byte Version;
        public byte Channel;
        public byte Level;
        public byte Opcode;
        public ushort Task;
        public ulong Keyword;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct EventHeader
    {
        public ushort Size;
        public ushort HeaderType;
        public ushort Flags;
        public ushort EventProperty;
        public uint ThreadId;
        public uint ProcessId;
        public long TimeStamp;
        public Guid ProviderId;
        public EventDescriptor EventDescriptor;
        public ulong ProcessorTime;
        public Guid ActivityId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct EtwBufferContext
    {
        public ushort ProcessorIndex;
        public ushort LoggerId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct EventRecord
    {
        public EventHeader EventHeader;
        public EtwBufferContext BufferContext;
        public ushort ExtendedDataCount;
        public ushort UserDataLength;
        public IntPtr ExtendedData;
        public IntPtr UserData;
        public IntPtr UserContext;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TraceLogfileHeader
    {
        public uint BufferSize;
        public uint Version;
        public uint ProviderVersion;
        public uint NumberOfProcessors;
        public long EndTime;
        public uint TimerResolution;
        public uint MaximumFileSize;
        public uint LogFileMode;
        public uint BuffersWritten;
        public Guid LogInstanceGuid;
        public IntPtr LoggerName;
        public IntPtr LogFileName;
        public IntPtr TimeZone; // 172 bytes inline in native TIME_ZONE_INFORMATION!
    }

    // Exact ABI layout matching native EVENT_TRACE_LOGFILEW on x64 and ARM64 (440 bytes total).
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct EventTraceLogfileW
    {
        public string? LogFileName;
        public string? LoggerName;
        public long CurrentTime;
        public uint BuffersRead;
        public uint ProcessTraceMode;
        public EventTraceNative CurrentEvent;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 280)]
        public byte[] LogfileHeader;
        public IntPtr BufferCallback;
        public uint BufferSize;
        public uint Filled;
        public uint EventsLost;
        public IntPtr EventRecordCallback;
        public uint IsKernelTrace;
        public IntPtr Context;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct EventTraceNative
    {
        public ushort Size;
        public byte HeaderType;
        public byte MarkerFlags;
        public ushort TypeAndLevel;
        public ushort Flags;
        public uint Version;
        public uint ThreadId;
        public uint ProcessId;
        public long TimeStamp;
        public Guid Guid;
        public ulong ProcessorTime;
        public uint InstanceId;
        public uint ParentInstanceId;
        public Guid ParentGuid;
        public IntPtr MofData;
        public uint MofLength;
        public uint BufferContext;
    }

    [DllImport("advapi32.dll", EntryPoint = "StartTraceW", CharSet = CharSet.Unicode)]
    private static extern uint NativeStartTraceW(out ulong sessionHandle, string sessionName, IntPtr properties);

    [DllImport("advapi32.dll", EntryPoint = "ControlTraceW", CharSet = CharSet.Unicode)]
    private static extern uint NativeControlTraceW(ulong sessionHandle, string sessionName, IntPtr properties, uint controlCode);

    [DllImport("advapi32.dll", EntryPoint = "EnableTraceEx2")]
    private static extern uint NativeEnableTraceEx2(
        ulong traceHandle,
        ref Guid providerId,
        uint controlCode,
        byte level,
        ulong matchAnyKeyword,
        ulong matchAllKeyword,
        uint timeout,
        IntPtr enableParameters);

    [DllImport("advapi32.dll", EntryPoint = "OpenTraceW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ulong NativeOpenTraceW(ref EventTraceLogfileW logfile);

    [DllImport("advapi32.dll", EntryPoint = "ProcessTrace")]
    private static extern uint NativeProcessTrace(ulong[] handleArray, uint handleCount, IntPtr startTime, IntPtr endTime);

    [DllImport("advapi32.dll", EntryPoint = "CloseTrace")]
    private static extern uint NativeCloseTrace(ulong traceHandle);
}
