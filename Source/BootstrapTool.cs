using System.Net.Http;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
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
    private static readonly HttpClient http = CreateHttpClient();
    private static readonly GitHubReleaseClient releases = new(http);
    private static readonly RuntimeInstaller installer = new(http);
    private static AICoreSettings.ModelSize modelPreference = AICoreSettings.ModelSize.MINI;
    private static bool? isConfigured;
    private static SemanticVersion? serverVersion;
    private static bool? internetAccess;
    private static OSPlatform platform;
    private static Architecture arch;
    private static string? modPath;
    private static string? pythonPath;
    private static string? llamaPath;
    private static readonly Lock lockObject = new();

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
        var layout = new RuntimeLayout(modPath);
        pythonPath = layout.Python;
        llamaPath = layout.Llamafile;

        // check if all files/folders are present
        isConfigured = CheckConfigured();
    }

    private static HttpClient CreateHttpClient()
    {
        HttpClient client = new() { Timeout = Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(RuntimeCatalog.UserAgent);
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

        var layout = new RuntimeLayout(modPath!);
        var model = RuntimeCatalog.SelectModel(
            AICoreMod.Settings!.ActiveModelSize,
            RuntimeCatalog.UsesChineseDomains(UpdateLanguage.activeLanguage));

        PercentComplete = 0;
        ServerManager.UpdateServerStatus(ServerManager.ServerStatus.Busy);
        try
        {
            var tag = await installer.InstallAsync(layout, model, percent =>
            {
                PercentComplete = percent;
                ServerManager.UpdateServerStatus(ServerManager.ServerStatus.Busy);
            }, token).ConfigureAwait(false);
            serverVersion = ParseVersion(tag);
            ServerManager.UpdateServerStatus(ServerManager.ServerStatus.Offline);
            LogTool.Message($"RWAI bootstrap complete: server {serverVersion}, model {model.FileName}");
        }
        catch (OperationCanceledException)
        {
            LogTool.Warning("RWAI bootstrap was cancelled.");
            ServerManager.UpdateServerStatus(ServerManager.ServerStatus.Offline);
            return;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or ReleaseAssetNotFoundException or JsonException)
        {
            LogTool.Error($"RWAI bootstrap failed: {ex.Message}");
            ServerManager.UpdateServerStatus(ServerManager.ServerStatus.Error);
            return;
        }

        // Re-check the layout so a download that completed but left something missing still refuses to start.
        if (AICoreMod.Settings.Enabled && (isConfigured = CheckConfigured()) == true)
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
            var latest = await releases.GetLatestAsync(RuntimeCatalog.ServerRepo, token).ConfigureAwait(false);
            SemanticVersion newVersion = ParseVersion(latest.TagName);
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
}
