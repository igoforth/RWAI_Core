using System.Collections;
using System.Diagnostics;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using NuGet.Versioning;
using UnityEngine;
using Verse;

namespace AICore;

// once configured, layout should look like this:
// root:
//   Darwin  - ~/Library/Application Support/RimWorld/RWAI/
//   Windows - %USERPROFILE%\AppData\LocalLow\Ludeon Studios\RimWorld by Ludeon Studios\RWAI\
//   Linux   - ~/.config/unity3d/Ludeon Studios/RimWorld by Ludeon Studios/RWAI/
// files:
// ./bin/curl (win curl.exe)
// ./bin/llamafile (win llamafile.exe)
// ./bin/python (win python.exe)
// ./models/Phi-3-mini-128k-instruct.Q4_K_M.gguf
// ./AIServer.pyz
// ./.version
public static class BootstrapTool
{
    public static CancellationTokenSource onQuit = new();
    public static bool Running => !onQuit.IsCancellationRequested;
    public static bool IsConfigured
    {
        get
        {
            if (isConfigured == null)
            {
                isConfigured = CheckConfigured();
                return (bool)isConfigured;
            }
            else if (AICoreMod.Settings != null && modelPreference != AICoreMod.Settings.ActiveModelSize)
            {
                modelPreference = AICoreMod.Settings.ActiveModelSize;
                isConfigured = CheckConfigured();
                return (bool)isConfigured;
            }
            return (bool)isConfigured;
        }
    }
    public static int PercentComplete;
    public static int VRAM;
    public static SemanticVersion ServerVersion => serverVersion ?? SemanticVersion.Parse("0.1.0-alpha");
    private const string releaseString =
        "https://api.github.com/repos/igoforth/RWAILib/releases/latest";
    private const string bootstrapString =
        "https://github.com/igoforth/RWAILib/releases/latest/download/bootstrap.py";
    private const string pythonString = "https://cosmo.zip/pub/cosmos/v/3.9.2/bin/python";
    private const string userAgent = "igoforth/RWAILib";
    private static readonly HttpClient http = CreateHttpClient();
    private static AICoreSettings.ModelSize modelPreference = AICoreSettings.ModelSize.MINI;
    private static bool? isConfigured;
    private static SemanticVersion? serverVersion;
    private static bool? internetAccess;
    private static OSPlatform platform;
    private static Architecture arch;
    private static string? shellBin;
    private static string? modPath;
    private static string? pythonPath;
    private static string? scriptPath;
    private static string? llamaPath;
    private static readonly Lock lockObject = new();
    private static Process? bootstrapProcess;

    public static void Init()
    {
        // hardware detection
        (platform, arch, VRAM) = GetSystemInfo();

        // modPath related settings
        modPath = Path.Combine(
            Directory.GetParent(GenFilePaths.ConfigFolderPath).ToStringSafe(),
            "RWAI"
        );
        if (!Directory.Exists(modPath)) _ = Directory.CreateDirectory(modPath);

        // bin paths
        shellBin = platform == OSPlatform.Windows ? "powershell.exe" : "sh";
        pythonPath = Path.Combine(
            modPath,
            "bin",
            platform == OSPlatform.Windows ? "python.exe" : "python"
        );
        scriptPath = Path.Combine(modPath, "bootstrap.py");
        llamaPath = Path.Combine(
            modPath,
            "bin",
            platform == OSPlatform.Windows ? "llamafile.exe" : "llamafile"
        );

        // check if all files/folders are present
        isConfigured = CheckConfigured();
    }

    private static HttpClient CreateHttpClient()
    {
        HttpClient client = new() { Timeout = Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(userAgent);
        return client;
    }

    // Check for internet access
    public static bool CheckInternet()
    {
        // Google DNS and Alibaba Cloud DNS
        string[] dnsAddresses = ["8.8.8.8", "100.100.2.136"];

        using var pingSender = new Ping();
        foreach (var address in dnsAddresses)
        {
            try
            {
                var pingReply = pingSender.Send(address);
                if (pingReply.Status == IPStatus.Success)
                    return true;
            }
            catch (PingException)
            {
                // Continue to the next address
            }
        }

        return false;
    }

    public static void UpdateRunningState(bool enabled)
    {
        if (enabled) Start();
        else Stop();
    }

    public static void Reset()
    {
        lock (lockObject)
        {
            // Stop only if the bootstrap is ongoing
            if (Running) Stop();

            // Stop client and server
            JobClient.UpdateRunningState(false);
            ServerManager.UpdateRunningState(false);

            // DELETE RUNTIME FOLDER
            try
            {
                if (Directory.Exists(modPath)) Directory.Delete(modPath, true);
            }
            catch (IOException ex)
            {
                LogTool.Error($"Failed to delete runtime folder: {ex.Message}");
            }

            // Restart the bootstrap process
            Start();
        }
    }

    public static bool CheckConfigured()
    {
        if (modPath == null || llamaPath == null || pythonPath == null) return false;

        var directoryPathList = new[]
        {
            Path.Combine(modPath, "bin"),
            Path.Combine(modPath, "models")
        };

        // Check if directories exist
        foreach (var filePath in directoryPathList)
            if (!Directory.Exists(filePath))
                return false;

        var filePathList = new[]
        {
            llamaPath,
            pythonPath,
            Path.Combine(modPath, "AIServer.pyz"),
            Path.Combine(modPath, ".version")
        };

        // Check if files exist
        foreach (var filePath in filePathList)
            if (!File.Exists(filePath))
                return false;

        // Get current version
        serverVersion = ParseVersion(File.ReadAllText(Path.Combine(modPath, ".version")));

        // Get model size details from settings
        var modelsPath = Path.Combine(modPath, "models");
        var (_, size) = AICoreSettings.AvailableModelSizes.TryGetValue(modelPreference);
        ulong modelSizeBytes = ((ulong)size) * 1000 * 1000;

        // temporary fixes
#pragma warning disable CA1308 // Normalize strings to uppercase
        var tempModelName = modelPreference.ToString().ToLowerInvariant();
#pragma warning restore CA1308 // Normalize strings to uppercase
        if (tempModelName == "small") tempModelName = "medium"; // temporary because there is no Phi-3-small gguf yet

        // Get all files in models directory
        var files = Directory.GetFiles(modelsPath);
        if (files.Length == 0)
            return false;
        // if "custom" and directory is not empty
        else if (tempModelName == "custom")
            return true;

        // Get files that match the model size name pattern
        files = Directory.GetFiles(modelsPath, "*" + tempModelName + "*");
        if (files.Length == 0)
            return false;

        // Ensure each file in "files" is at least above modelSizeBytes
        foreach (var file in files)
        {
            FileInfo fileInfo = new(file);
            if (fileInfo.Length < (long)modelSizeBytes)
                return false;
        }

        LogTool.Message($"You are running version {serverVersion}");
        return true;
    }

    private static void Start()
    {
        lock (lockObject)
        {
            // Avoid starting if already running
            if (Running && ServerManager.currentServerStatusEnum == ServerManager.ServerStatus.Busy) return;

            // Reset the CancellationTokenSource when starting
            onQuit.Dispose();
            onQuit = new CancellationTokenSource();

            // Turn off client and server so they don't interrupt update
            AICoreMod.Client.UpdateRunningStateAsync(false).GetAwaiter().GetResult();
            ServerManager.UpdateRunningState(false);

            // Start the bootstrap process
            Run(onQuit.Token);
        }
    }

    private static void Stop()
    {
        lock (lockObject)
        {
            // Avoid stopping if cancellation is not requested
            if (!Running) return;

            onQuit.Cancel();
            onQuit.Dispose();
        }
    }

    private static (OSPlatform, Architecture, int) GetSystemInfo()
    {
        var platform = RuntimeInformation.IsOSPlatform(OSPlatform.Windows)
            ? OSPlatform.Windows
            : RuntimeInformation.IsOSPlatform(OSPlatform.Linux)
                ? OSPlatform.Linux
                : RuntimeInformation.IsOSPlatform(OSPlatform.OSX)
                    ? OSPlatform.OSX
                    : throw new PlatformNotSupportedException("Unsupported OS platform.");

        var arch = RuntimeInformation.OSArchitecture switch
        {
            Architecture.X64 => Architecture.X64,
            Architecture.X86 => Architecture.X86,
            Architecture.Arm64 => Architecture.Arm64,
            _ => throw new PlatformNotSupportedException("Unsupported architecture.")
        };

        var vram = GetVRAM();

        return (platform, arch, vram);
    }

    internal static SemanticVersion ParseVersion(string version)
    {
        version = version.Trim();
        // Strip "v" from the beginning of the version if it exists
        if (version.StartsWith('v'))
        {
            version = version[1..];
        }
        return SemanticVersion.Parse(version);
    }

    private static void Run(CancellationToken token)
    {
        if (AICoreMod.Settings == null) return;

        try
        {
            _ = Task.Run(async () => await ManageBootstrapAsync(token).ConfigureAwait(false), token);
        }
        catch (Exception ex)
        {
            LogTool.Error("Error during bootstrap process:" + ex.Message);
        }
    }

    private static int GetVRAM()
    {
        try
        {
            return SystemInfo.graphicsMemorySize;  // Already returns in MB
        }
        catch (Exception ex)
        {
            LogTool.Error($"Error getting VRAM info: {ex.Message}");
            return 0;
        }
    }

    private static async Task ManageBootstrapAsync(CancellationToken token)
    {
        // Check for updates and decide if an update should be applied
        var (update, version) = await CheckServerUpdateAsync(token).ConfigureAwait(false);
        if (token.IsCancellationRequested) return;
        if (!update && isConfigured == true)
        {
            ServerManager.UpdateRunningState(AICoreMod.Settings!.Enabled);
            await AICoreMod.Client.UpdateRunningStateAsync(AICoreMod.Settings!.Enabled).ConfigureAwait(false);
            return;
        }
        else
        {
            if (version == null) LogTool.Message("RWAI files haven't been found!");
            else LogTool.Message($"RWAI has found a new version: {version}");
        }

        LogTool.Message("RWAI has begun bootstrapping!");

        // Fetch the bootstrap script required to update
        var result = await FetchBootstrapperAsync(token).ConfigureAwait(false);
        if (!result.HasValue || token.IsCancellationRequested)
        {
            LogTool.Error("Update failed or was cancelled.");
            return;
        }
        var (pythonPath, scriptContent) = result.Value;

        // Initialize placeholders in script
        scriptContent = InitializePlaceholders(scriptContent);
        await File.WriteAllTextAsync(scriptPath!, scriptContent, token).ConfigureAwait(false);

        // Run bootstrapper only if the update was successful or not needed
        bool bootstrapResult = PerformBootstrap(pythonPath, token);
        if (!bootstrapResult && token.IsCancellationRequested)
        {
            LogTool.Error("Bootstrap process failed or was cancelled in a way that made it close unexpectedly.");
        }

        if (bootstrapProcess != null)
        {
            bootstrapProcess.Dispose();
            bootstrapProcess = null;
        }

        if (!bootstrapResult) return;

        // If Enabled is set in settings, server should automatically start.
        // isConfigured is re-checked so a bootstrap that exited 0 but left files missing still refuses to start.
        if (AICoreMod.Settings!.Enabled && (isConfigured = CheckConfigured()) == true)
        {
            ServerManager.UpdateRunningState(AICoreMod.Settings.Enabled);
            await AICoreMod.Client.UpdateRunningStateAsync(AICoreMod.Settings.Enabled).ConfigureAwait(false);
        }
    }

    // compare github api against pinned "./.version"
    private static async Task<(bool shouldUpdate, SemanticVersion? version)> CheckServerUpdateAsync(CancellationToken token)
    {
        SemanticVersion? oldVersion = null;

        try
        {
            // check for ".version" file
            var versionPath = Path.Combine(modPath!, ".version");
            if (!File.Exists(versionPath)) return (true, oldVersion);
            oldVersion = serverVersion ?? ParseVersion(await File.ReadAllTextAsync(versionPath, token).ConfigureAwait(false));

            // check for internet
            internetAccess = CheckInternet();
            if (internetAccess == false) return (false, oldVersion);

            // compare ".version" file with latest
            string apiContent = await DownloadStringAsync(new Uri(releaseString), token).ConfigureAwait(false);

            using var json = JsonDocument.Parse(apiContent);
            var tagName = json.RootElement.GetProperty("tag_name").GetString()
                ?? throw new JsonException("GitHub release has no tag_name");
            SemanticVersion newVersion = ParseVersion(tagName);
            return newVersion > oldVersion ? (true, newVersion) : (false, oldVersion);
        }
        catch (FileNotFoundException ex)
        {
            LogTool.Warning($"File not found: {ex}");
            return (true, oldVersion);
        }
        catch (UriFormatException ex)
        {
            LogTool.Error($"Invalid URI format: {ex}");
            return (false, oldVersion);
        }
        catch (HttpRequestException ex)
        {
            LogTool.Error($"HTTP request error: {ex}");
            return (false, oldVersion);
        }
        catch (JsonException ex)
        {
            LogTool.Error($"JSON parsing error: {ex}");
            return (false, oldVersion);
        }
        catch (IOException ex)
        {
            LogTool.Error($"IO error: {ex}");
            return (false, oldVersion);
        }
    }

    private static async Task<(string binPath, string scriptContent)?> FetchBootstrapperAsync(CancellationToken token)
    {
        if (pythonPath == null) return null;

        var binPath = Directory.GetParent(pythonPath)!.FullName;
        if (!Directory.Exists(binPath)) _ = Directory.CreateDirectory(binPath);

        try
        {
            Task pythonDownload = DownloadFileAsync(new Uri(pythonString), pythonPath, token);
            Task<string> scriptDownload = DownloadStringAsync(new Uri(bootstrapString), token);
            await Task.WhenAll(pythonDownload, scriptDownload).ConfigureAwait(false);
            return (pythonPath, await scriptDownload.ConfigureAwait(false));
        }
        catch (HttpRequestException ex)
        {
            ServerManager.UpdateServerStatus(ServerManager.ServerStatus.Error);
            LogTool.Error("HTTP Error when downloading script or Python binary");
            LogTool.Error($"{ex.Message}");
            return null;
        }
        catch (IOException ex)
        {
            ServerManager.UpdateServerStatus(ServerManager.ServerStatus.Error);
            LogTool.Error($"IO error when downloading script or Python binary: {ex.Message}");
            return null;
        }
    }

    private static string InitializePlaceholders(string script)
    {
        // Modify language placeholder
        string placeholder = "PLACEHOLDER_STRING_LANGUAGE";
        string languageValue = LanguageMapping.FindKeyByValue(UpdateLanguage.activeLanguage);
        script = script.Replace(placeholder, languageValue, StringComparison.Ordinal);

        // Modify model size placeholder
        placeholder = "PLACEHOLDER_STRING_MODELSIZE";
        string modelSize = AICoreMod.Settings!.ActiveModelSize.ToString();
        script = script.Replace(placeholder, modelSize, StringComparison.Ordinal);

        return script;
    }

    private static async Task<string> DownloadStringAsync(Uri url, CancellationToken token)
    {
        using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        _ = response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
    }

    // Streams to a temporary sibling and renames on success, so a cancelled download never leaves a partial file behind.
    private static async Task DownloadFileAsync(Uri url, string destination, CancellationToken token)
    {
        var temp = destination + ".part";
        try
        {
            using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            _ = response.EnsureSuccessStatusCode();
            using (var source = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false))
            using (var target = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true))
            {
                await source.CopyToAsync(target, token).ConfigureAwait(false);
            }
            File.Move(temp, destination, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }

    private static bool ExecuteCommand(string command, string arguments, string successMessage)
    {
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = command,
                Arguments = arguments,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            }
        };
        _ = process.Start();
        process.WaitForExit();
        if (process.ExitCode != 0)
        {
            ServerManager.UpdateServerStatus(ServerManager.ServerStatus.Error);
            LogTool.Error($"Failed to execute command: {process.StandardError.ReadToEnd()}");
            return false;
        }
#if DEBUG
        LogTool.Debug(successMessage);
#endif
        return true;
    }

    private static bool PrepareExecutable(string executablePath)
    {
        if (shellBin == null) throw new InvalidOperationException("Shell path must be parsed before running commands!");

        if (platform == OSPlatform.Windows)
        {
            // Remove Mark of the Web
            if (!ExecuteCommand(shellBin, $"Unblock-File -Path '{executablePath}'", $"Mark of the Web removed from {executablePath}"))
                return false;

            // Set integrity level
            return ExecuteCommand(shellBin, $"icacls '{executablePath}' /setintegritylevel Medium", $"Integrity level set to Medium for {executablePath}");
        }
        else
        {
            // Make executable on Unix-like systems
            return ExecuteCommand("chmod", $"+x \"{executablePath}\"", $"Made {executablePath} executable");
        }
    }

    private static bool PerformBootstrap(string pythonPath, CancellationToken token)
    {
        const int SHUTDOWN_TIMEOUT_MS = 1000; // 1 second

        try
        {
            _ = PrepareExecutable(pythonPath);

            using (bootstrapProcess = new Process
            {
                EnableRaisingEvents = true,
                StartInfo = {
                    FileName = shellBin,
                    Arguments = "bin/python -u bootstrap.py",
                    WorkingDirectory = modPath,
                    RedirectStandardOutput = true,
                    StandardOutputEncoding = Encoding.UTF8,
                    UseShellExecute = false,
                    CreateNoWindow = true
                }
            })
            {
                // Copy existing environment variables
                foreach (DictionaryEntry de in Environment.GetEnvironmentVariables())
                    bootstrapProcess.StartInfo.EnvironmentVariables[de.Key.ToString()!] = de.Value?.ToString();

                // Add STEAM_RUNTIME=0 to the environment variables
                bootstrapProcess.StartInfo.EnvironmentVariables["STEAM_RUNTIME"] = "0";
                if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
                    bootstrapProcess.StartInfo.EnvironmentVariables["LD_LIBRARY_PATH"] =
                        RuntimeInformation.OSArchitecture == Architecture.X86 ? "/usr/lib/i386-linux-gnu" : "/usr/lib/x86_64-linux-gnu";

                _ = bootstrapProcess.Start();
                ServerManager.UpdateServerStatus(ServerManager.ServerStatus.Busy);
#if DEBUG
                LogTool.Debug("Process started.");
#endif
                using var registration = token.Register(() =>
                {
                    try
                    {
                        if (bootstrapProcess.HasExited) return;

                        if (ProcessInterruptHelper.SendSigINT(bootstrapProcess))
                        {
                            if (bootstrapProcess.WaitForExit(SHUTDOWN_TIMEOUT_MS))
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
                        bootstrapProcess.Kill(entireProcessTree: true);
                    }
                    catch (Exception ex)
                    {
                        LogTool.Error($"Error during process shutdown: {ex}");
                    }
                });

                using (StreamReader reader = bootstrapProcess.StandardOutput)
                {
                    string? outputLine;
                    // bootstrap.py prints bare integer percentages as it downloads
                    while ((outputLine = reader.ReadLine()) != null)
                    {
#if DEBUG
                        LogTool.Debug($"Output received: {outputLine}");
#endif
                        if (int.TryParse(outputLine, out PercentComplete))
                            ServerManager.UpdateServerStatus(ServerManager.ServerStatus.Busy);
                    }
                }

#if DEBUG
                LogTool.Debug("Finished reading output stream.");
#endif

                bootstrapProcess.WaitForExit();

                var versionFile = Path.Combine(modPath!, ".version");
                if (File.Exists(versionFile))
                    serverVersion = ParseVersion(File.ReadAllText(versionFile));

#if DEBUG
                var elapsedTime = Math.Round(
                    (bootstrapProcess.ExitTime - bootstrapProcess.StartTime).TotalMilliseconds
                );
                LogTool.Debug($"Exit time    : {bootstrapProcess.ExitTime}");
                LogTool.Debug($"Exit code    : {bootstrapProcess.ExitCode}");
                LogTool.Debug($"Elapsed time : {elapsedTime}");
#endif

                if (bootstrapProcess.ExitCode is not 0 and not 1)
                {
                    LogTool.Warning($"Bootstrap process exited with non-zero code: {bootstrapProcess.ExitCode}");
                    ServerManager.UpdateServerStatus(ServerManager.ServerStatus.Error);
                }
                else
                {
                    ServerManager.UpdateServerStatus(ServerManager.ServerStatus.Offline);
                }
                return bootstrapProcess.ExitCode is 0 or 1;
            }
        }
        catch (InvalidOperationException ex)
        {
            LogTool.Error($"Invalid operation error starting process: {ex}");
            ServerManager.UpdateServerStatus(ServerManager.ServerStatus.Error);
            return false;
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            LogTool.Error($"Win32 error starting process: {ex}");
            ServerManager.UpdateServerStatus(ServerManager.ServerStatus.Error);
            return false;
        }
        catch (PlatformNotSupportedException ex)
        {
            LogTool.Error($"Platform not supported error starting process: {ex}");
            ServerManager.UpdateServerStatus(ServerManager.ServerStatus.Error);
            return false;
        }
    }
}
