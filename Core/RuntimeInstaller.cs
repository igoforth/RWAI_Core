using System.Diagnostics;
using System.Net.Http;

namespace AICore;

// Downloads a complete runtime: the llamafile release the catalog pins and the chosen model (none for a hosted
// provider), recording each finished file's size and source in installed.json as it goes. A llamafile already on
// disk at the pinned release is kept.
public sealed class RuntimeInstaller(HttpClient http)
{
    private readonly HttpDownloader _downloader = new(http);

    public async Task InstallAsync(RuntimeLayout layout, ModelSpec? model, Action<InstallProgress>? onProgress, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(layout);
        var installed = InstalledManifest.Load(layout.Installed);

        _ = Directory.CreateDirectory(layout.Bin);
        _ = Directory.CreateDirectory(layout.Models);

        var llamafile = RuntimeCatalog.Llamafile;
        List<long> sizes = [llamafile.ExpectedBytes];
        if (model is not null) sizes.Add(model.ExpectedBytes);
        var progress = new DownloadProgress(sizes, onProgress ?? (_ => { }));

        if (installed.Verifies(layout.Llamafile) && string.Equals(installed.SourceOf(layout.Llamafile), llamafile.Tag, StringComparison.Ordinal))
        {
            progress.SetItemSize(0, new FileInfo(layout.Llamafile).Length);
            progress.Complete(0);
        }
        else
        {
            var llamafileBytes = await _downloader.DownloadFileAsync(llamafile.Url, layout.Llamafile, progress: progress, progressItem: 0, token: token).ConfigureAwait(false);
            EnsureExecutable(layout.Llamafile);
            Record(installed, layout, layout.Llamafile, llamafileBytes, llamafile.Tag);
        }

        // Models are gigabytes; keep the partial file so an interrupted download continues next time.
        if (model is not null)
        {
            var modelBytes = await _downloader.DownloadFileAsync(model.Url, layout.ModelPath(model), resume: true, progress: progress, progressItem: 1, token: token).ConfigureAwait(false);
            Record(installed, layout, layout.ModelPath(model), modelBytes, model.FileName);
        }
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
