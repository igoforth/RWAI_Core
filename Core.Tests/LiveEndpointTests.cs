namespace AICore.Tests;

// Talks to the real GitHub API and cosmo.zip. Runs only when RWAI_NETWORK_TESTS is set, so the
// default suite stays offline; run it before a release to confirm the catalog still matches reality.
public class LiveEndpointTests
{
    private static bool Enabled => Environment.GetEnvironmentVariable("RWAI_NETWORK_TESTS") is not null;

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(RuntimeCatalog.UserAgent);
        return client;
    }

    [Fact]
    public async Task Latest_releases_expose_the_expected_assets()
    {
        if (!Enabled) return;
        using var http = CreateClient();
        var releases = new GitHubReleaseClient(http);

        var llamafile = await releases.GetLatestAsync(RuntimeCatalog.LlamafileRepo, CancellationToken.None);
        var server = ServerReleases.Choose(await releases.GetReleasesAsync(RuntimeCatalog.ServerRepo, CancellationToken.None), includePrereleases: true)!;

        var llamafileUrl = llamafile.ResolveAsset(RuntimeCatalog.Llamafile.NamePattern);
        var serverUrl = server.ResolveAsset(RuntimeCatalog.Server.NamePattern);
        Assert.EndsWith(RuntimeCatalog.Llamafile.FileName.Replace(".exe", "", StringComparison.Ordinal) + "-" + llamafile.TagName, llamafileUrl.AbsolutePath, StringComparison.Ordinal);
        Assert.EndsWith("/AIServer.pyz", serverUrl.AbsolutePath, StringComparison.Ordinal);
        Assert.NotNull(RuntimeInstall.ParseVersion(server.TagName));
    }

    [Fact]
    public async Task Cosmopolitan_python_downloads_and_is_executable()
    {
        if (!Enabled) return;
        using var http = CreateClient();
        var dir = Path.Combine(Path.GetTempPath(), "rwai-live-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, RuntimeCatalog.PythonFileName);
            var seen = new List<int>();
            await new HttpDownloader(http).DownloadFileAsync(RuntimeCatalog.PythonUrl, path, progress: new DownloadProgress([RuntimeCatalog.PythonExpectedBytes], p => seen.Add(p.Percent)), token: CancellationToken.None);
            RuntimeInstaller.EnsureExecutable(path);

            Assert.True(new FileInfo(path).Length > 1_000_000);
            Assert.Equal(100, seen[^1]);
            if (!OperatingSystem.IsWindows())
                Assert.True(File.GetUnixFileMode(path).HasFlag(UnixFileMode.UserExecute));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
