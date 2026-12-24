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
    public static IAppTrafficCollector Create(
        string scopeHash,
        bool excludeLoopback = true,
        bool allowReplaceExistingSession = false)
    {
        if (OperatingSystem.IsWindows())
        {
            return new WindowsEtwAppTrafficCollector(scopeHash, excludeLoopback, allowReplaceExistingSession);
        }

        return new UnsupportedPlatformAppTrafficCollector(
            OperatingSystem.IsLinux() ? "Linux (planned in shared engine)" :
            OperatingSystem.IsMacOS() ? "macOS (planned in shared engine)" :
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
    public AppFlushBatch DrainPendingBatch(DateTimeOffset nowUtc) => new([], [], 0);
    public IReadOnlyList<AppLiveRateSnapshot> GetCurrentRates(DateTimeOffset nowUtc) => [];
    public AppMonitoringStatusSnapshot GetStatusSnapshot(bool enabled, DateTimeOffset? lastFlushUtc) =>
        new(enabled, AppMonitoringState.Unavailable, BackendName, false, 0, LastError, 0, 0, 0, 0, lastFlushUtc, false, 0);
    public void Dispose() { }
}

/// <summary>
/// Exposes exact unmanaged ETW struct sizes and offsets verified against Windows SDK 10.0.26100.0
/// (<c>evntrace.h</c>, <c>evntcons.h</c>, <c>wmistr.h</c>) for automated ABI regression tests.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed record EtwAbiLayoutReport(
    int WnodeHeaderSize,
    int EventTracePropertiesSize,
    int EventTracePropertiesLoggerNameOffset,
    int EventTraceHeaderSize,
    int EventTraceSize,
    int TimeZoneInformationSize,
    int TraceLogfileHeaderSize,
    int EventTraceLogfileWSize,
    int EventTraceLogfileWCurrentEventOffset,
    int EventTraceLogfileWLogfileHeaderOffset,
    int EventTraceLogfileWEventRecordCallbackOffset,
    int EventHeaderSize,
    int EventRecordSize,
    int EventRecordUserDataLengthOffset,
    int EventRecordUserDataOffset);

/// <summary>
/// Native, dependency-free Windows ETW collector subscribing to <c>Microsoft-Windows-Kernel-Network</c>
/// (<c>{7dd42a49-5329-4832-8dfd-43d979153a88}</c>) for IPv4/IPv6 TCP and UDP Send/Recv events.
/// <para>
/// Privacy guarantee: ONLY reads <c>PID</c> (offset 0) and <c>size</c> (offset 4) plus an ephemeral
/// in-memory loopback check (IPv4 <c>127.0.0.0/8</c>, IPv6 <c>::1</c>, and IPv4-mapped IPv6
/// <c>::ffff:127.0.0.0/104</c>). Remote IP addresses, ports, DNS queries, URLs, payloads, and
/// command lines are NEVER copied, logged, formatted, or persisted.
/// </para>
/// <para>
/// Privilege model: Windows requires Administrator rights or membership in <c>Performance Log Users</c>
/// to start a real-time kernel network ETW trace. On <c>ERROR_ACCESS_DENIED (5)</c>, this collector never
/// modifies Windows groups or security policies; it transitions cleanly to
/// <see cref="AppMonitoringState.InsufficientPrivileges"/> with zero CPU usage.
/// </para>
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsEtwAppTrafficCollector : IAppTrafficCollector
{
    public const string ProviderName = "Microsoft-Windows-Kernel-Network";
    private static readonly Guid KernelNetworkProviderGuid = new("7dd42a49-5329-4832-8dfd-43d979153a88");

    // Confirmed via `wevtutil gp Microsoft-Windows-Kernel-Network` on Windows 11 26H2:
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

    // Deliberately ignored (non-data or retransmission) events from Microsoft-Windows-Kernel-Network:
    private const ushort EventTcpV4Connect = 12;
    private const ushort EventTcpV4Disconnect = 13;
    private const ushort EventTcpV4Retransmit = 14;
    private const ushort EventTcpV4Accept = 15;
    private const ushort EventTcpV4Reconnect = 16;
    private const ushort EventTcpV4Fail = 17;
    private const ushort EventTcpV4TcpCopy = 18;
    private const ushort EventTcpV6Connect = 28;
    private const ushort EventTcpV6Disconnect = 29;
    private const ushort EventTcpV6Retransmit = 30;
    private const ushort EventTcpV6Accept = 31;
    private const ushort EventTcpV6Reconnect = 32;
    private const ushort EventTcpV6Fail = 33;
    private const ushort EventTcpV6TcpCopy = 34;
    private const ushort EventUdpV4Fail = 49;

    private const uint ErrorSuccess = 0;
    private const uint ErrorAccessDenied = 5;
    private const uint ErrorAlreadyExists = 183;
    private const uint EventTraceControlQuery = 0;
    private const uint EventTraceControlStop = 1;
    private const uint EventTraceRealTimeMode = 0x00000100;
    private const uint WnodeFlagTracedGuid = 0x00020000;
    private const uint ProcessTraceModeRealTime = 0x00000100;
    private const uint ProcessTraceModeEventRecord = 0x10000000;
    private const uint EnableControlCodeEnableProvider = 1;
    private static readonly ulong InvalidTraceHandle = ulong.MaxValue;
    private static readonly long MaxValidFileTime = DateTimeOffset.MaxValue.ToFileTime();

    private readonly string sessionName;
    private readonly bool excludeLoopback;
    private readonly bool allowReplaceExistingSession;
    private readonly ProcessIdentityResolver resolver = new();
    private readonly AppTrafficAggregator aggregator = new();
    private readonly Lock sync = new();

    private EventRecordCallbackDelegate? eventCallback;
    private ulong sessionHandle;
    private ulong consumerHandle = InvalidTraceHandle;
    private Thread? traceThread;
    private long lifecycleGeneration;
    private volatile bool running;
    private volatile bool hasRequiredPrivileges = true;
    private int nativeErrorCode;
    private AppMonitoringState state = AppMonitoringState.Disabled;
    private string? lastError;
    private long lastReportedEventsLost;
    private long lastReportedBuffersLost;

    // Non-sensitive diagnostic counters (never store IPs, ports, payloads, or PIDs).
    private long invalidEventCount;
    private long unrecognizedEventCount;
    private long decodeErrorCount;
    private long timestampFallbackCount;
    private long ignoredControlEventCount;

    public WindowsEtwAppTrafficCollector(
        string scopeHash,
        bool excludeLoopback = true,
        bool allowReplaceExistingSession = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(scopeHash);
        // Full 16-char SHA-256 scope hash avoids collisions across distinct Octelyo data directories.
        var suffix = scopeHash.Length > 16 ? scopeHash[..16] : scopeHash;
        sessionName = $"Octelyo-PerApp-{suffix}";
        this.excludeLoopback = excludeLoopback;
        this.allowReplaceExistingSession = allowReplaceExistingSession;
    }

    public string BackendName => $"Windows ETW ({ProviderName})";
    public bool IsSupported => true;
    public bool IsRunning => running;
    public bool HasRequiredPrivileges => hasRequiredPrivileges;
    public int NativeErrorCode => Volatile.Read(ref nativeErrorCode);
    public long InvalidEventCount => Interlocked.Read(ref invalidEventCount);
    public long UnrecognizedEventCount => Interlocked.Read(ref unrecognizedEventCount);
    public long DecodeErrorCount => Interlocked.Read(ref decodeErrorCount);
    public long TimestampFallbackCount => Interlocked.Read(ref timestampFallbackCount);
    public long IgnoredControlEventCount => Interlocked.Read(ref ignoredControlEventCount);

    public AppMonitoringState State
    {
        get { lock (sync) return state; }
    }

    public string? LastError
    {
        get { lock (sync) return lastError; }
    }

    public static EtwAbiLayoutReport GetAbiLayoutReport() => new(
        WnodeHeaderSize: Marshal.SizeOf<WnodeHeader>(),
        EventTracePropertiesSize: Marshal.SizeOf<EventTraceProperties>(),
        EventTracePropertiesLoggerNameOffset: (int)Marshal.OffsetOf<EventTraceProperties>(nameof(EventTraceProperties.LoggerNameOffset)),
        EventTraceHeaderSize: Marshal.SizeOf<EventTraceHeaderNative>(),
        EventTraceSize: Marshal.SizeOf<EventTraceNative>(),
        TimeZoneInformationSize: Marshal.SizeOf<TimeZoneInformationNative>(),
        TraceLogfileHeaderSize: Marshal.SizeOf<TraceLogfileHeaderNative>(),
        EventTraceLogfileWSize: Marshal.SizeOf<EventTraceLogfileW>(),
        EventTraceLogfileWCurrentEventOffset: (int)Marshal.OffsetOf<EventTraceLogfileW>(nameof(EventTraceLogfileW.CurrentEvent)),
        EventTraceLogfileWLogfileHeaderOffset: (int)Marshal.OffsetOf<EventTraceLogfileW>(nameof(EventTraceLogfileW.LogfileHeader)),
        EventTraceLogfileWEventRecordCallbackOffset: (int)Marshal.OffsetOf<EventTraceLogfileW>(nameof(EventTraceLogfileW.EventRecordCallback)),
        EventHeaderSize: Marshal.SizeOf<EventHeader>(),
        EventRecordSize: Marshal.SizeOf<EventRecord>(),
        EventRecordUserDataLengthOffset: (int)Marshal.OffsetOf<EventRecord>(nameof(EventRecord.UserDataLength)),
        EventRecordUserDataOffset: (int)Marshal.OffsetOf<EventRecord>(nameof(EventRecord.UserData)));

    /// <summary>
    /// Fast, non-intrusive probe verifying whether the current Windows token can start real-time
    /// ETW trace sessions (without modifying any group membership or policy).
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

    /// <summary>
    /// Ephemeral, pure loopback classification helper for IPv4, IPv6 (<c>::1</c>),
    /// and dual-stack IPv4-mapped IPv6 (<c>::ffff:127.0.0.0/104</c>).
    /// Never allocates, logs, or retains IP bytes.
    /// </summary>
    public static bool IsLoopbackIpv4(uint daddrNetworkOrder, uint saddrNetworkOrder) =>
        (daddrNetworkOrder & 0xFF) == 127 && (saddrNetworkOrder & 0xFF) == 127;

    public static bool IsLoopbackIpv6Address(ReadOnlySpan<byte> addr16)
    {
        if (addr16.Length < 16) return false;

        // Check ::1 (15 zero bytes followed by 0x01).
        var firstTenZero = true;
        for (var i = 0; i < 10; i++)
        {
            if (addr16[i] != 0)
            {
                firstTenZero = false;
                break;
            }
        }
        if (!firstTenZero) return false;

        if (addr16[10] == 0 && addr16[11] == 0 &&
            addr16[12] == 0 && addr16[13] == 0 && addr16[14] == 0 && addr16[15] == 1)
        {
            return true;
        }

        // Check IPv4-mapped IPv6 loopback: ::ffff:127.x.x.x
        return addr16[10] == 0xFF && addr16[11] == 0xFF && addr16[12] == 127;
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
                var startStatus = NativeStartTraceW(out var handle, sessionName, propsBuffer);
                if (startStatus == ErrorAlreadyExists)
                {
                    if (!allowReplaceExistingSession)
                    {
                        // Refuse to stop a session that may belong to another active instance.
                        nativeErrorCode = (int)startStatus;
                        state = AppMonitoringState.Error;
                        lastError = $"ETW session '{sessionName}' already exists (owned by another active instance or stale crash leftover).";
                        return false;
                    }

                    // Caller holds exclusive collector.lock for this data directory, so replacing
                    // a leftover session bearing our exact directory-scoped name is safe.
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

                var generation = ++lifecycleGeneration;
                var callback = new EventRecordCallbackDelegate(ptr => OnEventRecord(ptr, generation));
                eventCallback = callback;

                var logfile = CreateEmptyLogfile(sessionName, Marshal.GetFunctionPointerForDelegate(callback));
                consumerHandle = NativeOpenTraceW(ref logfile);
                if (consumerHandle == InvalidTraceHandle)
                {
                    var openErr = Marshal.GetLastWin32Error();
                    _ = NativeControlTraceW(handle, sessionName, propsBuffer, EventTraceControlStop);
                    sessionHandle = 0;
                    eventCallback = null;
                    nativeErrorCode = openErr;
                    state = AppMonitoringState.Error;
                    lastError = $"OpenTraceW failed with Win32 error {openErr}.";
                    return false;
                }

                hasRequiredPrivileges = true;
                running = true;
                state = AppMonitoringState.ActiveNoData;

                var localHandle = consumerHandle;
                var localSession = sessionHandle;
                traceThread = new Thread(() => RunProcessTrace(localHandle, localSession, generation, callback))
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
            if (!running && sessionHandle == 0 && consumerHandle == InvalidTraceHandle && traceThread is null)
            {
                state = hasRequiredPrivileges ? AppMonitoringState.Disabled : AppMonitoringState.InsufficientPrivileges;
                return;
            }

            // Advance generation BEFORE flipping running=false so exiting thread knows stop was intentional.
            lifecycleGeneration++;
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

        var joined = threadToJoin is null || threadToJoin.Join(TimeSpan.FromSeconds(3));

        lock (sync)
        {
            // Clear callback reference ONLY once the native ProcessTrace thread has exited,
            // guaranteeing unmanaged code cannot invoke a collected delegate.
            if (joined)
            {
                eventCallback = null;
            }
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

    public void ConfirmBatchPersisted(long batchId) => aggregator.ConfirmBatch(batchId);

    public void RequeueBatchAfterFailure(long batchId) => aggregator.RequeueBatch(batchId);

    public IReadOnlyList<AppLiveRateSnapshot> GetCurrentRates(DateTimeOffset nowUtc)
    {
        if (!running) return [];
        return aggregator.GetCurrentRateSnapshot(nowUtc);
    }

    public AppMonitoringStatusSnapshot GetStatusSnapshot(bool enabled, DateTimeOffset? lastFlushUtc)
    {
        if (running)
        {
            PollLostEventCounts(DateTimeOffset.UtcNow);
        }

        var (processed, lost, bufLost, apps, hasVpn, unidBytes) = aggregator.GetTotals();
        var decodeErrors = Interlocked.Read(ref decodeErrorCount);
        var invalidEvents = Interlocked.Read(ref invalidEventCount);
        var unrecognizedEvents = Interlocked.Read(ref unrecognizedEventCount);
        var tsFallbacks = Interlocked.Read(ref timestampFallbackCount);
        var overflowDropped = aggregator.OverflowDroppedEvents;

        AppMonitoringState currentState;
        string? detail;
        int errCode;
        bool privOk;

        lock (sync)
        {
            errCode = nativeErrorCode;
            detail = lastError;
            privOk = hasRequiredPrivileges;
            var hasPartialSignal = lost > 0 || bufLost > 0 || unidBytes > 0 || decodeErrors > 0 || invalidEvents > 0 || overflowDropped > 0;
            currentState = !enabled
                ? AppMonitoringState.Disabled
                : state is AppMonitoringState.InsufficientPrivileges or AppMonitoringState.Error or AppMonitoringState.Unavailable
                    ? state
                    : hasPartialSignal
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
            unidBytes,
            decodeErrors,
            invalidEvents,
            unrecognizedEvents,
            tsFallbacks,
            overflowDropped);
    }

    private void RunProcessTrace(ulong traceHandle, ulong ownedSessionHandle, long generation, EventRecordCallbackDelegate keepAliveCallback)
    {
        uint status = ErrorSuccess;
        Exception? fatal = null;
        try
        {
            var handles = new[] { traceHandle };
            status = NativeProcessTrace(handles, 1, IntPtr.Zero, IntPtr.Zero);
        }
        catch (Exception ex)
        {
            fatal = ex;
        }
        finally
        {
            GC.KeepAlive(keepAliveCallback);

            var unexpectedExit = false;
            lock (sync)
            {
                // Ignore stale threads from an earlier Stop/Start cycle.
                if (lifecycleGeneration == generation && running)
                {
                    unexpectedExit = true;
                    running = false;
                    sessionHandle = 0;
                    consumerHandle = InvalidTraceHandle;
                    traceThread = null;
                    eventCallback = null;
                    state = AppMonitoringState.Error;
                    nativeErrorCode = (int)status;
                    lastError = fatal is not null
                        ? $"ProcessTrace failed: {fatal.Message}"
                        : $"ProcessTrace terminated unexpectedly (code {status}).";
                }
            }

            if (unexpectedExit)
            {
                // Best-effort cleanup of native handles when session was stopped externally or died.
                var stopProps = AllocatePropertiesBuffer(sessionName, out _);
                try
                {
                    _ = NativeControlTraceW(ownedSessionHandle, sessionName, stopProps, EventTraceControlStop);
                    CaptureLostEventCounts(stopProps, DateTimeOffset.UtcNow);
                }
                finally
                {
                    Marshal.FreeHGlobal(stopProps);
                }
                try { _ = NativeCloseTrace(traceHandle); }
                catch { }
            }
        }
    }

    private void OnEventRecord(IntPtr recordPtr, long generation)
    {
        if (recordPtr == IntPtr.Zero)
        {
            Interlocked.Increment(ref invalidEventCount);
            return;
        }
        if (!running || Volatile.Read(ref lifecycleGeneration) != generation)
        {
            return;
        }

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

                // Explicitly known non-data / retransmission control events (NOT lost, NOT errors).
                case EventTcpV4Connect:
                case EventTcpV4Disconnect:
                case EventTcpV4Retransmit:
                case EventTcpV4Accept:
                case EventTcpV4Reconnect:
                case EventTcpV4Fail:
                case EventTcpV4TcpCopy:
                case EventTcpV6Connect:
                case EventTcpV6Disconnect:
                case EventTcpV6Retransmit:
                case EventTcpV6Accept:
                case EventTcpV6Reconnect:
                case EventTcpV6Fail:
                case EventTcpV6TcpCopy:
                case EventUdpV4Fail:
                    Interlocked.Increment(ref ignoredControlEventCount);
                    return;

                default:
                    Interlocked.Increment(ref unrecognizedEventCount);
                    return;
            }

            // Minimum required payload: PID (4 bytes) + size (4 bytes).
            if (record.UserData == IntPtr.Zero || record.UserDataLength < 8)
            {
                Interlocked.Increment(ref invalidEventCount);
                return;
            }

            var pid = (uint)Marshal.ReadInt32(record.UserData, 0);
            var size = (uint)Marshal.ReadInt32(record.UserData, 4);
            if (size == 0) return;

            // Ephemeral in-memory loopback check ONLY (IPv4, IPv6 ::1, IPv4-mapped ::ffff:127.x.x.x).
            // Remote IPs/ports are NEVER copied, logged, formatted, or persisted.
            if (excludeLoopback && IsLoopbackInMemory(record.UserData, record.UserDataLength, isIpv6))
            {
                return;
            }

            var identity = resolver.Resolve(pid);
            // Under PROCESS_TRACE_MODE_EVENT_RECORD (without PROCESS_TRACE_MODE_RAW_TIMESTAMP),
            // ProcessTrace converts QPC timestamps (ClientContext = 1) into UTC FILETIME automatically.
            var rawTs = record.EventHeader.TimeStamp;
            DateTimeOffset timestampUtc;
            if (rawTs > 0 && rawTs <= MaxValidFileTime)
            {
                timestampUtc = DateTimeOffset.FromFileTime(rawTs).ToUniversalTime();
            }
            else
            {
                Interlocked.Increment(ref timestampFallbackCount);
                timestampUtc = DateTimeOffset.UtcNow;
            }

            aggregator.Record(identity, size, isSend, isUdp, timestampUtc);
        }
        catch
        {
            // Never allow a managed exception to escape an unmanaged ETW callback,
            // AND never hide decode failures silently: surface them as partial quality.
            Interlocked.Increment(ref decodeErrorCount);
            aggregator.RecordLossDelta(eventsLostDelta: 0, buffersLostDelta: 0, DateTimeOffset.UtcNow, "etw_decode_error");
        }
    }

    private static bool IsLoopbackInMemory(IntPtr userData, ushort length, bool isIpv6)
    {
        if (!isIpv6)
        {
            if (length < 16) return false;
            var daddr = (uint)Marshal.ReadInt32(userData, 8);
            var saddr = (uint)Marshal.ReadInt32(userData, 12);
            return IsLoopbackIpv4(daddr, saddr);
        }

        if (length < 40) return false;
        Span<byte> daddr6 = stackalloc byte[16];
        Span<byte> saddr6 = stackalloc byte[16];
        for (var i = 0; i < 16; i++)
        {
            daddr6[i] = Marshal.ReadByte(userData, 8 + i);
            saddr6[i] = Marshal.ReadByte(userData, 24 + i);
        }
        return IsLoopbackIpv6Address(daddr6) && IsLoopbackIpv6Address(saddr6);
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

        for (var i = 0; i < totalSize; i++) Marshal.WriteByte(buffer, i, 0);

        var props = new EventTraceProperties
        {
            Wnode = new WnodeHeader
            {
                BufferSize = (uint)totalSize,
                Flags = WnodeFlagTracedGuid,
                ClientContext = 1 // QueryPerformanceCounter (converted to FILETIME by ProcessTrace in EVENT_RECORD mode)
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

    private static EventTraceLogfileW CreateEmptyLogfile(string loggerName, IntPtr eventRecordCallback) => new()
    {
        LoggerName = loggerName,
        ProcessTraceMode = ProcessTraceModeRealTime | ProcessTraceModeEventRecord,
        LogfileHeader = new TraceLogfileHeaderNative
        {
            TimeZone = new TimeZoneInformationNative
            {
                StandardName = new ushort[32],
                DaylightName = new ushort[32]
            }
        },
        EventRecordCallback = eventRecordCallback
    };

    public void Dispose()
    {
        StopCapture();
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate void EventRecordCallbackDelegate(IntPtr eventRecord);

    // WNODE_HEADER (wmistr.h): 48 bytes on x64 and ARM64.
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

    // EVENT_TRACE_PROPERTIES (evntrace.h): 120 bytes on 64-bit x64 and ARM64.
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

    // EVENT_DESCRIPTOR (evntprov.h): 16 bytes.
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

    // EVENT_HEADER (evntcons.h): 80 bytes.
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

    // ETW_BUFFER_CONTEXT (evntrace.h): 4 bytes.
    [StructLayout(LayoutKind.Sequential)]
    private struct EtwBufferContext
    {
        public ushort ProcessorIndex;
        public ushort LoggerId;
    }

    // EVENT_RECORD (evntcons.h): 112 bytes on 64-bit x64 and ARM64.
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

    // EVENT_TRACE_HEADER (evntrace.h): 48 bytes (exact match to SDK; fixes prior +8 byte drift!).
    [StructLayout(LayoutKind.Sequential)]
    private struct EventTraceHeaderNative
    {
        public ushort Size;
        public byte HeaderType;
        public byte MarkerFlags;
        public uint Version;
        public uint ThreadId;
        public uint ProcessId;
        public long TimeStamp;
        public Guid Guid;
        public ulong ProcessorTime;
    }

    // EVENT_TRACE (evntrace.h): 88 bytes on 64-bit x64 and ARM64.
    [StructLayout(LayoutKind.Sequential)]
    private struct EventTraceNative
    {
        public EventTraceHeaderNative Header;
        public uint InstanceId;
        public uint ParentInstanceId;
        public Guid ParentGuid;
        public IntPtr MofData;
        public uint MofLength;
        public uint BufferContext;
    }

    // SYSTEMTIME (minwinbase.h): 16 bytes.
    [StructLayout(LayoutKind.Sequential)]
    private struct SystemTimeNative
    {
        public ushort Year;
        public ushort Month;
        public ushort DayOfWeek;
        public ushort Day;
        public ushort Hour;
        public ushort Minute;
        public ushort Second;
        public ushort Milliseconds;
    }

    // TIME_ZONE_INFORMATION (timezoneapi.h): 172 bytes.
    [StructLayout(LayoutKind.Sequential)]
    private struct TimeZoneInformationNative
    {
        public int Bias;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)]
        public ushort[] StandardName;
        public SystemTimeNative StandardDate;
        public int StandardBias;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)]
        public ushort[] DaylightName;
        public SystemTimeNative DaylightDate;
        public int DaylightBias;
    }

    // TRACE_LOGFILE_HEADER (evntrace.h): 280 bytes on 64-bit x64 and ARM64.
    [StructLayout(LayoutKind.Sequential)]
    private struct TraceLogfileHeaderNative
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
        public TimeZoneInformationNative TimeZone;
        public long BootTime;
        public long PerfFreq;
        public long StartTime;
        public uint ReservedFlags;
        public uint BuffersLost;
    }

    // EVENT_TRACE_LOGFILEW (evntrace.h): 448 bytes on 64-bit x64 and ARM64.
    // Verified: EventRecordCallback offset == 424.
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct EventTraceLogfileW
    {
        public string? LogFileName;
        public string? LoggerName;
        public long CurrentTime;
        public uint BuffersRead;
        public uint ProcessTraceMode;
        public EventTraceNative CurrentEvent;
        public TraceLogfileHeaderNative LogfileHeader;
        public IntPtr BufferCallback;
        public uint BufferSize;
        public uint Filled;
        public uint EventsLost;
        public IntPtr EventRecordCallback;
        public uint IsKernelTrace;
        public IntPtr Context;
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
