using System.Diagnostics;
using System.Net.Sockets;
using System.Text;
using AICore.Diagnostics;

namespace AICore;

// Launches one AIServer python process, wires its JSON-RPC transport into the job client, and takes
// the process down again: politely over RPC, then SIGINT, then the whole process tree. The endpoint (a fresh pipe), the
// provider and the server version the hello carries are asked for at each launch (funcs over the settings).
public sealed class ServerProcess(RuntimeLayout layout, JobClient client, Func<ServerEndpoint> chooseEndpoint, Func<string> serverVersion, Func<ProviderChoice>? chooseProvider = null) : IServerProcess
{
    private static readonly TimeSpan ShutdownGrace = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan OrphanTimeout = TimeSpan.FromSeconds(5);
    private static int launches;

    // The running server's transport, for the settings UI's account requests; null between runs.
    public JsonRpcTransport? Transport { get; private set; }

    // Called on the thread pool with each provider status the server reports (hello and every heartbeat).
    public Action<ProviderStatusWire>? ProviderChanged { get; set; }

    // Called on the thread pool with the hosted providers' records on disk, which every hello reports whatever
    // provider the server runs.
    public Action<IReadOnlyDictionary<string, ProviderAccountWire>>? AccountsReported { get; set; }

    public async Task<ServerExit> RunAsync(ModelSize size, Action<bool> onReady, CancellationToken stopToken)
    {
        ArgumentNullException.ThrowIfNull(onReady);
        var endpoint = chooseEndpoint();
        var provider = chooseProvider?.Invoke() ?? ProviderChoice.LocalModel;
        var (shellBin, shellArgs) = BuildLaunchCommand(size, endpoint.Listen, provider);
        LogTool.Debug($"Server launch: {shellBin} {shellArgs}");

        // Cancelled by the stop request and by a lost connection: a server nobody can talk to is taken down too.
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(stopToken);
        var failed = false;
        void Fail(string reason)
        {
            if (stopToken.IsCancellationRequested) return;
            LogTool.Warning(reason);
            failed = true;
            try
            {
                lifetime.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // the run already ended
            }
        }

        JsonRpcTransport? transport = null;
        var launch = DevLog.Process.Operation($"{size} {endpoint.Listen}");
        try
        {
            using var process = new Process { StartInfo = BuildStartInfo(shellBin, shellArgs, layout.Root) };
            process.ErrorDataReceived += (_, args) =>
            {
                // the python logger writes to stderr
                if (!string.IsNullOrEmpty(args.Data)) LogTool.Message(args.Data);
            };
#if DEBUG
            process.OutputDataReceived += (_, args) =>
            {
                if (!string.IsNullOrEmpty(args.Data)) LogTool.Debug(args.Data);
            };
#endif

            _ = process.Start();
#if DEBUG
            process.BeginOutputReadLine();
#endif
            process.BeginErrorReadLine();
            LogTool.Message("AI Server started.");
            _ = launch.Return(process.Id);

            transport = new JsonRpcTransport(endpoint.Connect, serverVersion())
            {
                ReadyChanged = ready =>
                {
                    if (!lifetime.IsCancellationRequested) onReady(ready);
                },
                Faulted = ex => Fail($"AI Server connection lost: {ex.Message}"),
                ProviderChanged = status =>
                {
                    if (!lifetime.IsCancellationRequested) ProviderChanged?.Invoke(status);
                },
                AccountsReported = accounts =>
                {
                    if (!lifetime.IsCancellationRequested) AccountsReported?.Invoke(accounts);
                },
            };
            client.Transport = transport;
            Transport = transport;
            _ = Task.Run(() => ConnectClientAsync(Fail), CancellationToken.None);

            // Awaiting the exit directly (rather than an Exited event subscribed after Start)
            // means an immediate crash is never missed.
            try
            {
                await process.WaitForExitAsync(lifetime.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Stop was requested. This runs on the thread pool, so nothing here blocks the game thread.
                await StopAsync(process, transport).ConfigureAwait(false);
            }

            if (stopToken.IsCancellationRequested)
            {
                LogTool.Message("AI Server shutdown.");
                return ServerExit.Stopped;
            }
            if (failed) return ServerExit.Failed;
            if (process.HasExited && process.ExitCode != 0)
            {
                LogTool.Warning($"AI Server exited with non-zero code: {process.ExitCode}");
                return ServerExit.Failed;
            }
            LogTool.Warning("AI Server exited without being asked.");
            return ServerExit.Failed;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or PlatformNotSupportedException)
        {
            _ = launch.Fail(ex);
            LogTool.Error($"Could not start the AI Server: {ex}");
            return ServerExit.Failed;
        }
        finally
        {
            launch.Dispose();
            if (transport is not null)
            {
                if (ReferenceEquals(Transport, transport)) Transport = null;
                if (ReferenceEquals(client.Transport, transport))
                {
                    await client.UpdateRunningStateAsync(false).ConfigureAwait(false);
                    client.Transport = null;
                }
                await transport.DisposeAsync().ConfigureAwait(false);
            }
            if (endpoint.Listen is RpcEndpoint.Unix unix && File.Exists(unix.Path)) File.Delete(unix.Path);
        }
    }

    // The server binds its socket shortly after launch; a stop during that window cancels the connect quietly.
    private async Task ConnectClientAsync(Action<string> fail)
    {
        try
        {
            await client.UpdateRunningStateAsync(true).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // stopped before the server answered
        }
        catch (Exception ex) when (ex is SocketException or IOException or JsonRpcException)
        {
            fail($"Could not reach the AI Server: {ex.Message}");
        }
    }

    // SIGINT first, which the server handles by shutting llamafile down; after the grace period the whole
    // process group is killed. A parameterless wait would also block on the redirected pipes, which an
    // orphaned child could hold open, so every wait here is bounded.
    private static async Task StopAsync(Process process, JsonRpcTransport transport)
    {
        using var span = DevLog.Process.Operation($"pid {process.Id}");
        try
        {
            if (process.HasExited) return;

            // Polite first: the server exits on its own when asked over RPC. Disconnect right away so the
            // server closing the socket is not reported as a lost connection.
            var requested = await transport.ShutdownServerAsync(ShutdownGrace).ConfigureAwait(false);
            await transport.DisconnectAsync().ConfigureAwait(false);
            if (requested)
            {
                using var polite = new CancellationTokenSource(ShutdownGrace);
                try
                {
                    await process.WaitForExitAsync(polite.Token).ConfigureAwait(false);
                    LogTool.Message("AI Server exited on request");
                    _ = span.Return("exited on request");
                    return;
                }
                catch (OperationCanceledException)
                {
                    LogTool.Warning("AI Server accepted the shutdown request but did not exit in time");
                }
            }

            if (ProcessInterruptHelper.SendSigINT(process))
            {
                using var grace = new CancellationTokenSource(ShutdownGrace);
                try
                {
                    await process.WaitForExitAsync(grace.Token).ConfigureAwait(false);
                    LogTool.Message("Process terminated gracefully");
                    _ = span.Return("exited on SIGINT");
                    return;
                }
                catch (OperationCanceledException)
                {
                    LogTool.Warning($"Process did not exit after SIGINT within {ShutdownGrace.TotalSeconds:0}s");
                }
            }
            else
            {
                LogTool.Warning("Failed to send interrupt signal");
            }

            LogTool.Warning("Attempting force kill");
            process.Kill(entireProcessTree: true);
            using var orphan = new CancellationTokenSource(OrphanTimeout);
            try
            {
                await process.WaitForExitAsync(orphan.Token).ConfigureAwait(false);
                _ = span.Return("killed");
            }
            catch (OperationCanceledException)
            {
                LogTool.Warning("AI Server did not release its output after being killed; it is treated as gone anyway.");
                _ = span.Return("killed, output still open");
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            _ = span.Fail(ex);
            LogTool.Error($"Error during process shutdown: {ex}");
        }
    }

    internal static ProcessStartInfo BuildStartInfo(string fileName, string arguments, string workingDirectory) => new()
    {
        FileName = fileName,
        Arguments = arguments,
        WorkingDirectory = workingDirectory,
        RedirectStandardInput = false,
#if DEBUG
        RedirectStandardOutput = true,
        StandardOutputEncoding = Encoding.UTF8,
#endif
        RedirectStandardError = true,
        StandardErrorEncoding = Encoding.UTF8,
        UseShellExecute = false,
        CreateNoWindow = true,
    };

    // The pipe the mod launches the server on and connects to; one per launch.
    internal static ServerEndpoint ChooseEndpoint() => ServerEndpoint.Pipe(ChoosePipe());

    // A Unix socket where the platform has them (short path: the config directory can exceed the
    // 108-byte socket path limit), localhost TCP on an ephemeral port elsewhere.
    internal static RpcEndpoint ChoosePipe()
    {
        if (!OperatingSystem.IsWindows())
        {
            // one path per launch, so a restart's new socket is never unlinked by the old server's cleanup
            var path = Path.Combine(Path.GetTempPath(), $"rwai-{Environment.ProcessId}-{Interlocked.Increment(ref launches)}.sock");
            if (File.Exists(path)) File.Delete(path);
            return new RpcEndpoint.Unix(path);
        }
        using var probe = new TcpListener(System.Net.IPAddress.Loopback, 0);
        probe.Start();
        var port = ((System.Net.IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return new RpcEndpoint.Tcp("127.0.0.1", port);
    }

    // bin/python is a cosmopolitan APE binary: the kernel cannot execve it directly, so it goes through a
    // shell that understands the format (sh on Unix, powershell on Windows). On Linux the shell is started
    // with setsid so the server and the llamafile it spawns form one process group that a single signal
    // reaches; setsid execs in place, so the Process we hold is the group leader.
    internal static (string FileName, string Arguments) BuildLaunchCommand(ModelSize modelSize, RpcEndpoint endpoint, ProviderChoice? provider = null)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
#if DEBUG
        const string logLevel = "DEBUG";
#else
        const string logLevel = "INFO";
#endif
        provider ??= ProviderChoice.LocalModel;
        // the tier chooses the local model file (CUSTOM: the largest under models/); a hosted provider loads none
        var model = provider.Hosted ? ""
            : RuntimeCatalog.ModelFileFor(modelSize) is { } file ? $" --modelsize {modelSize} --model {file}"
            : $" --modelsize {modelSize}";
        var hosted = provider.Hosted ? $" --provider {ModelProviders.WireName(provider.Provider)}" : "";
        if (provider.Hosted && !string.IsNullOrEmpty(provider.Model)) hosted += $" --provider-model {provider.Model}";
        var server = $"bin/python AIServer.pyz --loglevel {logLevel}{model}{hosted} --rpc {endpoint} --parent-pid {Environment.ProcessId}";
        if (OperatingSystem.IsWindows()) return ("powershell.exe", server);
        if (OperatingSystem.IsLinux() && File.Exists("/usr/bin/setsid")) return ("/usr/bin/setsid", "-w sh " + server);
        return ("sh", server);
    }
}
