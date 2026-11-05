namespace AICore.Tests;

public class RuntimeLayoutTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "rwai-layout-" + Guid.NewGuid().ToString("N"));
    private readonly RuntimeLayout _layout;

    public RuntimeLayoutTests() => _layout = new RuntimeLayout(_root);

    private void WriteRuntimeFiles()
    {
        Directory.CreateDirectory(_layout.Bin);
        Directory.CreateDirectory(_layout.Models);
        File.WriteAllText(_layout.Llamafile, "x");
    }

    private void WriteModel(ModelSpec model, long bytes = 4096)
    {
        using var file = File.Create(_layout.ModelPath(model));
        file.SetLength(bytes);
    }

    // The record the installer would have left, naming each file at the size it has on disk.
    private void RecordAsInstalled(params string[] paths)
    {
        var installed = InstalledManifest.Load(_layout.Installed);
        foreach (var path in paths)
            installed.Record(path, new FileInfo(path).Length, "test", DateTime.UtcNow);
        installed.Save(_layout.Installed);
    }

    [Fact]
    public void Empty_directory_is_incomplete()
    {
        Assert.False(_layout.IsComplete(RuntimeCatalog.Mini));
        Assert.False(_layout.HasRuntimeFiles);
    }

    [Fact]
    public void Llamafile_without_a_model_is_incomplete()
    {
        WriteRuntimeFiles();
        Assert.True(_layout.HasRuntimeFiles);
        Assert.False(_layout.IsComplete(RuntimeCatalog.Mini));
    }

    [Fact]
    public void Each_tier_needs_its_own_model_file()
    {
        WriteRuntimeFiles();
        WriteModel(RuntimeCatalog.Mini);
        Assert.True(_layout.IsComplete(RuntimeCatalog.Mini));
        Assert.False(_layout.IsComplete(RuntimeCatalog.Medium));
        Assert.False(_layout.IsComplete(RuntimeCatalog.Small));
        Assert.False(_layout.IsComplete(RuntimeCatalog.Large));
    }

    [Fact]
    public void A_file_at_its_recorded_size_is_complete_and_the_catalog_estimate_plays_no_part()
    {
        WriteRuntimeFiles();
        WriteModel(RuntimeCatalog.Mini, bytes: 4096);
        RecordAsInstalled(_layout.Llamafile, _layout.ModelPath(RuntimeCatalog.Mini));

        Assert.True(_layout.IsComplete(RuntimeCatalog.Mini));
        Assert.True(_layout.HasRuntimeFiles);
    }

    [Fact]
    public void A_file_whose_size_differs_from_the_record_is_incomplete()
    {
        WriteRuntimeFiles();
        WriteModel(RuntimeCatalog.Mini, bytes: 4096);
        RecordAsInstalled(_layout.Llamafile, _layout.ModelPath(RuntimeCatalog.Mini));

        File.WriteAllText(_layout.ModelPath(RuntimeCatalog.Mini), "truncated");
        Assert.False(_layout.IsComplete(RuntimeCatalog.Mini));

        WriteModel(RuntimeCatalog.Mini, bytes: 4096);
        Assert.True(_layout.IsComplete(RuntimeCatalog.Mini));
        File.WriteAllText(_layout.Llamafile, "xx");
        Assert.False(_layout.HasRuntimeFiles);
        Assert.False(_layout.IsComplete(RuntimeCatalog.Mini));
    }

    [Fact]
    public void A_file_the_record_does_not_name_counts_when_present_and_not_empty()
    {
        WriteRuntimeFiles();
        WriteModel(RuntimeCatalog.Mini, bytes: 1);
        RecordAsInstalled(_layout.Llamafile);

        Assert.True(_layout.IsComplete(RuntimeCatalog.Mini));

        WriteModel(RuntimeCatalog.Mini, bytes: 0);
        Assert.False(_layout.IsComplete(RuntimeCatalog.Mini));
    }

    [Fact]
    public void A_partial_download_never_counts()
    {
        WriteRuntimeFiles();
        File.WriteAllText(_layout.ModelPath(RuntimeCatalog.Mini) + ".part", "partial");
        Assert.False(_layout.IsComplete(RuntimeCatalog.Mini));
    }

    [Fact]
    public void Custom_tier_accepts_any_non_empty_gguf()
    {
        WriteRuntimeFiles();
        var custom = RuntimeCatalog.Mini with { Size = ModelSize.CUSTOM };
        Assert.False(_layout.IsComplete(custom));

        File.WriteAllText(Path.Combine(_layout.Models, "empty.gguf"), "");
        Assert.False(_layout.IsComplete(custom));
        File.WriteAllText(Path.Combine(_layout.Models, "my-own-model.gguf"), "weights");
        Assert.True(_layout.IsComplete(custom));
    }

    [Fact]
    public void Missing_llamafile_is_incomplete()
    {
        WriteRuntimeFiles();
        WriteModel(RuntimeCatalog.Mini);
        File.Delete(_layout.Llamafile);
        Assert.False(_layout.IsComplete(RuntimeCatalog.Mini));
    }

    [Fact]
    public void Superseded_files_of_an_earlier_layout_are_removed_and_everything_else_kept()
    {
        WriteRuntimeFiles();
        WriteModel(RuntimeCatalog.Mini);
        Directory.CreateDirectory(_layout.Ledgers);
        File.WriteAllText(Path.Combine(_layout.Ledgers, "world.db"), "ledger");
        File.WriteAllText(Path.Combine(_layout.Bin, "python"), "cosmopolitan python");
        File.WriteAllText(Path.Combine(_root, "AIServer.pyz"), "zip");
        File.WriteAllText(Path.Combine(_root, ".version"), "v0.9.0");
        Directory.CreateDirectory(Path.Combine(_root, "python-123456", "lib"));
        File.WriteAllText(Path.Combine(_root, "python-123456", "lib", "x.pyc"), "x");
        var installed = InstalledManifest.Load(_layout.Installed);
        installed.Record(Path.Combine(_layout.Bin, "python"), 19, "https://cosmo.zip", DateTime.UtcNow);
        installed.Record(Path.Combine(_root, "AIServer.pyz"), 3, "v0.9.0", DateTime.UtcNow);
        installed.Record(_layout.Llamafile, 1, "0.10.6", DateTime.UtcNow);
        installed.Save(_layout.Installed);

        _layout.RemoveSuperseded();

        Assert.False(File.Exists(Path.Combine(_layout.Bin, "python")));
        Assert.False(File.Exists(Path.Combine(_root, "AIServer.pyz")));
        Assert.False(File.Exists(Path.Combine(_root, ".version")));
        Assert.False(Directory.Exists(Path.Combine(_root, "python-123456")));
        Assert.True(File.Exists(_layout.Llamafile));
        Assert.True(File.Exists(_layout.ModelPath(RuntimeCatalog.Mini)));
        Assert.True(File.Exists(Path.Combine(_layout.Ledgers, "world.db")));
        var after = InstalledManifest.Load(_layout.Installed);
        Assert.Equal(["llamafile", OperatingSystem.IsWindows() ? "llamafile.exe" : "llamafile"], [after.Files.Keys.Single(), Path.GetFileName(_layout.Llamafile)]);
    }

    [Fact]
    public void Removing_superseded_files_is_quiet_when_there_are_none()
    {
        _layout.RemoveSuperseded();
        Assert.False(Directory.Exists(_root));
        WriteRuntimeFiles();
        _layout.RemoveSuperseded();
        Assert.True(File.Exists(_layout.Llamafile));
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
        GC.SuppressFinalize(this);
    }
}
