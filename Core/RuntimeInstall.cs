using System.Net.Http;

namespace AICore;

// The RWAI runtime directory beside the game's Config folder (see RuntimeLayout for its contents): whether it is
// complete, and the RuntimeInstaller that fills it. The provider is asked for at each check (a func over the
// settings): a hosted provider needs no file at all.
public sealed class RuntimeInstall(RuntimeLayout layout, HttpClient http, Func<ModelProvider>? provider = null) : IRuntimeInstall
{
    private static readonly HttpClient SharedHttp = CreateHttpClient();
    private readonly RuntimeInstaller _installer = new(http);

    public RuntimeInstall(RuntimeLayout layout, Func<ModelProvider>? provider = null)
        : this(layout, SharedHttp, provider)
    {
    }

    private bool Hosted => provider?.Invoke() is { } chosen && chosen != ModelProvider.Local;

    public RuntimeLayout Layout { get; } = layout;

    // The installed llamafile's release tag as installed.json records it; empty before the first install.
    public string LlamafileVersion => InstalledManifest.Load(Layout.Installed).SourceOf(Layout.Llamafile) ?? "";

    public static HttpClient CreateHttpClient()
    {
        HttpClient client = new() { Timeout = Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(RuntimeCatalog.UserAgent);
        return client;
    }

    // A hosted provider is always complete; the local model needs llamafile at the pinned release and the tier's model.
    public bool IsComplete(ModelSize size)
    {
        if (Hosted) return true;
        var model = SelectModel(size);
        if (size == ModelSize.CUSTOM) model = model with { Size = ModelSize.CUSTOM };
        return Layout.IsComplete(model) && string.Equals(LlamafileVersion, RuntimeCatalog.Llamafile.Tag, StringComparison.Ordinal);
    }

    public async Task InstallAsync(ModelSize size, Action<InstallProgress> onProgress, CancellationToken token)
    {
        if (Hosted) return;
        var model = SelectModel(size);
        LogTool.Message("RWAI has begun downloading its files.");
        await _installer.InstallAsync(Layout, model, onProgress, token).ConfigureAwait(false);
        LogTool.Message($"RWAI download complete: llamafile {LlamafileVersion}, model {model.FileName}");
    }

    // Removes the downloaded files (llamafile, the models, the scratch folder and the record of them); the ledgers,
    // the logs and the providers' records stay.
    public void Delete()
    {
        try
        {
            if (Directory.Exists(Layout.Bin)) Directory.Delete(Layout.Bin, recursive: true);
            if (Directory.Exists(Layout.Models)) Directory.Delete(Layout.Models, recursive: true);
            if (Directory.Exists(Layout.Tmp)) Directory.Delete(Layout.Tmp, recursive: true);
            if (File.Exists(Layout.Installed)) File.Delete(Layout.Installed);
        }
        catch (IOException ex)
        {
            LogTool.Error($"Failed to delete the runtime files: {ex.Message}");
        }
        _ = Directory.CreateDirectory(Layout.Root);
    }

    private static ModelSpec SelectModel(ModelSize size) =>
        RuntimeCatalog.SelectModel(size, RuntimeCatalog.UsesChineseDomains(UpdateLanguage.ActiveLanguage));
}
