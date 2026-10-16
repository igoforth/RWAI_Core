namespace AICore.Tests;

public class InstalledManifestTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "rwai-installed-" + Guid.NewGuid().ToString("N"));

    public InstalledManifestTests() => Directory.CreateDirectory(_root);

    private string ManifestPath => Path.Combine(_root, InstalledManifest.FileName);

    [Fact]
    public void Records_round_trip_through_the_file_by_file_name()
    {
        var installed = new InstalledManifest();
        var when = new DateTime(2026, 10, 16, 12, 0, 0, DateTimeKind.Utc);
        installed.Record(Path.Combine(_root, "bin", "llamafile"), 370_123_456, "0.10.2", when);
        installed.Record(Path.Combine(_root, "models", "Qwen3.5-2B-Q4_K_M.gguf"), 1_280_835_840, "Qwen3.5-2B-Q4_K_M.gguf", when);
        installed.Save(ManifestPath);

        var loaded = InstalledManifest.Load(ManifestPath);

        Assert.Equal(installed.Files, loaded.Files);
        Assert.Equal(new InstalledFile(370_123_456, "0.10.2", when), loaded.Files["llamafile"]);
        Assert.False(File.Exists(ManifestPath + ".tmp"));
        Assert.Contains("\"bytes\": 1280835840", File.ReadAllText(ManifestPath), StringComparison.Ordinal);
    }

    [Fact]
    public void A_missing_or_unreadable_record_is_empty()
    {
        Assert.Empty(InstalledManifest.Load(ManifestPath).Files);
        File.WriteAllText(ManifestPath, "{not json");
        Assert.Empty(InstalledManifest.Load(ManifestPath).Files);
    }

    [Fact]
    public void Saving_again_replaces_the_record_in_place()
    {
        var installed = new InstalledManifest();
        installed.Record(Path.Combine(_root, "AIServer.pyz"), 10, "v1", DateTime.UtcNow);
        installed.Save(ManifestPath);
        installed.Record(Path.Combine(_root, "AIServer.pyz"), 20, "v2", DateTime.UtcNow);
        installed.Save(ManifestPath);

        Assert.Equal((20L, "v2"), (InstalledManifest.Load(ManifestPath).Files["AIServer.pyz"].Bytes, InstalledManifest.Load(ManifestPath).Files["AIServer.pyz"].Source));
    }

    [Fact]
    public void Verifies_compares_the_size_to_the_record_and_falls_back_to_non_empty()
    {
        var recorded = Path.Combine(_root, "recorded.bin");
        var unrecorded = Path.Combine(_root, "unrecorded.bin");
        var empty = Path.Combine(_root, "empty.bin");
        File.WriteAllBytes(recorded, new byte[10]);
        File.WriteAllBytes(unrecorded, new byte[1]);
        File.WriteAllBytes(empty, []);
        var installed = new InstalledManifest();
        installed.Record(recorded, 10, "test", DateTime.UtcNow);

        Assert.True(installed.Verifies(recorded));
        Assert.True(installed.Verifies(unrecorded));
        Assert.False(installed.Verifies(empty));
        Assert.False(installed.Verifies(Path.Combine(_root, "absent.bin")));
        File.WriteAllBytes(recorded, new byte[11]);
        Assert.False(installed.Verifies(recorded));
    }

    [Theory]
    [InlineData(503_300_000L, "500 MB")]
    [InlineData(1_280_835_840L, "1 GB")]
    [InlineData(1_784_135_840L, "2 GB")]
    [InlineData(6_183_822_464L, "6 GB")]
    [InlineData(14_942_663_584L, "15 GB")]
    [InlineData(949_999_999L, "900 MB")]
    [InlineData(30_000_000L, "0 MB")]
    public void Estimates_round_to_whole_gigabytes_or_the_nearest_hundred_megabytes(long bytes, string expected)
    {
        Assert.Equal(expected, DownloadSize.Estimate(bytes));
    }

    [Theory]
    [InlineData(503_300_000L, "503 MB")]
    [InlineData(6_183_822_464L, "6.2 GB")]
    [InlineData(5_680_522_464L, "5.7 GB")]
    public void Reported_sizes_keep_a_tenth_of_a_gigabyte_or_whole_megabytes(long bytes, string expected)
    {
        Assert.Equal(expected, DownloadSize.Exact(bytes));
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
        GC.SuppressFinalize(this);
    }
}
