using System.Text;

namespace AICore.Tests;

// The installer end to end: the pinned llamafile, the model, the record of both, driven through a fake HTTP server.
public class RuntimeInstallerTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "rwai-install-" + Guid.NewGuid().ToString("N"));
    private readonly byte[] _llamafile = Encoding.ASCII.GetBytes("llamafile binary");
    private readonly byte[] _model = [.. Enumerable.Range(0, 300_000).Select(i => (byte)(i % 199))];

    private FakeHttpHandler Routes(ModelSpec model) => new FakeHttpHandler()
        .Bytes(RuntimeCatalog.Llamafile.Url, _llamafile)
        .Bytes(model.Url, _model);

    [Fact]
    public async Task Installs_llamafile_and_the_model_and_records_both()
    {
        // the fake payload stands in for a multi-gigabyte model, so the spec's expected size follows it
        var model = RuntimeCatalog.SelectModel(ModelSize.MINI, useChineseDomains: false) with { ExpectedBytes = _model.Length };
        var handler = Routes(model);
        using var http = handler.CreateClient();
        var layout = new RuntimeLayout(_root);
        var reported = new List<InstallProgress>();

        await new RuntimeInstaller(http).InstallAsync(layout, model, reported.Add, CancellationToken.None);
        var percents = reported.Select(p => p.Percent).ToList();

        Assert.Equal(_llamafile, await File.ReadAllBytesAsync(layout.Llamafile));
        Assert.Equal(_model, await File.ReadAllBytesAsync(layout.ModelPath(model)));
        Assert.Empty(Directory.GetFiles(_root, "*.part", SearchOption.AllDirectories));
        Assert.True(layout.IsComplete(model));

        Assert.Equal(100, percents[^1]);
        Assert.True(percents.Zip(percents.Skip(1)).All(pair => pair.Second >= pair.First), "percent must never decrease");
        Assert.Equal(_llamafile.Length + _model.Length, reported[^1].TotalBytes);

        // the record carries each file as its server sized it, with where it came from
        var installed = InstalledManifest.Load(layout.Installed);
        Assert.Equal((RuntimeCatalog.LlamafileRelease, _llamafile.Length), (installed.Files[RuntimeCatalog.Llamafile.FileName].Source, installed.Files[RuntimeCatalog.Llamafile.FileName].Bytes));
        Assert.Equal((model.FileName, (long)_model.Length), (installed.Files[model.FileName].Source, installed.Files[model.FileName].Bytes));
        Assert.All(installed.Files.Values, file => Assert.Equal(DateTimeKind.Utc, file.InstalledAt.Kind));

        // two downloads from the pinned addresses, nothing else
        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal(RuntimeCatalog.Llamafile.Url, handler.Requests[0].RequestUri);
    }

    [Fact]
    public async Task Llamafile_already_at_the_pinned_release_is_not_downloaded_again()
    {
        var model = RuntimeCatalog.Mini;
        var layout = new RuntimeLayout(_root);
        Directory.CreateDirectory(layout.Bin);
        await File.WriteAllBytesAsync(layout.Llamafile, _llamafile);
        var installed = InstalledManifest.Load(layout.Installed);
        installed.Record(layout.Llamafile, _llamafile.Length, RuntimeCatalog.LlamafileRelease, DateTime.UtcNow);
        installed.Save(layout.Installed);
        var handler = Routes(model);
        using var http = handler.CreateClient();

        await new RuntimeInstaller(http).InstallAsync(layout, model, null, CancellationToken.None);

        Assert.Equal([model.Url], handler.Requests.Select(r => r.RequestUri));
    }

    [Fact]
    public async Task Llamafile_from_another_release_is_replaced()
    {
        var model = RuntimeCatalog.Mini;
        var layout = new RuntimeLayout(_root);
        Directory.CreateDirectory(layout.Bin);
        await File.WriteAllBytesAsync(layout.Llamafile, Encoding.ASCII.GetBytes("older llamafile"));
        var installed = InstalledManifest.Load(layout.Installed);
        installed.Record(layout.Llamafile, 15, "0.9.3", DateTime.UtcNow);
        installed.Save(layout.Installed);
        var handler = Routes(model);
        using var http = handler.CreateClient();

        await new RuntimeInstaller(http).InstallAsync(layout, model, null, CancellationToken.None);

        Assert.Equal(_llamafile, await File.ReadAllBytesAsync(layout.Llamafile));
        Assert.Equal(RuntimeCatalog.LlamafileRelease, InstalledManifest.Load(layout.Installed).SourceOf(layout.Llamafile));
    }

    [Fact]
    public async Task Downloaded_llamafile_is_executable_on_unix()
    {
        if (OperatingSystem.IsWindows()) return;
        var model = RuntimeCatalog.Mini;
        using var http = Routes(model).CreateClient();
        var layout = new RuntimeLayout(_root);

        await new RuntimeInstaller(http).InstallAsync(layout, model, null, CancellationToken.None);

        Assert.True(File.GetUnixFileMode(layout.Llamafile).HasFlag(UnixFileMode.UserExecute), layout.Llamafile);
    }

    [Fact]
    public async Task Chinese_language_installs_the_modelscope_model()
    {
        var model = RuntimeCatalog.SelectModel(ModelSize.MEDIUM, useChineseDomains: true);
        var handler = Routes(model);
        using var http = handler.CreateClient();
        var layout = new RuntimeLayout(_root);

        await new RuntimeInstaller(http).InstallAsync(layout, model, null, CancellationToken.None);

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

        await new RuntimeInstaller(http).InstallAsync(layout, model, null, CancellationToken.None);

        var modelRequest = Assert.Single(handler.Requests, r => r.RequestUri == model.Url);
        Assert.Equal(100_000, modelRequest.Headers.Range!.Ranges.Single().From);
        Assert.Equal(_model, await File.ReadAllBytesAsync(layout.ModelPath(model)));
    }

    [Fact]
    public async Task A_hosted_provider_installs_llamafile_only_when_asked_without_a_model()
    {
        var handler = Routes(RuntimeCatalog.Mini);
        using var http = handler.CreateClient();
        var layout = new RuntimeLayout(_root);

        await new RuntimeInstaller(http).InstallAsync(layout, null, null, CancellationToken.None);

        Assert.Equal([RuntimeCatalog.Llamafile.Url], handler.Requests.Select(r => r.RequestUri));
        Assert.True(layout.HasRuntimeFiles);
    }

    [Fact]
    public async Task Cancellation_propagates_and_leaves_no_binaries_half_written()
    {
        var model = RuntimeCatalog.Mini;
        using var cts = new CancellationTokenSource();
        var handler = Routes(model).Route(RuntimeCatalog.Llamafile.Url, _ =>
        {
            cts.Cancel();
            return new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new ByteArrayContent(_llamafile) };
        });
        using var http = handler.CreateClient();
        var layout = new RuntimeLayout(_root);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new RuntimeInstaller(http).InstallAsync(layout, model, null, cts.Token));

        Assert.False(File.Exists(layout.Llamafile));
        Assert.False(File.Exists(layout.Llamafile + ".part"));
        Assert.False(File.Exists(layout.ModelPath(model)));
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
        GC.SuppressFinalize(this);
    }
}
