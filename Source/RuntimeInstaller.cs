using System.Diagnostics;
using System.Net.Http;

namespace AICore;

// Paths inside the RWAI runtime directory:
//   bin/python, bin/llamafile, models/<model>.gguf, AIServer.pyz, .version
public sealed class RuntimeLayout(string root)
{
    public string Root { get; } = Path.GetFullPath(root);
    public string Bin => Path.Combine(Root, "bin");
    public string Models => Path.Combine(Root, "models");
    public string Python => Path.Combine(Bin, RuntimeCatalog.PythonFileName);
    public string Llamafile => Path.Combine(Bin, RuntimeCatalog.Llamafile.FileName);
    public string Server => Path.Combine(Root, RuntimeCatalog.Server.FileName);
    public string Version => Path.Combine(Root, RuntimeCatalog.VersionFileName);
    public string ModelPath(ModelSpec model) => Path.Combine(Models, model.FileName);

    // True when every runtime file is present and the model for this tier is there at a plausible size.
    // CUSTOM accepts any .gguf the player dropped into models/. Partial downloads are ".part" files and
    // never match, so the size floor only guards against truncated files from older installers.
    public bool IsComplete(ModelSpec model)
    {
        ArgumentNullException.ThrowIfNull(model);
        if (!Directory.Exists(Bin) || !Directory.Exists(Models)) return false;
        if (!File.Exists(Python) || !File.Exists(Llamafile) || !File.Exists(Server) || !File.Exists(Version)) return false;

        if (model.Size == AICoreSettings.ModelSize.CUSTOM)
            return Directory.EnumerateFiles(Models, "*.gguf").Any();

        var modelFile = new FileInfo(ModelPath(model));
        return modelFile.Exists && modelFile.Length >= model.ExpectedBytes * 9 / 10;
    }
}

// Downloads a complete runtime: the cosmopolitan python that hosts the server, the latest llamafile
// and AIServer releases, the server version pin, and the chosen model. Returns the server release tag.
public sealed class RuntimeInstaller(HttpClient http)
{
    private readonly GitHubReleaseClient _releases = new(http);
    private readonly HttpDownloader _downloader = new(http);

    public async Task<string> InstallAsync(RuntimeLayout layout, ModelSpec model, Action<int>? onPercent, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentNullException.ThrowIfNull(model);

        _ = Directory.CreateDirectory(layout.Bin);
        _ = Directory.CreateDirectory(layout.Models);

        var llamafile = await _releases.GetLatestAsync(RuntimeCatalog.Llamafile.Repo, token).ConfigureAwait(false);
        var server = await _releases.GetLatestAsync(RuntimeCatalog.Server.Repo, token).ConfigureAwait(false);
        var llamafileUrl = llamafile.ResolveAsset(RuntimeCatalog.Llamafile.NamePattern);
        var serverUrl = server.ResolveAsset(RuntimeCatalog.Server.NamePattern);

        var progress = new DownloadProgress(
            [RuntimeCatalog.PythonExpectedBytes, RuntimeCatalog.Llamafile.ExpectedBytes, RuntimeCatalog.Server.ExpectedBytes, model.ExpectedBytes],
            onPercent ?? (_ => { }));

        await _downloader.DownloadFileAsync(RuntimeCatalog.PythonUrl, layout.Python, progress: progress, progressItem: 0, token: token).ConfigureAwait(false);
        EnsureExecutable(layout.Python);

        await _downloader.DownloadFileAsync(llamafileUrl, layout.Llamafile, progress: progress, progressItem: 1, token: token).ConfigureAwait(false);
        EnsureExecutable(layout.Llamafile);

        await _downloader.DownloadFileAsync(serverUrl, layout.Server, progress: progress, progressItem: 2, token: token).ConfigureAwait(false);
        await File.WriteAllTextAsync(layout.Version, server.TagName, token).ConfigureAwait(false);

        // Models are gigabytes; keep the partial file so an interrupted download continues next time.
        await _downloader.DownloadFileAsync(model.Url, layout.ModelPath(model), resume: true, progress: progress, progressItem: 3, token: token).ConfigureAwait(false);

        return server.TagName;
    }

    // Unix: mode 755. Windows: drop the Mark of the Web and lower the integrity level, both of which
    // make downloaded executables unreliable to launch.
    public static void EnsureExecutable(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            var zoneIdentifier = path + ":Zone.Identifier";
            if (File.Exists(zoneIdentifier)) File.Delete(zoneIdentifier);
            RunQuietly("icacls", $"\"{path}\" /setintegritylevel Medium");
            return;
        }

        File.SetUnixFileMode(path,
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
            UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
            UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
    }

    private static void RunQuietly(string fileName, string arguments)
    {
        using var process = Process.Start(new ProcessStartInfo
        {
            FileName = fileName,
            Arguments = arguments,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        });
        process?.WaitForExit();
    }
}
