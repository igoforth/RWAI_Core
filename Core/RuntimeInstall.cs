using System.Text.Json;
using NuGet.Versioning;

namespace AICore;

// The RWAI runtime directory beside the game's Config folder (see RuntimeLayout for its contents):
// whether it is complete, whether GitHub has a newer server, and the RuntimeInstaller that fills it. The provider
// is asked for at each check (a func over the settings): a hosted provider needs the runtime files but no model.
// Test versions (GitHub prereleases) are taken only while the player asks for them (a func over the setting).
public sealed class RuntimeInstall(RuntimeLayout layout, HttpClient http, Func<ModelProvider>? provider = null, Func<bool>? includePrereleases = null) : IRuntimeInstall
{
    private static readonly SemanticVersion VersionFloor = SemanticVersion.Parse("0.1.0-alpha");
    private static readonly TimeSpan UpdateCheckTimeout = TimeSpan.FromSeconds(15);
    private static readonly HttpClient SharedHttp = CreateHttpClient();
    private readonly GitHubReleaseClient _releases = new(http);
    private readonly RuntimeInstaller _installer = new(http);
    private SemanticVersion? _serverVersion;

    public RuntimeInstall(RuntimeLayout layout, Func<ModelProvider>? provider = null, Func<bool>? includePrereleases = null)
        : this(layout, SharedHttp, provider, includePrereleases)
    {
    }

    private bool Hosted => provider?.Invoke() is { } chosen && chosen != ModelProvider.Local;

    private bool IncludePrereleases => includePrereleases?.Invoke() ?? false;

    // Whether the installed server is a test version, for the card's version line.
    public bool IsPrerelease => File.Exists(Layout.Version) && InstalledVersion.IsPrerelease;

    public RuntimeLayout Layout { get; } = layout;

    // The installed server's release tag, read from .version; a floor until the first install. The version type is
    // internal to this assembly, so the mod sees the text.
    public string ServerVersion => InstalledVersion.ToString();

    internal SemanticVersion InstalledVersion => _serverVersion ??= ReadVersion() ?? VersionFloor;

    public static HttpClient CreateHttpClient()
    {
        HttpClient client = new() { Timeout = Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(RuntimeCatalog.UserAgent);
        return client;
    }

    public bool IsComplete(ModelSize size)
    {
        if (Hosted) return HasRuntimeFiles;
        var model = SelectModel(size);
        if (size == ModelSize.CUSTOM) model = model with { Size = ModelSize.CUSTOM };
        return Layout.IsComplete(model);
    }

    // The python, llamafile, server archive and version pin: what every provider needs, model or not.
    public bool HasRuntimeFiles =>
        File.Exists(Layout.Python) && File.Exists(Layout.Llamafile) && File.Exists(Layout.Server) && File.Exists(Layout.Version);

    // Compares the server release the installer would choose (ServerReleases.Choose over the release list,
    // test versions only when asked for) against .version, so turning test versions off never offers a
    // downgrade. A missing pin counts as an update; a check that times out or fails keeps what is installed,
    // so a hung connection cannot hold up startup.
    public async Task<bool> UpdateAvailableAsync(CancellationToken token)
    {
        if (!File.Exists(Layout.Version)) return true;

        var installed = InstalledVersion;
        try
        {
            using var bounded = CancellationTokenSource.CreateLinkedTokenSource(token);
            bounded.CancelAfter(UpdateCheckTimeout);
            var releases = await _releases.GetReleasesAsync(RuntimeCatalog.ServerRepo, bounded.Token).ConfigureAwait(false);
            var chosen = ServerReleases.Choose(releases, IncludePrereleases);
            if (chosen is null)
            {
                LogTool.Warning("RWAI update check found no server release to install; keeping what is installed.");
                return false;
            }
            var latest = ParseVersion(chosen.TagName);
            if (latest > installed)
            {
                LogTool.Message($"RWAI has found a new version: {latest}");
                return true;
            }
            return false;
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            LogTool.Warning($"RWAI update check timed out after {UpdateCheckTimeout.TotalSeconds:0}s; keeping {installed}.");
            return false;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or IOException or ArgumentException)
        {
            LogTool.Error($"RWAI update check failed: {ex.Message}");
            return false;
        }
    }

    public async Task InstallAsync(ModelSize size, Action<int> onPercent, CancellationToken token)
    {
        var model = Hosted ? null : SelectModel(size);
        LogTool.Message("RWAI has begun bootstrapping!");
        var tag = await _installer.InstallAsync(Layout, model, IncludePrereleases, onPercent, token).ConfigureAwait(false);
        _serverVersion = ParseVersion(tag);
        LogTool.Message($"RWAI bootstrap complete: server {_serverVersion}, model {model?.FileName ?? "none (hosted provider)"}");
    }

    public void Delete()
    {
        _serverVersion = null;
        try
        {
            if (Directory.Exists(Layout.Root)) Directory.Delete(Layout.Root, recursive: true);
        }
        catch (IOException ex)
        {
            LogTool.Error($"Failed to delete runtime folder: {ex.Message}");
        }
        _ = Directory.CreateDirectory(Layout.Root);
    }

    internal static SemanticVersion ParseVersion(string version)
    {
        version = version.Trim();
        // Release tags carry a "v" prefix
        if (version.StartsWith('v')) version = version[1..];
        return SemanticVersion.Parse(version);
    }

    private static ModelSpec SelectModel(ModelSize size) =>
        RuntimeCatalog.SelectModel(size, RuntimeCatalog.UsesChineseDomains(UpdateLanguage.ActiveLanguage));

    private SemanticVersion? ReadVersion()
    {
        try
        {
            if (!File.Exists(Layout.Version)) return null;
            var version = ParseVersion(File.ReadAllText(Layout.Version));
            LogTool.Message($"You are running version {version}");
            return version;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException)
        {
            LogTool.Warning($"Could not read the installed server version: {ex.Message}");
            return null;
        }
    }
}
