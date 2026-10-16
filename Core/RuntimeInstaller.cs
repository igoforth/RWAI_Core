using System.Diagnostics;
using System.Net.Http;

namespace AICore;

// Downloads a complete runtime: the cosmopolitan python that hosts the server, the latest llamafile
// and AIServer releases, the server version pin, and the chosen model (none for a hosted provider),
// recording each finished file's size and source in installed.json as it goes. Returns the server release tag.
public sealed class RuntimeInstaller(HttpClient http)
{
    private readonly GitHubReleaseClient _releases = new(http);
    private readonly HttpDownloader _downloader = new(http);

    public async Task<string> InstallAsync(RuntimeLayout layout, ModelSpec? model, bool includePrereleases, Action<InstallProgress>? onProgress, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(layout);
        var installed = InstalledManifest.Load(layout.Installed);

        _ = Directory.CreateDirectory(layout.Bin);
        _ = Directory.CreateDirectory(layout.Models);

        var llamafile = await _releases.GetLatestAsync(RuntimeCatalog.Llamafile.Repo, token).ConfigureAwait(false);
        var server = ServerReleases.Choose(await _releases.GetReleasesAsync(RuntimeCatalog.Server.Repo, token).ConfigureAwait(false), includePrereleases)
            ?? throw new InvalidOperationException($"{RuntimeCatalog.Server.Repo} has no server release to install" + (includePrereleases ? "" : " (test versions are off)"));
        var llamafileUrl = llamafile.ResolveAsset(RuntimeCatalog.Llamafile.NamePattern);
        var serverUrl = server.ResolveAsset(RuntimeCatalog.Server.NamePattern);

        List<long> sizes = [RuntimeCatalog.PythonExpectedBytes, RuntimeCatalog.Llamafile.ExpectedBytes, RuntimeCatalog.Server.ExpectedBytes];
        if (model is not null) sizes.Add(model.ExpectedBytes);
        var progress = new DownloadProgress(sizes, onProgress ?? (_ => { }));

        var pythonBytes = await _downloader.DownloadFileAsync(RuntimeCatalog.PythonUrl, layout.Python, progress: progress, progressItem: 0, token: token).ConfigureAwait(false);
        EnsureExecutable(layout.Python);
        Record(installed, layout, layout.Python, pythonBytes, RuntimeCatalog.PythonUrl.AbsoluteUri);

        var llamafileBytes = await _downloader.DownloadFileAsync(llamafileUrl, layout.Llamafile, progress: progress, progressItem: 1, token: token).ConfigureAwait(false);
        EnsureExecutable(layout.Llamafile);
        Record(installed, layout, layout.Llamafile, llamafileBytes, llamafile.TagName);

        var serverBytes = await _downloader.DownloadFileAsync(serverUrl, layout.Server, progress: progress, progressItem: 2, token: token).ConfigureAwait(false);
        await File.WriteAllTextAsync(layout.Version, server.TagName, token).ConfigureAwait(false);
        Record(installed, layout, layout.Server, serverBytes, server.TagName);

        // Models are gigabytes; keep the partial file so an interrupted download continues next time.
        if (model is not null)
        {
            var modelBytes = await _downloader.DownloadFileAsync(model.Url, layout.ModelPath(model), resume: true, progress: progress, progressItem: 3, token: token).ConfigureAwait(false);
            Record(installed, layout, layout.ModelPath(model), modelBytes, model.FileName);
        }

        return server.TagName;
    }

    private static void Record(InstalledManifest installed, RuntimeLayout layout, string path, long bytes, string source)
    {
        installed.Record(path, bytes, source, DateTime.UtcNow);
        installed.Save(layout.Installed);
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
            RedirectStandardError = true,
        });
        process?.WaitForExit();
    }
}
