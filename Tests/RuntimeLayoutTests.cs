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
        foreach (var path in new[] { _layout.Python, _layout.Llamafile, _layout.Server, _layout.Version })
            File.WriteAllText(path, "x");
    }

    private void WriteModel(ModelSpec model, double fraction = 1.0)
    {
        using var file = File.Create(_layout.ModelPath(model));
        file.SetLength((long)(model.ExpectedBytes * fraction));
    }

    [Fact]
    public void Empty_directory_is_incomplete()
    {
        Assert.False(_layout.IsComplete(RuntimeCatalog.Mini));
    }

    [Fact]
    public void Runtime_files_without_a_model_are_incomplete()
    {
        WriteRuntimeFiles();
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
    public void Truncated_model_is_incomplete_and_a_partial_download_never_counts()
    {
        WriteRuntimeFiles();
        WriteModel(RuntimeCatalog.Mini, fraction: 0.5);
        Assert.False(_layout.IsComplete(RuntimeCatalog.Mini));

        File.Delete(_layout.ModelPath(RuntimeCatalog.Mini));
        File.WriteAllText(_layout.ModelPath(RuntimeCatalog.Mini) + ".part", "partial");
        Assert.False(_layout.IsComplete(RuntimeCatalog.Mini));
    }

    [Fact]
    public void Custom_tier_accepts_any_gguf()
    {
        WriteRuntimeFiles();
        var custom = RuntimeCatalog.Mini with { Size = AICoreSettings.ModelSize.CUSTOM };
        Assert.False(_layout.IsComplete(custom));

        File.WriteAllText(Path.Combine(_layout.Models, "my-own-model.gguf"), "weights");
        Assert.True(_layout.IsComplete(custom));
    }

    [Fact]
    public void Missing_runtime_file_is_incomplete()
    {
        WriteRuntimeFiles();
        WriteModel(RuntimeCatalog.Mini);
        File.Delete(_layout.Version);
        Assert.False(_layout.IsComplete(RuntimeCatalog.Mini));
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
        GC.SuppressFinalize(this);
    }
}
