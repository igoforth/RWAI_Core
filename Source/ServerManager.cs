// Launches and supervises the AIServer python process and publishes its status.
using System.Diagnostics;
using System.Net.Sockets;
using System.Text;
using Verse;

namespace AICore;

public static class ServerManager
{
    public static CancellationTokenSource onQuit = new();
    public static bool Running => !onQuit.IsCancellationRequested;
    public static ServerStatus currentServerStatusEnum = ServerStatus.Offline;
    public static string currentServerStatus = ("RWAI_" + nameof(ServerStatus.Offline)).Translate();
    private static readonly Lock lockObject = new();
    private static readonly TimeSpan SHUTDOWN_GRACE = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan ORPHAN_TIMEOUT = TimeSpan.FromSeconds(5);
    // The supervision task of the current (or most recent) server; a new launch chains after it.
    private static Task? serverTask;
    private static int launches;

    public enum ServerStatus
    {
        Online,
        Busy,
        Error,
        Offline,
    }

    public static void UpdateRunningState(bool enabled)
    {
        if (enabled) Start();
        else Stop();
    }

    public static void Start()
    {
        lock (lockObject)
        {
            // a server is already running or starting
            if (Running && serverTask is { IsCompleted: false }) return;

            onQuit.Dispose();
            onQuit = new CancellationTokenSource();
            StartProcess(onQuit.Token);
        }
    }

    public static void Stop()
    {
        lock (lockObject)
        {
            // Avoid stopping if not running
            if (!Running || currentServerStatusEnum == ServerStatus.Offline) return;

            onQuit.Cancel();
            onQuit.Dispose();
        }
    }

    // For the game's quit path, which gives the stop no time to run otherwise. Blocks the caller
    // until the server has been asked to exit or the timeout passes.
    public static void StopAndWait(TimeSpan timeout)
    {
        Task? task;
        lock (lockObject)
        {
            Stop();
            task = serverTask;
        }
        if (task is null || task.IsCompleted) return;
        if (!task.Wait(timeout))
            LogTool.Warning($"AI Server was still shutting down after {timeout.TotalSeconds:0}s; it exits on its own once the game is gone.");
    }

    // Update server status
    // SIGINT first, which the server handles by shutting llamafile down; after the grace period the whole
    // process group is killed. A parameterless wait would also block on the redirected pipes, which an
    // orphaned child could hold open, so every wait here is bounded.
    private static async Task StopAsync(Process process, JsonRpcTransport? transport)
    {
        try
        {
            if (process.HasExited) return;

            // Polite first: the server exits on its own when asked over RPC. Disconnect right away so the
            // server closing the socket is not reported as a lost connection.
            var requested = transport is not null && await transport.ShutdownServerAsync(SHUTDOWN_GRACE).ConfigureAwait(false);
            if (transport is not null) await transport.DisconnectAsync().ConfigureAwait(false);
            if (requested)
            {
                using var polite = new CancellationTokenSource(SHUTDOWN_GRACE);
                try
                {
                    await process.WaitForExitAsync(polite.Token).ConfigureAwait(false);
                    LogTool.Message("AI Server exited on request");
                    return;
                }
                catch (OperationCanceledException)
                {
                    LogTool.Warning("AI Server accepted the shutdown request but did not exit in time");
                }
            }

            if (ProcessInterruptHelper.SendSigINT(process))
            {
                using var grace = new CancellationTokenSource(SHUTDOWN_GRACE);
                try
                {
                    await process.WaitForExitAsync(grace.Token).ConfigureAwait(false);
                    LogTool.Message("Process terminated gracefully");
                    return;
                }
                catch (OperationCanceledException)
                {
                    LogTool.Warning($"Process did not exit after SIGINT within {SHUTDOWN_GRACE.TotalSeconds:0}s");
                }
            }
            else
            {
                LogTool.Warning("Failed to send interrupt signal");
            }

            LogTool.Warning("Attempting force kill");
            process.Kill(entireProcessTree: true);
            using var orphan = new CancellationTokenSource(ORPHAN_TIMEOUT);
            try
            {
                await process.WaitForExitAsync(orphan.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                LogTool.Warning("AI Server did not release its output after being killed; its status is reported as Offline anyway.");
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            LogTool.Error($"Error during process shutdown: {ex}");
        }
    }

    public static void UpdateServerStatus(ServerStatus status)
    {
        currentServerStatusEnum = status;
        currentServerStatus = ("RWAI_" + status.ToString()).Translate();
        // Busy means either "downloading NN%" or "server starting"; only the former has a number
        if (status == ServerStatus.Busy && BootstrapTool.IsBootstrapping)
            currentServerStatus += $" {BootstrapTool.PercentComplete}%";
    }

    private static void StartProcess(CancellationToken token)
    {
        var endpoint = ChooseEndpoint();
        var (shellBin, shellArgs) = BuildLaunchCommand(AICoreMod.Settings!.ActiveModelSize, endpoint);
        LogTool.Debug($"Server launch: {shellBin} {shellArgs}");
        var modPath = BootstrapTool.Layout?.Root
            ?? throw new InvalidOperationException("BootstrapTool.Init must run before the server starts");

        // Chain after the previous server's supervision so a restart never has two servers up at once.
        var previous = serverTask ?? Task.CompletedTask;
        serverTask = previous.ContinueWith(
            _ => ManageServerAsync(shellBin, shellArgs, modPath, endpoint, token),
            CancellationToken.None,
            TaskContinuationOptions.None,
            TaskScheduler.Default).Unwrap();
    }

    // A Unix socket where the platform has them (short path: the config directory can exceed the
    // 108-byte socket path limit), localhost TCP on an ephemeral port elsewhere.
    internal static RpcEndpoint ChooseEndpoint()
    {
        if (!OperatingSystem.IsWindows())
        {
            // one path per launch, so a restart's new socket is never unlinked by the old server's cleanup
            var path = Path.Combine(Path.GetTempPath(), $"rwai-{Environment.ProcessId}-{Interlocked.Increment(ref launches)}.sock");
            if (File.Exists(path)) File.Delete(path);
            return new RpcEndpoint.Unix(path);
        }
        using var probe = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        probe.Start();
        var port = ((System.Net.IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return new RpcEndpoint.Tcp("127.0.0.1", port);
    }

    // bin/python is a cosmopolitan APE binary: the kernel cannot execve it directly, so it goes through a
    // shell that understands the format (sh on Unix, powershell on Windows). On Linux the shell is started
    // with setsid so the server and the llamafile it spawns form one process group that a single signal
    // reaches; setsid execs in place, so the Process we hold is the group leader.
    internal static (string FileName, string Arguments) BuildLaunchCommand(AICoreSettings.ModelSize modelSize, RpcEndpoint endpoint)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
#if DEBUG
        const string logLevel = "DEBUG";
#else
        const string logLevel = "INFO";
#endif
        var model = RuntimeCatalog.ModelFileFor(modelSize) is { } file ? $" --model {file}" : "";
        var server = $"bin/python AIServer.pyz --loglevel {logLevel} --modelsize {modelSize}{model} --rpc {endpoint} --parent-pid {Environment.ProcessId}";
        if (OperatingSystem.IsWindows()) return ("powershell.exe", server);
        if (OperatingSystem.IsLinux() && File.Exists("/usr/bin/setsid")) return ("/usr/bin/setsid", "-w sh " + server);
        return ("sh", server);
    }

    // The server binds its socket shortly after launch; a stop during that window cancels the connect quietly.
    private static async Task ConnectClientAsync()
    {
        try
        {
            await AICoreMod.Client.UpdateRunningStateAsync(true).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // stopped before the server answered
        }
        catch (Exception ex) when (ex is SocketException or IOException or JsonRpcException)
        {
            LogTool.Warning($"Could not reach the AI Server: {ex.Message}");
            UpdateServerStatus(ServerStatus.Error);
        }
    }

    private static async Task ManageServerAsync(string shellBin, string shellArgs, string modPath, RpcEndpoint endpoint, CancellationToken token)
    {
        JsonRpcTransport? transport = null;

        try
        {
            using (var process = new Process
            {
                StartInfo =
                {
                    FileName = shellBin,
                    Arguments = shellArgs,
                    WorkingDirectory = modPath,
                    RedirectStandardInput = false,
#if DEBUG
                    RedirectStandardOutput = true,
                    StandardOutputEncoding = Encoding.UTF8,
#endif
                    RedirectStandardError = true,
                    StandardErrorEncoding = Encoding.UTF8,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                },
            })
            {
                process.ErrorDataReceived += (sender, args) =>
                {
                    // the python logger writes to stderr
                    if (!string.IsNullOrEmpty(args.Data)) LogTool.Message(args.Data);
                };
#if DEBUG
                process.OutputDataReceived += (sender, args) =>
                {
                    if (!string.IsNullOrEmpty(args.Data)) LogTool.Debug(args.Data);
                };
#endif

                _ = process.Start();
#if DEBUG
                process.BeginOutputReadLine();
#endif
                process.BeginErrorReadLine();

                // Online only once the server reports llamafile ready; until then the chip shows Busy.
                UpdateServerStatus(ServerStatus.Busy);
                LogTool.Message("AI Server started.");

                transport = new JsonRpcTransport(endpoint, BootstrapTool.ServerVersion.ToString());
                transport.ReadyChanged += ready => UpdateServerStatus(ready ? ServerStatus.Online : ServerStatus.Busy);
                transport.Faulted += ex =>
                {
                    LogTool.Warning($"AI Server connection lost: {ex.Message}");
                    UpdateServerStatus(ServerStatus.Error);
                };
                AICoreMod.Client.Transport = transport;
                _ = Task.Run(ConnectClientAsync, CancellationToken.None);

                // Awaiting the exit directly (rather than an Exited event subscribed after Start)
                // means an immediate crash is never missed and the status always leaves Online.
                try
                {
                    await process.WaitForExitAsync(token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    // Stop was requested. This runs on the thread pool, so nothing here blocks the game thread.
                    await StopAsync(process, transport).ConfigureAwait(false);
                }

                if (process.HasExited && !token.IsCancellationRequested && process.ExitCode != 0)
                {
                    LogTool.Warning($"AI Server exited with non-zero code: {process.ExitCode}");
                    UpdateServerStatus(ServerStatus.Error);
                }
                else
                {
                    LogTool.Message("AI Server shutdown.");
                    UpdateServerStatus(ServerStatus.Offline);
                }
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or PlatformNotSupportedException)
        {
            LogTool.Error($"Could not start the AI Server: {ex}");
            UpdateServerStatus(ServerStatus.Error);
        }
        finally
        {
            if (transport is not null)
            {
                if (ReferenceEquals(AICoreMod.Client.Transport, transport))
                {
                    await AICoreMod.Client.UpdateRunningStateAsync(false).ConfigureAwait(false);
                    AICoreMod.Client.Transport = null;
                }
                await transport.DisposeAsync().ConfigureAwait(false);
            }
            if (endpoint is RpcEndpoint.Unix unix && File.Exists(unix.Path)) File.Delete(unix.Path);
        }
    }
}
