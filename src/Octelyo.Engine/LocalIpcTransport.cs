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
        CmdReloadSettings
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
/// timeouts, strict command allowlist, and bounded concurrent connection handling.
/// </summary>
public sealed class LocalIpcServer : IAsyncDisposable
{
    private readonly string endpointName;
    private readonly Func<IpcRequest, CancellationToken, Task<IpcResponse>> handler;
    private readonly int requestTimeoutMs;
    private readonly SemaphoreSlim concurrencyGate;
    private CancellationTokenSource? cts;
    private Task? loopTask;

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

    public void Start()
    {
        if (loopTask is not null) return;
        cts = new CancellationTokenSource();
        loopTask = OperatingSystem.IsWindows()
            ? Task.Run(() => RunWindowsLoopAsync(cts.Token))
            : Task.Run(() => RunUnixLoopAsync(cts.Token));
    }

    private async Task RunWindowsLoopAsync(CancellationToken token)
    {
        if (!OperatingSystem.IsWindows()) return;

        var pipeName = IpcProtocol.NormalizeWindowsPipeName(endpointName);
        while (!token.IsCancellationRequested)
        {
            NamedPipeServerStream? server = null;
            try
            {
                server = CreateSecuredWindowsPipe(pipeName);
                await server.WaitForConnectionAsync(token).ConfigureAwait(false);

                if (!await concurrencyGate.WaitAsync(TimeSpan.FromMilliseconds(250), token).ConfigureAwait(false))
                {
                    // Shed excess abusive connections immediately without blocking.
                    server.Dispose();
                    continue;
                }

                var accepted = server;
                server = null;
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await HandleStreamAsync(accepted, token).ConfigureAwait(false);
                    }
                    finally
                    {
                        accepted.Dispose();
                        concurrencyGate.Release();
                    }
                }, CancellationToken.None);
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

        if (File.Exists(endpointName))
        {
            try { File.Delete(endpointName); }
            catch (IOException) { }
        }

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

                _ = Task.Run(async () =>
                {
                    try
                    {
                        await using var stream = new NetworkStream(client, ownsSocket: true);
                        await HandleStreamAsync(stream, token).ConfigureAwait(false);
                    }
                    finally
                    {
                        concurrencyGate.Release();
                    }
                }, CancellationToken.None);
            }
        }
        finally
        {
            if (File.Exists(endpointName))
            {
                try { File.Delete(endpointName); }
                catch (IOException) { }
            }
        }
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
        catch (Exception ex) when (ex is IOException or SocketException)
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
            // Client already disconnected.
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (cts is not null)
        {
            await cts.CancelAsync().ConfigureAwait(false);
        }
        if (loopTask is not null)
        {
            try { await loopTask.ConfigureAwait(false); }
            catch { }
        }
        cts?.Dispose();
        concurrencyGate.Dispose();
    }
}
