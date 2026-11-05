namespace AICore.Tests;

public class RuntimeInstallTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "rwai-install-" + Guid.NewGuid().ToString("N"));

    private RuntimeLayout WriteLocalInstall(string llamafileTag = RuntimeCatalog.LlamafileRelease)
    {
        var layout = new RuntimeLayout(_root);
        Directory.CreateDirectory(layout.Bin);
        Directory.CreateDirectory(layout.Models);
        File.WriteAllText(layout.Llamafile, "llamafile");
        File.WriteAllText(layout.ModelPath(RuntimeCatalog.Mini), "weights");
        var installed = InstalledManifest.Load(layout.Installed);
        installed.Record(layout.Llamafile, 9, llamafileTag, DateTime.UtcNow);
        installed.Record(layout.ModelPath(RuntimeCatalog.Mini), 7, RuntimeCatalog.Mini.FileName, DateTime.UtcNow);
        installed.Save(layout.Installed);
        return layout;
    }

    [Fact]
    public void LlamafileVersion_is_empty_before_install_and_the_recorded_tag_after()
    {
        var layout = new RuntimeLayout(_root);
        Directory.CreateDirectory(_root);
        Assert.Equal("", new RuntimeInstall(layout).LlamafileVersion);

        WriteLocalInstall();
        Assert.Equal(RuntimeCatalog.LlamafileRelease, new RuntimeInstall(layout).LlamafileVersion);
    }

    [Fact]
    public void A_local_install_is_complete_only_at_the_pinned_llamafile_release()
    {
        var layout = WriteLocalInstall();
        Assert.True(new RuntimeInstall(layout).IsComplete(ModelSize.MINI));
        Assert.False(new RuntimeInstall(layout).IsComplete(ModelSize.SMALL));

        WriteLocalInstall(llamafileTag: "0.9.3");
        Assert.False(new RuntimeInstall(layout).IsComplete(ModelSize.MINI));
    }

    [Fact]
    public void A_hosted_provider_is_complete_with_nothing_on_disk()
    {
        var layout = new RuntimeLayout(_root);
        var provider = ModelProvider.ChatGpt;
        var install = new RuntimeInstall(layout, () => provider);
        Assert.True(install.IsComplete(ModelSize.MINI));
        provider = ModelProvider.CustomServer;
        Assert.True(install.IsComplete(ModelSize.MINI));
        provider = ModelProvider.Local;
        Assert.False(install.IsComplete(ModelSize.MINI));
    }

    [Fact]
    public async Task Installing_for_a_hosted_provider_downloads_nothing()
    {
        var handler = new FakeHttpHandler();
        using var http = handler.CreateClient();
        var install = new RuntimeInstall(new RuntimeLayout(_root), http, () => ModelProvider.ClaudeCode);

        await install.InstallAsync(ModelSize.MINI, _ => { }, CancellationToken.None);

        Assert.Empty(handler.Requests);
        Assert.False(Directory.Exists(_root));
    }

    [Fact]
    public void Delete_removes_the_downloaded_files_and_keeps_the_ledgers_and_provider_records()
    {
        var layout = WriteLocalInstall();
        Directory.CreateDirectory(layout.Ledgers);
        Directory.CreateDirectory(layout.Providers);
        File.WriteAllText(Path.Combine(layout.Ledgers, "world.db"), "ledger");
        File.WriteAllText(Path.Combine(layout.Providers, "custom.json"), "{}");
        var install = new RuntimeInstall(layout);

        install.Delete();

        Assert.True(Directory.Exists(_root));
        Assert.False(Directory.Exists(layout.Bin));
        Assert.False(Directory.Exists(layout.Models));
        Assert.False(File.Exists(layout.Installed));
        Assert.True(File.Exists(Path.Combine(layout.Ledgers, "world.db")));
        Assert.True(File.Exists(Path.Combine(layout.Providers, "custom.json")));
        Assert.Equal("", install.LlamafileVersion);
        Assert.False(install.IsComplete(ModelSize.MINI));
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
        GC.SuppressFinalize(this);
    }
}
