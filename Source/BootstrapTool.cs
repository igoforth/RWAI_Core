using System.Text.Json;
using NuGet.Versioning;
using UnityEngine;
using Verse;

namespace AICore;

// Owns the RWAI runtime directory beside the game's Config folder (see RuntimeLayout for its contents):
// checks whether it is complete, checks GitHub for a newer server, and runs RuntimeInstaller when needed.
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
    internal static SemanticVersion ServerVersion => serverVersion ?? SemanticVersion.Parse("0.1.0-alpha");
    internal static RuntimeLayout? Layout => layout;
    private static readonly TimeSpan updateCheckTimeout = TimeSpan.FromSeconds(15);
    private static readonly HttpClient http = CreateHttpClient();
    private static readonly GitHubReleaseClient releases = new(http);
    private static readonly RuntimeInstaller installer = new(http);
    private static AICoreSettings.ModelSize modelPreference = AICoreSettings.ModelSize.MINI;
    private static bool? isConfigured;
    private static SemanticVersion? serverVersion;
    private static string? modPath;
    private static RuntimeLayout? layout;
    private static readonly Lock lockObject = new();
    private static int bootstrapping; // 1 while ManageBootstrapAsync runs

    public static void Init()
    {
        VRAM = GetVRAM();

        // modPath related settings
        modPath = Path.Combine(
            Directory.GetParent(GenFilePaths.ConfigFolderPath).ToStringSafe(),
            "RWAI"
        );
        if (!Directory.Exists(modPath)) _ = Directory.CreateDirectory(modPath);

        layout = new RuntimeLayout(modPath);

        // check if all files/folders are present
        isConfigured = CheckConfigured();
    }

    private static HttpClient CreateHttpClient()
    {
        HttpClient client = new() { Timeout = Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(RuntimeCatalog.UserAgent);
        return client;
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
        if (layout == null) return false;

        var model = RuntimeCatalog.SelectModel(modelPreference, RuntimeCatalog.UsesChineseDomains(UpdateLanguage.activeLanguage));
        if (modelPreference == AICoreSettings.ModelSize.CUSTOM) model = model with { Size = AICoreSettings.ModelSize.CUSTOM };
        if (!layout.IsComplete(model)) return false;

        serverVersion = ParseVersion(File.ReadAllText(layout.Version));
        LogTool.Message($"You are running version {serverVersion}");
        return true;
    }

    private static void Start()
    {
        lock (lockObject)
        {
            // one bootstrap at a time; a second request while one runs is a no-op
            if (Interlocked.CompareExchange(ref bootstrapping, 1, 0) != 0) return;

            if (!onQuit.IsCancellationRequested) onQuit.Cancel();
            onQuit.Dispose();
            onQuit = new CancellationTokenSource();

            // Turn off client and server so they don't interrupt update
            JobClient.UpdateRunningState(false);
            ServerManager.UpdateRunningState(false);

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
        if (AICoreMod.Settings == null)
        {
            Volatile.Write(ref bootstrapping, 0);
            return;
        }

        _ = Task.Run(() => ManageBootstrapAsync(token), CancellationToken.None);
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
        try
        {
            await BootstrapCoreAsync(token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            LogTool.Warning("RWAI bootstrap was cancelled.");
            ServerManager.UpdateServerStatus(ServerManager.ServerStatus.Offline);
        }
        catch (Exception ex)
        {
            LogTool.Error($"RWAI bootstrap failed: {ex}");
            ServerManager.UpdateServerStatus(ServerManager.ServerStatus.Error);
        }
        finally
        {
            if (ServerManager.currentServerStatusEnum == ServerManager.ServerStatus.Busy)
                ServerManager.UpdateServerStatus(ServerManager.ServerStatus.Offline);
            Volatile.Write(ref bootstrapping, 0);
        }
    }

    private static async Task BootstrapCoreAsync(CancellationToken token)
    {
        // Check for updates and decide if an update should be applied
        var (update, version) = await CheckServerUpdateAsync(token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        if (!update && isConfigured == true)
        {
            ServerManager.UpdateRunningState(AICoreMod.Settings!.Enabled);
            await AICoreMod.Client.UpdateRunningStateAsync(AICoreMod.Settings!.Enabled).ConfigureAwait(false);
            return;
        }

        if (version == null) LogTool.Message("RWAI files haven't been found!");
        else LogTool.Message($"RWAI has found a new version: {version}");
        LogTool.Message("RWAI has begun bootstrapping!");

        var model = RuntimeCatalog.SelectModel(
            AICoreMod.Settings!.ActiveModelSize,
            RuntimeCatalog.UsesChineseDomains(UpdateLanguage.activeLanguage));

        PercentComplete = 0;
        ServerManager.UpdateServerStatus(ServerManager.ServerStatus.Busy);
        var tag = await installer.InstallAsync(layout!, model, percent =>
        {
            PercentComplete = percent;
            ServerManager.UpdateServerStatus(ServerManager.ServerStatus.Busy);
        }, token).ConfigureAwait(false);
        serverVersion = ParseVersion(tag);
        ServerManager.UpdateServerStatus(ServerManager.ServerStatus.Offline);
        LogTool.Message($"RWAI bootstrap complete: server {serverVersion}, model {model.FileName}");

        // Re-check the layout so a download that completed but left something missing still refuses to start.
        if (AICoreMod.Settings.Enabled && (isConfigured = CheckConfigured()) == true)
        {
            ServerManager.UpdateRunningState(AICoreMod.Settings.Enabled);
            await AICoreMod.Client.UpdateRunningStateAsync(AICoreMod.Settings.Enabled).ConfigureAwait(false);
        }
    }

    // compare github api against pinned "./.version"; the check itself is bounded so a hung
    // connection cannot hold up startup when the auto update check is on
    private static async Task<(bool shouldUpdate, SemanticVersion? version)> CheckServerUpdateAsync(CancellationToken token)
    {
        var versionPath = layout!.Version;
        if (!File.Exists(versionPath)) return (true, null);

        SemanticVersion? oldVersion = null;
        try
        {
            oldVersion = serverVersion ?? ParseVersion(await File.ReadAllTextAsync(versionPath, token).ConfigureAwait(false));

            using var bounded = CancellationTokenSource.CreateLinkedTokenSource(token);
            bounded.CancelAfter(updateCheckTimeout);
            var latest = await releases.GetLatestAsync(RuntimeCatalog.ServerRepo, bounded.Token).ConfigureAwait(false);
            SemanticVersion newVersion = ParseVersion(latest.TagName);
            return newVersion > oldVersion ? (true, newVersion) : (false, oldVersion);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            LogTool.Warning($"RWAI update check timed out after {updateCheckTimeout.TotalSeconds:0}s; keeping {oldVersion}.");
            return (false, oldVersion);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or IOException or ArgumentException)
        {
            LogTool.Error($"RWAI update check failed: {ex.Message}");
            return (false, oldVersion);
        }
    }
}
