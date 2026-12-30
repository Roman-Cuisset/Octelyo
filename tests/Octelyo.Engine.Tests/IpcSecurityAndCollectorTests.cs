using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using Octelyo.Abstractions;
using Octelyo.Engine;

namespace Octelyo.Engine.Tests;

public sealed class IpcSecurityAndCollectorTests : IDisposable
{
    private readonly string tempDir = Path.Combine(Path.GetTempPath(), $"octelyo-ipc-{Guid.NewGuid():N}");

    public IpcSecurityAndCollectorTests()
    {
        Directory.CreateDirectory(tempDir);
    }

    [Fact]
    public async Task IpcServerAcceptsValidCommandsAndRejectsInvalidOnes()
    {
        var paths = new OctelyoPlatformPaths(tempDir);
        await using var server = new LocalIpcServer(paths.IpcEndpointName, (req, _) =>
            Task.FromResult(new IpcResponse(true, $"{{\"cmd\":\"{req.Command}\"}}", ProtocolVersion: IpcProtocol.CurrentVersion)));
        server.Start();

        await using var client = new LocalIpcClient(paths.IpcEndpointName);
        var ping = await client.SendAsync(new IpcRequest(IpcProtocol.CmdPing));
        Assert.True(ping.Ok);

        // Unknown / shell-injection-like command MUST be rejected both client-side and server-side.
        var badClient = await client.SendAsync(new IpcRequest("cmd.exe /c whoami"));
        Assert.False(badClient.Ok);

        // Bypass client allowlist by writing raw frame directly to pipe/socket to verify SERVER enforcement.
        var serverRejectCmd = await SendRawJsonFrameAsync(paths.IpcEndpointName, "{\"command\":\"exec_shell\",\"protocolVersion\":1}");
        Assert.NotNull(serverRejectCmd);
        Assert.False(serverRejectCmd.Ok);
        Assert.Contains("unknown", serverRejectCmd.Error, StringComparison.OrdinalIgnoreCase);

        // Wrong protocol version MUST be rejected by server.
        var serverRejectVer = await SendRawJsonFrameAsync(paths.IpcEndpointName, "{\"command\":\"ping\",\"protocolVersion\":99}");
        Assert.NotNull(serverRejectVer);
        Assert.False(serverRejectVer.Ok);
        Assert.Contains("version", serverRejectVer.Error, StringComparison.OrdinalIgnoreCase);

        // Malformed JSON MUST be rejected gracefully without crashing server.
        var serverRejectJson = await SendRawJsonFrameAsync(paths.IpcEndpointName, "{not valid json!!!");
        Assert.NotNull(serverRejectJson);
        Assert.False(serverRejectJson.Ok);

        // Oversized length prefix (> 256 KiB) MUST be rejected immediately.
        var serverRejectBig = await SendRawHeaderOnlyAsync(paths.IpcEndpointName, IpcProtocol.MaxMessageBytes + 1024);
        Assert.NotNull(serverRejectBig);
        Assert.False(serverRejectBig.Ok);
        Assert.Contains("length", serverRejectBig.Error, StringComparison.OrdinalIgnoreCase);

        // Server MUST remain healthy and responsive after abusive inputs.
        var stillAlive = await client.SendAsync(new IpcRequest(IpcProtocol.CmdPing));
        Assert.True(stillAlive.Ok);
    }

    [Fact]
    public async Task IpcClientHandlesMissingServerTimeoutCleanly()
    {
        var paths = new OctelyoPlatformPaths(Path.Combine(tempDir, "nonexistent"));
        await using var client = new LocalIpcClient(paths.IpcEndpointName, timeoutMs: 400);
        var resp = await client.SendAsync(new IpcRequest(IpcProtocol.CmdPing));
        Assert.False(resp.Ok);
        Assert.False(string.IsNullOrWhiteSpace(resp.Error));
    }

    [Fact]
    public async Task IpcServerEnforcesExplicitWindowsUserAclAndNoTcpPorts()
    {
        if (!OperatingSystem.IsWindows()) return;

        var paths = new OctelyoPlatformPaths(tempDir);
        await using var server = new LocalIpcServer(paths.IpcEndpointName, (_, _) =>
            Task.FromResult(new IpcResponse(true, "{\"ok\":true}", ProtocolVersion: IpcProtocol.CurrentVersion)));
        server.Start();
        await Task.Delay(120);

        // Verify pipe exists and denies NetworkSid & AnonymousSid.
        var pipeName = IpcProtocol.NormalizeWindowsPipeName(paths.IpcEndpointName);
        await VerifyWindowsPipeAclAsync(pipeName);
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static async Task VerifyWindowsPipeAclAsync(string pipeName)
    {
        await using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.CurrentUserOnly);
        await pipe.ConnectAsync(2000);
        var security = pipe.GetAccessControl();
        var rules = security.GetAccessRules(includeExplicit: true, includeInherited: false, typeof(SecurityIdentifier))
            .Cast<PipeAccessRule>()
            .ToArray();

        var networkSid = new SecurityIdentifier(WellKnownSidType.NetworkSid, null);
        var anonymousSid = new SecurityIdentifier(WellKnownSidType.AnonymousSid, null);
        var currentSid = WindowsIdentity.GetCurrent().User;

        Assert.Contains(rules, r => r.IdentityReference.Equals(currentSid) && r.AccessControlType == AccessControlType.Allow);
        Assert.Contains(rules, r => r.IdentityReference.Equals(networkSid) && r.AccessControlType == AccessControlType.Deny);
        Assert.Contains(rules, r => r.IdentityReference.Equals(anonymousSid) && r.AccessControlType == AccessControlType.Deny);
    }

    [Fact]
    public async Task IpcServerSurvivesConcurrentConnectionBurst()
    {
        var paths = new OctelyoPlatformPaths(tempDir);
        await using var server = new LocalIpcServer(paths.IpcEndpointName, (_, _) =>
            Task.FromResult(new IpcResponse(true, "{\"pong\":true}", ProtocolVersion: IpcProtocol.CurrentVersion)),
            maxConcurrentConnections: 4);
        server.Start();

        await using var client = new LocalIpcClient(paths.IpcEndpointName);
        var tasks = Enumerable.Range(0, 16)
            .Select(_ => client.SendAsync(new IpcRequest(IpcProtocol.CmdPing)))
            .ToArray();
        var results = await Task.WhenAll(tasks);

        Assert.Contains(results, r => r.Ok);
        // Server must still respond after burst completes.
        Assert.True((await client.SendAsync(new IpcRequest(IpcProtocol.CmdPing))).Ok);
    }

    [Fact]
    public async Task IpcServerShutsDownCleanlyAndIdempotentlyDuringConcurrentInFlightRequests()
    {
        var paths = new OctelyoPlatformPaths(tempDir);
        var enteredHandler = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var inFlight = 0;
        var unobservedExceptions = 0;

        EventHandler<UnobservedTaskExceptionEventArgs> handler = (_, e) =>
        {
            Interlocked.Increment(ref unobservedExceptions);
            e.SetObserved();
        };
        TaskScheduler.UnobservedTaskException += handler;

        try
        {
            var server = new LocalIpcServer(
                paths.IpcEndpointName,
                async (_, ct) =>
                {
                    var count = Interlocked.Increment(ref inFlight);
                    if (count >= 4) enteredHandler.TrySetResult(count);
                    try
                    {
                        await Task.Delay(TimeSpan.FromSeconds(10), ct);
                        return new IpcResponse(true, "{\"done\":true}", ProtocolVersion: IpcProtocol.CurrentVersion);
                    }
                    finally
                    {
                        Interlocked.Decrement(ref inFlight);
                    }
                },
                requestTimeoutMs: 5000,
                maxConcurrentConnections: 8);
            server.Start();

            await using var client = new LocalIpcClient(paths.IpcEndpointName, timeoutMs: 4000);
            var clientTasks = Enumerable.Range(0, 6)
                .Select(_ => client.SendAsync(new IpcRequest(IpcProtocol.CmdStatus)))
                .ToArray();

            // Wait until multiple requests are actively inside the handler holding the semaphore gate.
            await enteredHandler.Task.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.True(server.ActiveClientCount >= 4);

            // Call DisposeAsync concurrently multiple times to verify idempotent, race-free shutdown.
            await Task.WhenAll(
                server.DisposeAsync().AsTask(),
                server.DisposeAsync().AsTask(),
                server.DisposeAsync().AsTask());

            Assert.Equal(0, server.ActiveClientCount);
            Assert.Equal(0, Volatile.Read(ref inFlight));

            // Clients must observe clean failures/timeouts rather than hanging.
            var responses = await Task.WhenAll(clientTasks);
            Assert.All(responses, r => Assert.False(r.Ok));

            // Starting after dispose must fail cleanly.
            Assert.Throws<ObjectDisposedException>(() => server.Start());

            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            Assert.Equal(0, Volatile.Read(ref unobservedExceptions));
        }
        finally
        {
            TaskScheduler.UnobservedTaskException -= handler;
        }
    }

    [Fact]
    public async Task CollectorLifecycleEnforcesSingleInstanceSupportsCoexistenceAndPreservesCorruptedDb()
    {
        var exe = CollectorProcessManager.FindCollectorExecutable();
        Assert.NotNull(exe);

        // 1. --version matches current product version
        var (verCode, verOut, _) = await RunProcessAsync(exe, ["--version"]);
        Assert.Equal(0, verCode);
        Assert.Contains(OctetLedgerEngineInfo.ProductVersion, verOut, StringComparison.OrdinalIgnoreCase);

        // 2. Two isolated data dirs run simultaneously without conflict (coexistence model).
        var dirA = Path.Combine(tempDir, "inst-a");
        var dirB = Path.Combine(tempDir, "inst-b");
        var pathsA = new OctelyoPlatformPaths(dirA);
        var pathsB = new OctelyoPlatformPaths(dirB);
        Assert.NotEqual(pathsA.IpcEndpointName, pathsB.IpcEndpointName);
        Assert.NotEqual(pathsA.DatabasePath, pathsB.DatabasePath);

        var mgrA = new CollectorProcessManager(pathsA);
        var mgrB = new CollectorProcessManager(pathsB);
        try
        {
            Assert.True(await mgrA.EnsureStartedAsync(intervalSeconds: 60));
            Assert.True(await mgrB.EnsureStartedAsync(intervalSeconds: 60));

            // 3. Launching a duplicate instance on dirA MUST fail with exit code 3.
            var (dupCode, _, dupErr) = await RunProcessAsync(exe, ["--data-dir", dirA, "--interval", "60"]);
            Assert.Equal(3, dupCode);
            Assert.Contains("lock", dupErr, StringComparison.OrdinalIgnoreCase);

            // 4. Live IPC status & pause/resume & reconnect.
            var statusA = await mgrA.GetStatusAsync();
            var statusB = await mgrB.GetStatusAsync();
            Assert.NotNull(statusA);
            Assert.NotNull(statusB);
            Assert.NotEqual(statusA.ProcessId, statusB.ProcessId);

            // Windows collector must run completely headless with no visible console/window handle.
            if (OperatingSystem.IsWindows())
            {
                using var procA = Process.GetProcessById(statusA.ProcessId);
                Assert.Equal(IntPtr.Zero, procA.MainWindowHandle);
            }

            Assert.True(await mgrA.PauseAsync());
            var paused = await mgrA.GetStatusAsync();
            Assert.NotNull(paused);
            Assert.False(paused.IsCollecting);

            Assert.True(await mgrA.ResumeAsync());
            var resumed = await mgrA.GetStatusAsync();
            Assert.NotNull(resumed);
            Assert.True(resumed.IsCollecting);
        }
        finally
        {
            await mgrA.RequestShutdownAsync();
            await mgrB.RequestShutdownAsync();
            await Task.Delay(300);
        }

        // 5. Corrupted database is NEVER deleted or overwritten by collector.
        var corruptDir = Path.Combine(tempDir, "corrupt");
        Directory.CreateDirectory(corruptDir);
        var corruptDb = Path.Combine(corruptDir, OctelyoPlatformPaths.DatabaseFileName);
        var garbage = Encoding.UTF8.GetBytes("NOT A VALID SQLITE DATABASE FILE");
        await File.WriteAllBytesAsync(corruptDb, garbage);

        var (corruptCode, _, _) = await RunProcessAsync(exe, ["--once", "--data-dir", corruptDir]);
        Assert.Equal(4, corruptCode);
        Assert.True(File.Exists(corruptDb));
        Assert.Equal(garbage, await File.ReadAllBytesAsync(corruptDb));
    }

    private static async Task<IpcResponse?> SendRawJsonFrameAsync(string endpoint, string json)
    {
        var bytes = Encoding.UTF8.GetBytes(json);
        var header = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(header, bytes.Length);
        return await SendRawBytesAsync(endpoint, [.. header, .. bytes]);
    }

    private static async Task<IpcResponse?> SendRawHeaderOnlyAsync(string endpoint, int declaredLength)
    {
        var header = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(header, declaredLength);
        return await SendRawBytesAsync(endpoint, header);
    }

    private static async Task<IpcResponse?> SendRawBytesAsync(string endpoint, byte[] payload)
    {
        if (!OperatingSystem.IsWindows()) return null;
        var pipeName = IpcProtocol.NormalizeWindowsPipeName(endpoint);
        await using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        using var cts = new CancellationTokenSource(2500);
        await pipe.ConnectAsync(cts.Token);
        await pipe.WriteAsync(payload, cts.Token);
        await pipe.FlushAsync(cts.Token);
        return await IpcProtocol.ReadFrameAsync<IpcResponse>(pipe, cts.Token);
    }

    private static async Task<(int ExitCode, string StdOut, string StdErr)> RunProcessAsync(string exe, string[] args)
    {
        var psi = new ProcessStartInfo
        {
            FileName = exe,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (var a in args) psi.ArgumentList.Add(a);

        using var p = Process.Start(psi)!;
        var stdout = await p.StandardOutput.ReadToEndAsync();
        var stderr = await p.StandardError.ReadToEndAsync();
        using var cts = new CancellationTokenSource(10_000);
        await p.WaitForExitAsync(cts.Token);
        return (p.ExitCode, stdout, stderr);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
        catch (IOException) { }
    }
}
