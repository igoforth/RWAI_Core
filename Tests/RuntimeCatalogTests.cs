namespace AICore.Tests;

// Regression against bootstrap.py's main(): the same (language, size) inputs must pick the same model.
public class RuntimeCatalogTests
{
    // Sizes are passed as names: xunit reflects over attribute arguments before the game assembly
    // resolver is installed, and AICoreSettings.ModelSize lives on a type that derives from Verse.ModSettings.
    [Theory]
    [InlineData("MEDIUM", false, "Phi-3-medium-128k-instruct-Q4_K_M.gguf")]
    [InlineData("SMALL", false, "Phi-3-medium-128k-instruct-IQ2_XS.gguf")]
    [InlineData("MINI", false, "Phi-3-mini-4k-instruct-v0.3-Q4_K_M.gguf")]
    [InlineData("CUSTOM", false, "Phi-3-mini-4k-instruct-v0.3-Q4_K_M.gguf")]
    [InlineData("MEDIUM", true, "Phi-3-mini-4k-instruct-q4.gguf")]
    [InlineData("SMALL", true, "Phi-3-mini-4k-instruct-q4.gguf")]
    [InlineData("MINI", true, "Phi-3-mini-4k-instruct-q4.gguf")]
    public void SelectModel_matches_bootstrap_py(string size, bool chinese, string expectedFile)
    {
        var modelSize = Enum.Parse<AICoreSettings.ModelSize>(size);
        Assert.Equal(expectedFile, RuntimeCatalog.SelectModel(modelSize, chinese).FileName);
    }

    [Fact]
    public void Chinese_models_come_from_modelscope_and_others_from_huggingface()
    {
        Assert.Equal("modelscope.cn", RuntimeCatalog.MiniChina.Url.Host);
        foreach (var model in new[] { RuntimeCatalog.Mini, RuntimeCatalog.Small, RuntimeCatalog.Medium })
            Assert.Equal("huggingface.co", model.Url.Host);
    }

    [Theory]
    [InlineData(SupportedLanguage.ChineseSimplified, true)]
    [InlineData(SupportedLanguage.ChineseTraditional, true)]
    [InlineData(SupportedLanguage.Japanese, false)]
    [InlineData(SupportedLanguage.English, false)]
    public void UsesChineseDomains_only_for_chinese_languages(SupportedLanguage language, bool expected)
    {
        Assert.Equal(expected, RuntimeCatalog.UsesChineseDomains(language));
    }

    [Theory]
    [InlineData("llamafile-0.8.13", true)]
    [InlineData("llamafile-0.8.13.zip", true)]      // prefix match, like re.match in bootstrap.py; first asset wins
    [InlineData("llamafile-bench-0.8.13", false)]
    [InlineData("llamafiler-0.8.13", false)]
    [InlineData("zipalign-0.8.13", false)]
    public void Llamafile_asset_pattern(string assetName, bool matches)
    {
        Assert.Equal(matches, RuntimeCatalog.Llamafile.NamePattern.IsMatch(assetName));
    }

    [Theory]
    [InlineData("AIServer.pyz", true)]
    [InlineData("bootstrap.py", false)]
    [InlineData("AIServer.pyz.sha256", true)]
    public void Server_asset_pattern(string assetName, bool matches)
    {
        Assert.Equal(matches, RuntimeCatalog.Server.NamePattern.IsMatch(assetName));
    }

    [Fact]
    public void File_names_match_what_CheckConfigured_looks_for()
    {
        var layout = new RuntimeLayout(Path.Combine(Path.GetTempPath(), "rwai-layout"));
        Assert.Equal(Path.Combine(layout.Root, "bin", OperatingSystem.IsWindows() ? "python.exe" : "python"), layout.Python);
        Assert.Equal(Path.Combine(layout.Root, "bin", OperatingSystem.IsWindows() ? "llamafile.exe" : "llamafile"), layout.Llamafile);
        Assert.Equal(Path.Combine(layout.Root, "AIServer.pyz"), layout.Server);
        Assert.Equal(Path.Combine(layout.Root, ".version"), layout.Version);
        Assert.Equal(Path.Combine(layout.Root, "models", "Phi-3-mini-4k-instruct-v0.3-Q4_K_M.gguf"), layout.ModelPath(RuntimeCatalog.Mini));
    }

    // AIServer picks the model to load by globbing models/ for the tier name (config.get_extreme_file).
    [Fact]
    public void Model_file_names_contain_their_tier_for_the_servers_model_glob()
    {
        Assert.Contains("mini", RuntimeCatalog.Mini.FileName, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("mini", RuntimeCatalog.MiniChina.FileName, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("medium", RuntimeCatalog.Small.FileName, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("medium", RuntimeCatalog.Medium.FileName, StringComparison.OrdinalIgnoreCase);
    }
}
