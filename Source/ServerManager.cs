// Launches and supervises the AIServer python process and publishes its status.
using System.Diagnostics;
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
    private static readonly TimeSpan SHUTDOWN_GRACE = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan ORPHAN_TIMEOUT = TimeSpan.FromSeconds(5);
    private static Process? serverProcess;

    public enum ServerStatus
    {
        Online,
        Busy,
        Error,
        Offline,
    }

    public static void UpdateRunningState(bool enabled)
    {
        // if BootstrapTool is not running, then start
        if (enabled && currentServerStatusEnum != ServerStatus.Busy) Start();
        else Stop();
    }

    public static void Start()
    {
        lock (lockObject)
        {
            // Avoid starting if already running
            if (Running && currentServerStatusEnum == ServerStatus.Online) return;

            // Reset the CancellationTokenSource when starting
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

    // Update server status
    // SIGINT first, which the server handles by shutting llamafile down; after the grace period the whole
    // process group is killed. A parameterless wait would also block on the redirected pipes, which an
    // orphaned child could hold open, so every wait here is bounded.
    private static async Task StopAsync(Process process)
    {
        try
        {
            if (process.HasExited) return;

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
        if (currentServerStatusEnum == ServerStatus.Busy)
            currentServerStatus += $" {BootstrapTool.PercentComplete}%";
    }

    private static void StartProcess(CancellationToken token)
    {
        var (shellBin, shellArgs) = BuildLaunchCommand(AICoreMod.Settings!.ActiveModelSize);
        LogTool.Debug($"Server launch: {shellBin} {shellArgs}");
        var modPath = BootstrapTool.Layout?.Root
            ?? throw new InvalidOperationException("BootstrapTool.Init must run before the server starts");

        _ = Task.Run(() => ManageServerAsync(shellBin, shellArgs, modPath, token), CancellationToken.None);
    }

    // bin/python is a cosmopolitan APE binary: the kernel cannot execve it directly, so it goes through a
    // shell that understands the format (sh on Unix, powershell on Windows). On Linux the shell is started
    // with setsid so the server and the llamafile it spawns form one process group that a single signal
    // reaches; setsid execs in place, so the Process we hold is the group leader.
    internal static (string FileName, string Arguments) BuildLaunchCommand(AICoreSettings.ModelSize modelSize)
    {
#if DEBUG
        const string logLevel = "DEBUG";
#else
        const string logLevel = "INFO";
#endif
        var server = $"bin/python AIServer.pyz --loglevel {logLevel} --modelsize {modelSize}";
        if (OperatingSystem.IsWindows()) return ("powershell.exe", server);
        if (OperatingSystem.IsLinux() && File.Exists("/usr/bin/setsid")) return ("/usr/bin/setsid", "-w sh " + server);
        return ("sh", server);
    }

    private static async Task ManageServerAsync(string shellBin, string shellArgs, string modPath, CancellationToken token)
    {

        try
        {
            using (serverProcess = new Process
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
                serverProcess.ErrorDataReceived += (sender, args) =>
                {
                    // the python logger writes to stderr
                    if (!string.IsNullOrEmpty(args.Data)) LogTool.Message(args.Data);
                };
#if DEBUG
                serverProcess.OutputDataReceived += (sender, args) =>
                {
                    if (!string.IsNullOrEmpty(args.Data)) LogTool.Debug(args.Data);
                };
#endif

                _ = serverProcess.Start();
#if DEBUG
                serverProcess.BeginOutputReadLine();
#endif
                serverProcess.BeginErrorReadLine();

                UpdateServerStatus(ServerStatus.Online);
                LogTool.Message("AI Server started.");

                // Awaiting the exit directly (rather than an Exited event subscribed after Start)
                // means an immediate crash is never missed and the status always leaves Online.
                try
                {
                    await serverProcess.WaitForExitAsync(token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    // Stop was requested. This runs on the thread pool, so nothing here blocks the game thread.
                    await StopAsync(serverProcess).ConfigureAwait(false);
                }

                if (serverProcess.HasExited && !token.IsCancellationRequested && serverProcess.ExitCode != 0)
                {
                    LogTool.Warning($"AI Server exited with non-zero code: {serverProcess.ExitCode}");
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
            serverProcess = null;
        }
    }
}
