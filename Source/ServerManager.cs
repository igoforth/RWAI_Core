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
    public static string currentServerStatus = ("RWAI_" + ServerStatus.Offline.ToString()).Translate();
    private static readonly Lock lockObject = new();
    private static Process? serverProcess;

    public enum ServerStatus
    {
        Online,
        Busy,
        Error,
        Offline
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
    public static void UpdateServerStatus(ServerStatus status)
    {
        currentServerStatusEnum = status;
        currentServerStatus = ("RWAI_" + status.ToString()).Translate();
        if (currentServerStatusEnum == ServerStatus.Busy)
            currentServerStatus += $" {BootstrapTool.PercentComplete}%";
    }

    private static void StartProcess(CancellationToken token)
    {
        // bin/python is a cosmopolitan APE binary: the kernel cannot execve it directly, so it
        // has to go through a shell (sh on Unix, powershell on Windows), which understands the format.
        var shellBin = OperatingSystem.IsWindows() ? "powershell.exe" : "sh";
#if DEBUG
        var shellArgs = $"bin/python AIServer.pyz --loglevel DEBUG --modelsize {AICoreMod.Settings!.ActiveModelSize}";
#else
        var shellArgs = $"bin/python AIServer.pyz --loglevel INFO --modelsize {AICoreMod.Settings!.ActiveModelSize}";
#endif
        LogTool.Debug($"Server args: {shellArgs}");
        var modPath = BootstrapTool.Layout?.Root
            ?? throw new InvalidOperationException("BootstrapTool.Init must run before the server starts");

        _ = Task.Run(() => ManageServerAsync(shellBin, shellArgs, modPath, token), CancellationToken.None);
    }

    private static async Task ManageServerAsync(string shellBin, string shellArgs, string modPath, CancellationToken token)
    {
        const int SHUTDOWN_TIMEOUT_MS = 1000; // 1 second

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
                    CreateNoWindow = true
                }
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

                using var registration = token.Register(() =>
                {
                    try
                    {
                        if (serverProcess.HasExited) return;

                        if (ProcessInterruptHelper.SendSigINT(serverProcess))
                        {
                            if (serverProcess.WaitForExit(SHUTDOWN_TIMEOUT_MS))
                            {
                                LogTool.Message("Process terminated gracefully");
                                return;
                            }
                            LogTool.Warning("Process did not exit after SIGINT within timeout");
                        }
                        else
                        {
                            LogTool.Warning("Failed to send interrupt signal");
                        }

                        LogTool.Warning("Attempting force kill");
                        serverProcess.Kill(entireProcessTree: true);
                    }
                    catch (Exception ex)
                    {
                        LogTool.Error($"Error during process shutdown: {ex}");
                    }
                });

                // Awaiting the exit directly (rather than an Exited event subscribed after Start)
                // means an immediate crash is never missed and the status always leaves Online.
                try
                {
                    await serverProcess.WaitForExitAsync(token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    // the registration above is stopping the process; wait for it to finish
                    await serverProcess.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
                }

                LogTool.Debug($"Exit code    : {serverProcess.ExitCode}");
                if (!token.IsCancellationRequested && serverProcess.ExitCode != 0)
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
