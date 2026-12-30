using System.Buffers.Binary;
using System.IO.Pipes;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using Octelyo.Abstractions;

namespace Octelyo.Engine;

public static class IpcProtocol
{
    public const int CurrentVersion = 1;
    public const int MaxMessageBytes = 256 * 1024; // 256 KiB hard cap against memory abuse
    public const int DefaultTimeoutMs = 3000;
    public const int MaxConcurrentConnections = 8;

    public const string CmdPing = "ping";
    public const string CmdStatus = "status";
    public const string CmdSampleNow = "sample_now";
    public const string CmdPause = "pause";
    public const string CmdResume = "resume";
    public const string CmdShutdown = "shutdown";
    public const string CmdGetInterfaces = "get_interfaces";
    public const string CmdGetRates = "get_rates";
    public const string CmdReloadSettings = "reload_settings";
    public const string CmdGetAppStatus = "get_app_status";
    public const string CmdGetAppRates = "get_app_rates";
    public const string CmdReloadBudgets = "reload_budgets";
    public const string CmdGetWidgetState = "get_widget_state";

    public static readonly IReadOnlySet<string> AllowedCommands = new HashSet<string>(StringComparer.Ordinal)
    {
        CmdPing,
        CmdStatus,
        CmdSampleNow,
        CmdPause,
        CmdResume,
        CmdShutdown,
        CmdGetInterfaces,
        CmdGetRates,
        CmdReloadSettings,
        CmdGetAppStatus,
        CmdGetAppRates,
        CmdReloadBudgets,
        CmdGetWidgetState
    };

    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    public static async Task WriteFrameAsync<T>(Stream stream, T message, CancellationToken ct)
    {
        var payload = JsonSerializer.SerializeToUtf8Bytes(message, JsonOptions);
        if (payload.Length > MaxMessageBytes)
        {
            throw new InvalidDataException($"IPC payload ({payload.Length} bytes) exceeds limit ({MaxMessageBytes} bytes).");
        }

        var header = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(header, payload.Length);
        await stream.WriteAsync(header, ct).ConfigureAwait(false);
        await stream.WriteAsync(payload, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    public static async Task<T?> ReadFrameAsync<T>(Stream stream, CancellationToken ct)
    {
        var header = new byte[4];
        var read = await ReadExactAsync(stream, header, ct).ConfigureAwait(false);
        if (read == 0)
        {
            return default; // Clean EOF
        }
        if (read != 4)
        {
            throw new InvalidDataException("Truncated IPC frame header.");
        }

        var length = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (length <= 0 || length > MaxMessageBytes)
        {
            throw new InvalidDataException($"Invalid IPC frame length: {length} (max {MaxMessageBytes}).");
        }

        var payload = new byte[length];
        var payloadRead = await ReadExactAsync(stream, payload, ct).ConfigureAwait(false);
        if (payloadRead != length)
        {
            throw new InvalidDataException("Truncated IPC frame payload.");
        }

        try
        {
            return JsonSerializer.Deserialize<T>(payload, JsonOptions);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("IPC payload is not valid JSON.", ex);
        }
    }

    private static async Task<int> ReadExactAsync(Stream stream, byte[] buffer, CancellationToken ct)
    {
        var total = 0;
        while (total < buffer.Length)
        {
            var n = await stream.ReadAsync(buffer.AsMemory(total, buffer.Length - total), ct).ConfigureAwait(false);
            if (n == 0) return total;
            total += n;
        }
        return total;
    }

    public static string NormalizeWindowsPipeName(string endpoint)
    {
        const string prefix = @"\\.\pipe\";
        return endpoint.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            ? endpoint[prefix.Length..]
            : endpoint;
    }
}

/// <summary>
/// Local-only IPC client implementing <see cref="IIpcTransport"/>.
/// Windows: Named Pipe scoped to current OS user (<see cref="PipeOptions.CurrentUserOnly"/>).
/// Linux/macOS: Unix Domain Socket in per-user runtime directory.
/// Never opens any TCP/UDP listening port or remote connection.
/// </summary>
public sealed class LocalIpcClient : IIpcTransport
{
    private readonly int timeoutMs;

    public LocalIpcClient(string endpointName, int timeoutMs = IpcProtocol.DefaultTimeoutMs)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(endpointName);
        EndpointName = endpointName;
        this.timeoutMs = Math.Clamp(timeoutMs, 250, 30_000);
    }

    public string EndpointName { get; }

    private const int ErrorFileNotFound = 2;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WaitNamedPipeW(string lpNamedPipeName, uint nTimeOut);

    private static bool WindowsPipeExists(string pipeName)
    {
        var fullName = @"\\.\pipe\" + pipeName;
        if (WaitNamedPipeW(fullName, 0))
            return true;
        // ERROR_FILE_NOT_FOUND (2) means no server pipe exists; other errors (e.g. ERROR_SEM_TIMEOUT = 121
        // when the pipe is busy or ERROR_ACCESS_DENIED = 5) mean the pipe does exist.
        return Marshal.GetLastWin32Error() != ErrorFileNotFound;
    }

    public async Task<IpcResponse> SendAsync(IpcRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.Command) || !IpcProtocol.AllowedCommands.Contains(request.Command))
        {
            return new IpcResponse(false, Error: $"Rejected unknown IPC command '{request.Command}'.", ProtocolVersion: IpcProtocol.CurrentVersion);
        }

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(timeoutMs);

        try
        {
            if (OperatingSystem.IsWindows())
            {
                var pipeName = IpcProtocol.NormalizeWindowsPipeName(EndpointName);
                // Fail fast (~120 ms max) when no collector pipe exists instead of letting
                // NamedPipeClientStream.ConnectAsync spin for the full 3,000 ms timeout,
                // while still tolerating a just-started server pipe finishing creation.
                if (!WindowsPipeExists(pipeName))
                {
                    var probeDeadline = Environment.TickCount64 + Math.Min(timeoutMs, 120);
                    var found = false;
                    while (Environment.TickCount64 < probeDeadline && !cts.Token.IsCancellationRequested)
                    {
                        await Task.Delay(20, cts.Token).ConfigureAwait(false);
                        if (WindowsPipeExists(pipeName))
                        {
                            found = true;
                            break;
                        }
                    }
                    if (!found)
                    {
                        return new IpcResponse(false, Error: "Collector IPC pipe is not available.", ProtocolVersion: IpcProtocol.CurrentVersion);
                    }
                }
                await using var pipe = new NamedPipeClientStream(
                    serverName: ".",
                    pipeName: pipeName,
                    direction: PipeDirection.InOut,
                    options: PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.ConnectAsync(cts.Token).ConfigureAwait(false);
                await IpcProtocol.WriteFrameAsync(pipe, request, cts.Token).ConfigureAwait(false);
                var response = await IpcProtocol.ReadFrameAsync<IpcResponse>(pipe, cts.Token).ConfigureAwait(false);
                return response ?? new IpcResponse(false, Error: "Empty IPC response.", ProtocolVersion: IpcProtocol.CurrentVersion);
            }

            using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            await socket.ConnectAsync(new UnixDomainSocketEndPoint(EndpointName), cts.Token).ConfigureAwait(false);
            await using var stream = new NetworkStream(socket, ownsSocket: false);
            await IpcProtocol.WriteFrameAsync(stream, request, cts.Token).ConfigureAwait(false);
            var unixResponse = await IpcProtocol.ReadFrameAsync<IpcResponse>(stream, cts.Token).ConfigureAwait(false);
            return unixResponse ?? new IpcResponse(false, Error: "Empty IPC response.", ProtocolVersion: IpcProtocol.CurrentVersion);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new IpcResponse(false, Error: "IPC request timed out.", ProtocolVersion: IpcProtocol.CurrentVersion);
        }
        catch (Exception ex) when (ex is IOException or SocketException or UnauthorizedAccessException or InvalidDataException)
        {
            return new IpcResponse(false, Error: ex.Message, ProtocolVersion: IpcProtocol.CurrentVersion);
        }
    }

    public async Task<bool> PingAsync(CancellationToken cancellationToken = default)
    {
        var resp = await SendAsync(new IpcRequest(IpcProtocol.CmdPing), cancellationToken).ConfigureAwait(false);
        return resp.Ok;
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

/// <summary>
/// Local-only, hardened IPC server hosted by <c>Octelyo.Collector</c>.
/// Enforces explicit current-user ACLs on Windows Named Pipes (denies Network and Anonymous SIDs),
/// 0700/0600 permissions on Unix Domain Sockets, strict length-prefixed framing, 256 KiB cap,
/// timeouts, strict command allowlist, bounded concurrent connection handling, and tracked
/// idempotent shutdown that waits for active client tasks before releasing resources.
/// <para>
/// Unix security notes (Linux/macOS native qualification deferred to M9/M11):
/// parent runtime directories must be owned by the current user with mode 0700 (never world-writable
/// without sticky bit), stale socket cleanup must reject symlinks before unlinking, and the socket
/// file itself is restricted to mode 0600 for per-user isolation (consider SO_PEERCRED / LOCAL_PEERCRED
/// UID verification on native Linux/macOS builds).
/// </para>
/// </summary>
public sealed class LocalIpcServer : IAsyncDisposable
{
    private readonly string endpointName;
    private readonly Func<IpcRequest, CancellationToken, Task<IpcResponse>> handler;
    private readonly int requestTimeoutMs;
    private readonly SemaphoreSlim concurrencyGate;
    private readonly Lock lifecycleLock = new();
    private readonly HashSet<Task> activeClientTasks = new();
    private readonly HashSet<IDisposable> activeStreams = new();

    private CancellationTokenSource? cts;
    private Task? loopTask;
    private Task? disposeTask;
    private bool isDisposed;

    public LocalIpcServer(
        string endpointName,
        Func<IpcRequest, CancellationToken, Task<IpcResponse>> handler,
        int requestTimeoutMs = IpcProtocol.DefaultTimeoutMs,
        int maxConcurrentConnections = IpcProtocol.MaxConcurrentConnections)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(endpointName);
        ArgumentNullException.ThrowIfNull(handler);
        this.endpointName = endpointName;
        this.handler = handler;
        this.requestTimeoutMs = Math.Clamp(requestTimeoutMs, 250, 30_000);
        concurrencyGate = new SemaphoreSlim(Math.Clamp(maxConcurrentConnections, 1, 32));
    }

    public string EndpointName => endpointName;

    public int ActiveClientCount
    {
        get
        {
            lock (lifecycleLock) return activeClientTasks.Count;
        }
    }

    public void Start()
    {
        ManualResetEventSlim? ready = null;
        lock (lifecycleLock)
        {
            ObjectDisposedException.ThrowIf(isDisposed, this);
            if (loopTask is not null) return;
            cts = new CancellationTokenSource();
            var token = cts.Token;
            if (OperatingSystem.IsWindows())
            {
                ready = new ManualResetEventSlim(false);
                var signal = ready;
                loopTask = Task.Run(() => OperatingSystem.IsWindows()
                    ? RunWindowsLoopAsync(signal, token)
                    : Task.CompletedTask);
            }
            else
            {
                loopTask = Task.Run(() => RunUnixLoopAsync(token));
            }
        }
        // Ensure the first Windows named pipe instance exists before Start() returns
        // so immediate client connections (including fast-fail WaitNamedPipeW probes) never race.
        if (ready is not null)
        {
            try { ready.Wait(TimeSpan.FromSeconds(2)); }
            finally { ready.Dispose(); }
        }
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private async Task RunWindowsLoopAsync(ManualResetEventSlim firstPipeReady, CancellationToken token)
    {
        var pipeName = IpcProtocol.NormalizeWindowsPipeName(endpointName);
        var signaled = false;
        try
        {
            while (!token.IsCancellationRequested)
            {
                NamedPipeServerStream? server = null;
                try
                {
                    server = CreateSecuredWindowsPipe(pipeName);
                    if (!signaled)
                    {
                        signaled = true;
                        firstPipeReady.Set();
                    }
                    await server.WaitForConnectionAsync(token).ConfigureAwait(false);

                    if (!await concurrencyGate.WaitAsync(TimeSpan.FromMilliseconds(250), token).ConfigureAwait(false))
                    {
                        // Shed excess abusive connections immediately without blocking.
                        server.Dispose();
                        continue;
                    }

                    var accepted = server;
                    server = null;
                    TrackClientConnection(accepted, () => HandleStreamAsync(accepted, token), token);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    server?.Dispose();
                    break;
                }
                catch (IOException)
                {
                    server?.Dispose();
                    if (!token.IsCancellationRequested)
                    {
                        try { await Task.Delay(100, token).ConfigureAwait(false); }
                        catch (OperationCanceledException) { break; }
                    }
                }
                catch
                {
                    server?.Dispose();
                    if (!token.IsCancellationRequested)
                    {
                        try { await Task.Delay(250, token).ConfigureAwait(false); }
                        catch (OperationCanceledException) { break; }
                    }
                }
            }
        }
        finally
        {
            if (!signaled) firstPipeReady.Set();
        }
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static NamedPipeServerStream CreateSecuredWindowsPipe(string pipeName)
    {
        var pipeSecurity = new PipeSecurity();
        var currentUser = WindowsIdentity.GetCurrent().User;
        if (currentUser is not null)
        {
            pipeSecurity.AddAccessRule(new PipeAccessRule(
                currentUser,
                PipeAccessRights.FullControl,
                AccessControlType.Allow));
        }

        // Explicitly deny network and anonymous logon access.
        pipeSecurity.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.NetworkSid, null),
            PipeAccessRights.FullControl,
            AccessControlType.Deny));
        pipeSecurity.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.AnonymousSid, null),
            PipeAccessRights.FullControl,
            AccessControlType.Deny));

        return NamedPipeServerStreamAcl.Create(
            pipeName,
            PipeDirection.InOut,
            NamedPipeServerStream.MaxAllowedServerInstances,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous,
            inBufferSize: 16 * 1024,
            outBufferSize: 16 * 1024,
            pipeSecurity);
    }

    private async Task RunUnixLoopAsync(CancellationToken token)
    {
        var directory = Path.GetDirectoryName(endpointName);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
            if (!OperatingSystem.IsWindows())
            {
                try
                {
                    File.SetUnixFileMode(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                }
                catch (IOException) { }
            }
        }

        TryDeleteUnixSocketSafely(endpointName);

        using var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        listener.Bind(new UnixDomainSocketEndPoint(endpointName));
        if (!OperatingSystem.IsWindows())
        {
            try
            {
                File.SetUnixFileMode(endpointName, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }
            catch (IOException) { }
        }
        listener.Listen(backlog: 8);

        try
        {
            while (!token.IsCancellationRequested)
            {
                Socket client;
                try
                {
                    client = await listener.AcceptAsync(token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    break;
                }

                if (!await concurrencyGate.WaitAsync(TimeSpan.FromMilliseconds(250), token).ConfigureAwait(false))
                {
                    client.Dispose();
                    continue;
                }

                TrackClientConnection(client, async () =>
                {
                    await using var stream = new NetworkStream(client, ownsSocket: false);
                    await HandleStreamAsync(stream, token).ConfigureAwait(false);
                }, token);
            }
        }
        finally
        {
            TryDeleteUnixSocketSafely(endpointName);
        }
    }

    private static void TryDeleteUnixSocketSafely(string socketPath)
    {
        if (!File.Exists(socketPath)) return;
        try
        {
            var attrs = File.GetAttributes(socketPath);
            if ((attrs & FileAttributes.ReparsePoint) != 0)
            {
                // Never unlink a symlink when cleaning up a stale socket path.
                return;
            }
            File.Delete(socketPath);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private void TrackClientConnection(IDisposable connection, Func<Task> work, CancellationToken serverToken)
    {
        Task? clientTask = null;
        bool rejectedForShutdown = false;

        lock (lifecycleLock)
        {
            if (isDisposed || serverToken.IsCancellationRequested)
            {
                rejectedForShutdown = true;
            }
            else
            {
                activeStreams.Add(connection);
                clientTask = Task.Run(async () =>
                {
                    try
                    {
                        await work().ConfigureAwait(false);
                    }
                    catch
                    {
                        // Observe all task exceptions cleanly so no TaskScheduler.UnobservedTaskException occurs.
                    }
                    finally
                    {
                        try { connection.Dispose(); } catch { }
                        lock (lifecycleLock)
                        {
                            activeStreams.Remove(connection);
                        }
                        concurrencyGate.Release();
                    }
                }, CancellationToken.None);

                activeClientTasks.Add(clientTask);
            }
        }

        if (rejectedForShutdown)
        {
            try { connection.Dispose(); } catch { }
            concurrencyGate.Release();
            return;
        }

        var tracked = clientTask!;
        _ = tracked.ContinueWith(t =>
        {
            lock (lifecycleLock)
            {
                activeClientTasks.Remove(t);
            }
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    private async Task HandleStreamAsync(Stream stream, CancellationToken serverToken)
    {
        using var reqCts = CancellationTokenSource.CreateLinkedTokenSource(serverToken);
        reqCts.CancelAfter(requestTimeoutMs);

        IpcResponse response;
        try
        {
            var request = await IpcProtocol.ReadFrameAsync<IpcRequest>(stream, reqCts.Token).ConfigureAwait(false);
            if (request is null)
            {
                return;
            }
            if (request.ProtocolVersion != IpcProtocol.CurrentVersion)
            {
                response = new IpcResponse(
                    false,
                    Error: $"Unsupported IPC protocol version {request.ProtocolVersion} (expected {IpcProtocol.CurrentVersion}).",
                    ProtocolVersion: IpcProtocol.CurrentVersion);
            }
            else if (string.IsNullOrWhiteSpace(request.Command) || !IpcProtocol.AllowedCommands.Contains(request.Command))
            {
                response = new IpcResponse(
                    false,
                    Error: "Rejected unknown or unauthorized IPC command.",
                    ProtocolVersion: IpcProtocol.CurrentVersion);
            }
            else
            {
                response = await handler(request, reqCts.Token).ConfigureAwait(false);
            }
        }
        catch (InvalidDataException ex)
        {
            response = new IpcResponse(false, Error: ex.Message, ProtocolVersion: IpcProtocol.CurrentVersion);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException)
        {
            return;
        }
        catch (Exception ex)
        {
            response = new IpcResponse(false, Error: $"Internal collector error: {ex.Message}", ProtocolVersion: IpcProtocol.CurrentVersion);
        }

        try
        {
            await IpcProtocol.WriteFrameAsync(stream, response, reqCts.Token).ConfigureAwait(false);
        }
        catch
        {
            // Client already disconnected or server is shutting down.
        }
    }

    public ValueTask DisposeAsync()
    {
        Task pending;
        lock (lifecycleLock)
        {
            if (disposeTask is not null)
            {
                return new ValueTask(disposeTask);
            }
            isDisposed = true;
            disposeTask = ShutdownCoreAsync();
            pending = disposeTask;
        }
        return new ValueTask(pending);
    }

    private async Task ShutdownCoreAsync()
    {
        CancellationTokenSource? localCts;
        Task? localLoop;
        lock (lifecycleLock)
        {
            localCts = cts;
            localLoop = loopTask;
        }

        if (localCts is not null)
        {
            try { await localCts.CancelAsync().ConfigureAwait(false); }
            catch (ObjectDisposedException) { }
        }

        // Wait for the accept loop to stop accepting new connections first.
        if (localLoop is not null)
        {
            try { await localLoop.ConfigureAwait(false); }
            catch { }
        }

        // Promptly close any still-open client streams to unblock pending I/O reads/writes.
        IDisposable[] streamsToClose;
        Task[] tasksToWait;
        lock (lifecycleLock)
        {
            streamsToClose = activeStreams.ToArray();
            tasksToWait = activeClientTasks.ToArray();
        }
        foreach (var stream in streamsToClose)
        {
            try { stream.Dispose(); } catch { }
        }

        // Wait for all active client tasks to finish before releasing SemaphoreSlim/CTS.
        var allDrained = true;
        if (tasksToWait.Length > 0)
        {
            var waitAll = Task.WhenAll(tasksToWait);
            var finished = await Task.WhenAny(waitAll, Task.Delay(TimeSpan.FromSeconds(5))).ConfigureAwait(false);
            allDrained = ReferenceEquals(finished, waitAll);
            if (allDrained)
            {
                try { await waitAll.ConfigureAwait(false); } catch { }
            }
        }

        // Only dispose synchronization primitives when all client tasks have terminated.
        // If a rogue handler ignored cancellation beyond the grace period, intentionally leave
        // SemaphoreSlim/CTS undisposed (neither allocates OS handles here) to avoid ObjectDisposedException.
        if (allDrained)
        {
            localCts?.Dispose();
            concurrencyGate.Dispose();
        }
    }
}
