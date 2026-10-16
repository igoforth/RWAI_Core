using System.Text;

namespace AICore.Tests;

// End-to-end regression of the bootstrap.py port: same release lookups, same file layout, same
// version pin, same model choice, driven through a fake HTTP server.
public class RuntimeInstallerTests : IDisposable
{
    private static readonly Uri LlamafileUrl = new("https://example.test/llamafile-0.8.13");
    private static readonly Uri ServerUrl = new("https://example.test/AIServer.pyz");

    private readonly string _root = Path.Combine(Path.GetTempPath(), "rwai-install-" + Guid.NewGuid().ToString("N"));
    private readonly byte[] _python = Encoding.ASCII.GetBytes("cosmopolitan python");
    private readonly byte[] _llamafile = Encoding.ASCII.GetBytes("llamafile binary");
    private readonly byte[] _server = Encoding.ASCII.GetBytes("AIServer.pyz zip");
    private readonly byte[] _model = [.. Enumerable.Range(0, 300_000).Select(i => (byte)(i % 199))];

    private FakeHttpHandler Routes(ModelSpec model) => new FakeHttpHandler()
        .Json(GitHubReleaseClient.LatestReleaseUrl(RuntimeCatalog.LlamafileRepo), $$"""
            { "tag_name": "0.8.13", "assets": [
              { "name": "llamafile-bench-0.8.13", "browser_download_url": "https://example.test/bench" },
              { "name": "{{RuntimeCatalog.Llamafile.FileName}}-0.8.13", "browser_download_url": "{{LlamafileUrl}}" } ] }
            """)
        .Json(GitHubReleaseClient.ReleasesUrl(RuntimeCatalog.ServerRepo), $$"""
            [ { "tag_name": "v0.9.0-alpha", "prerelease": true, "assets": [
                { "name": "bootstrap.py", "browser_download_url": "https://example.test/bootstrap.py" },
                { "name": "AIServer.pyz", "browser_download_url": "{{ServerUrl}}" } ] },
              { "tag_name": "v0.8.0", "assets": [
                { "name": "AIServer.pyz", "browser_download_url": "https://example.test/old.pyz" } ] } ]
            """)
        .Bytes(RuntimeCatalog.PythonUrl, _python)
        .Bytes(LlamafileUrl, _llamafile)
        .Bytes(ServerUrl, _server)
        .Bytes(model.Url, _model);

    [Fact]
    public async Task Installs_the_full_layout_and_pins_the_server_version()
    {
        // the fake payload stands in for a multi-gigabyte model, so the spec's expected size follows it
        var model = RuntimeCatalog.SelectModel(ModelSize.MINI, useChineseDomains: false) with { ExpectedBytes = _model.Length };
        var handler = Routes(model);
        using var http = handler.CreateClient();
        var layout = new RuntimeLayout(_root);
        var reported = new List<InstallProgress>();

        var tag = await new RuntimeInstaller(http).InstallAsync(layout, model, includePrereleases: true, reported.Add, CancellationToken.None);
        var percents = reported.Select(p => p.Percent).ToList();

        Assert.Equal("v0.9.0-alpha", tag);
        Assert.Equal(_python, await File.ReadAllBytesAsync(layout.Python));
        Assert.Equal(_llamafile, await File.ReadAllBytesAsync(layout.Llamafile));
        Assert.Equal(_server, await File.ReadAllBytesAsync(layout.Server));
        Assert.Equal(_model, await File.ReadAllBytesAsync(layout.ModelPath(model)));
        Assert.Equal("v0.9.0-alpha", await File.ReadAllTextAsync(layout.Version));
        Assert.Empty(Directory.GetFiles(_root, "*.part", SearchOption.AllDirectories));
        Assert.True(layout.IsComplete(model));

        Assert.Equal(100, percents[^1]);
        Assert.True(percents.Zip(percents.Skip(1)).All(pair => pair.Second >= pair.First), "percent must never decrease");
        Assert.Equal(_python.Length + _llamafile.Length + _server.Length + _model.Length, reported[^1].TotalBytes);

        // the record carries each file as its server sized it, with where it came from
        var installed = InstalledManifest.Load(layout.Installed);
        Assert.Equal(_python.Length, installed.Files[RuntimeCatalog.PythonFileName].Bytes);
        Assert.Equal(("0.8.13", _llamafile.Length), (installed.Files[RuntimeCatalog.Llamafile.FileName].Source, installed.Files[RuntimeCatalog.Llamafile.FileName].Bytes));
        Assert.Equal(("v0.9.0-alpha", _server.Length), (installed.Files["AIServer.pyz"].Source, installed.Files["AIServer.pyz"].Bytes));
        Assert.Equal((model.FileName, (long)_model.Length), (installed.Files[model.FileName].Source, installed.Files[model.FileName].Bytes));
        Assert.All(installed.Files.Values, file => Assert.Equal(DateTimeKind.Utc, file.InstalledAt.Kind));

        // two release lookups, four downloads, nothing else
        Assert.Equal(6, handler.Requests.Count);
        Assert.Equal(2, handler.Requests.Count(r => r.RequestUri!.Host == "api.github.com"));
    }

    [Fact]
    public async Task Downloaded_binaries_are_executable_on_unix()
    {
        if (OperatingSystem.IsWindows()) return;
        var model = RuntimeCatalog.Mini;
        using var http = Routes(model).CreateClient();
        var layout = new RuntimeLayout(_root);

        _ = await new RuntimeInstaller(http).InstallAsync(layout, model, includePrereleases: true, null, CancellationToken.None);

        foreach (var path in new[] { layout.Python, layout.Llamafile })
            Assert.True(File.GetUnixFileMode(path).HasFlag(UnixFileMode.UserExecute), path);
        Assert.False(File.GetUnixFileMode(layout.Server).HasFlag(UnixFileMode.UserExecute));
    }

    [Fact]
    public async Task Chinese_language_installs_the_modelscope_model()
    {
        var model = RuntimeCatalog.SelectModel(ModelSize.MEDIUM, useChineseDomains: true);
        var handler = Routes(model);
        using var http = handler.CreateClient();
        var layout = new RuntimeLayout(_root);

        _ = await new RuntimeInstaller(http).InstallAsync(layout, model, includePrereleases: true, null, CancellationToken.None);

        Assert.True(File.Exists(Path.Combine(layout.Models, "Qwen3.5-9B-Q4_K_M.gguf")));
        Assert.Contains(handler.Requests, r => r.RequestUri!.Host == "modelscope.cn");
        Assert.DoesNotContain(handler.Requests, r => r.RequestUri!.Host == "huggingface.co");
    }

    [Fact]
    public async Task Interrupted_model_download_resumes_on_the_next_install()
    {
        var model = RuntimeCatalog.Mini;
        var layout = new RuntimeLayout(_root);
        Directory.CreateDirectory(layout.Models);
        await File.WriteAllBytesAsync(layout.ModelPath(model) + ".part", _model[..100_000]);
        var handler = Routes(model);
        using var http = handler.CreateClient();

        _ = await new RuntimeInstaller(http).InstallAsync(layout, model, includePrereleases: true, null, CancellationToken.None);

        var modelRequest = Assert.Single(handler.Requests, r => r.RequestUri == model.Url);
        Assert.Equal(100_000, modelRequest.Headers.Range!.Ranges.Single().From);
        Assert.Equal(_model, await File.ReadAllBytesAsync(layout.ModelPath(model)));
    }

    [Fact]
    public async Task Missing_release_asset_fails_before_any_download()
    {
        var model = RuntimeCatalog.Mini;
        var handler = Routes(model)
            .Json(GitHubReleaseClient.ReleasesUrl(RuntimeCatalog.ServerRepo), """[ { "tag_name": "v0.9.0", "assets": [ { "name": "bootstrap.py", "browser_download_url": "https://example.test/b" } ] } ]""");
        using var http = handler.CreateClient();

        await Assert.ThrowsAsync<InvalidOperationException>(() => new RuntimeInstaller(http).InstallAsync(new RuntimeLayout(_root), model, includePrereleases: true, null, CancellationToken.None));

        Assert.False(File.Exists(Path.Combine(_root, "bin", RuntimeCatalog.PythonFileName)));
        Assert.All(handler.Requests, r => Assert.Equal("api.github.com", r.RequestUri!.Host));
    }

    [Fact]
    public async Task Cancellation_propagates_and_leaves_no_binaries_half_written()
    {
        var model = RuntimeCatalog.Mini;
        using var cts = new CancellationTokenSource();
        var handler = Routes(model).Route(LlamafileUrl, _ =>
        {
            cts.Cancel();
            return new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new ByteArrayContent(_llamafile) };
        });
        using var http = handler.CreateClient();
        var layout = new RuntimeLayout(_root);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new RuntimeInstaller(http).InstallAsync(layout, model, includePrereleases: true, null, cts.Token));

        Assert.True(File.Exists(layout.Python));
        Assert.False(File.Exists(layout.Llamafile));
        Assert.False(File.Exists(layout.Llamafile + ".part"));
        Assert.False(File.Exists(layout.Version));
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
        GC.SuppressFinalize(this);
    }

    [Fact]
    public async Task With_test_versions_off_the_newest_regular_release_is_installed()
    {
        var model = RuntimeCatalog.Mini;
        var handler = Routes(model).Bytes(new Uri("https://example.test/old.pyz"), Encoding.ASCII.GetBytes("older server"));
        using var http = handler.CreateClient();
        var layout = new RuntimeLayout(_root);

        var tag = await new RuntimeInstaller(http).InstallAsync(layout, model, includePrereleases: false, null, CancellationToken.None);

        Assert.Equal("v0.8.0", tag);
        Assert.Equal("v0.8.0", await File.ReadAllTextAsync(layout.Version));
        Assert.Equal("older server", await File.ReadAllTextAsync(layout.Server));
    }
}
