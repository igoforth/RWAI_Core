namespace AICore.Tests;

public class RuntimeCatalogTests
{
    private static readonly ModelSpec[] Tiers = [RuntimeCatalog.Mini, RuntimeCatalog.Small, RuntimeCatalog.Medium, RuntimeCatalog.Large];

    // Sizes are passed as names: xunit reflects over attribute arguments before the game assembly
    // resolver is installed, and AICoreSettings.ModelSize lives on a type that derives from Verse.ModSettings.
    [Theory]
    [InlineData("LARGE", "gemma-4-26B_q4_0-it.gguf")]
    [InlineData("MEDIUM", "Qwen3.5-9B-Q4_K_M.gguf")]
    [InlineData("SMALL", "Qwen3.5-4B-Q4_K_M.gguf")]
    [InlineData("MINI", "Qwen3.5-2B-Q4_K_M.gguf")]
    [InlineData("CUSTOM", "Qwen3.5-2B-Q4_K_M.gguf")]
    public void SelectModel_picks_the_same_file_on_both_hubs(string size, string expectedFile)
    {
        var modelSize = Enum.Parse<AICoreSettings.ModelSize>(size);
        Assert.Equal(expectedFile, RuntimeCatalog.SelectModel(modelSize, useChineseDomains: false).FileName);
        Assert.Equal(expectedFile, RuntimeCatalog.SelectModel(modelSize, useChineseDomains: true).FileName);
    }

    [Theory]
    [InlineData("LARGE", "gemma-4-26B_q4_0-it.gguf")]
    [InlineData("MEDIUM", "Qwen3.5-9B-Q4_K_M.gguf")]
    [InlineData("SMALL", "Qwen3.5-4B-Q4_K_M.gguf")]
    [InlineData("MINI", "Qwen3.5-2B-Q4_K_M.gguf")]
    [InlineData("CUSTOM", null)]
    public void ModelFileFor_names_the_tier_file_and_leaves_custom_to_the_server(string size, string? expectedFile)
    {
        Assert.Equal(expectedFile, RuntimeCatalog.ModelFileFor(Enum.Parse<AICoreSettings.ModelSize>(size)));
    }

    [Fact]
    public void Chinese_ui_languages_download_from_modelscope_and_others_from_huggingface()
    {
        foreach (var size in Enum.GetValues<AICoreSettings.ModelSize>())
        {
            Assert.Equal("huggingface.co", RuntimeCatalog.SelectModel(size, useChineseDomains: false).Url.Host);
            Assert.Equal("modelscope.cn", RuntimeCatalog.SelectModel(size, useChineseDomains: true).Url.Host);
        }
    }

    [Fact]
    public void Hub_urls_follow_each_hubs_download_form()
    {
        var mini = RuntimeCatalog.Mini;
        Assert.Equal("https://huggingface.co/unsloth/Qwen3.5-2B-GGUF/resolve/main/Qwen3.5-2B-Q4_K_M.gguf", mini.HuggingFaceUrl.ToString());
        Assert.Equal("https://modelscope.cn/api/v1/models/unsloth/Qwen3.5-2B-GGUF/repo?Revision=master&FilePath=Qwen3.5-2B-Q4_K_M.gguf", mini.ModelScopeUrl.ToString());
        Assert.Equal(mini.HuggingFaceUrl, mini.Url);
        Assert.Equal(mini.ModelScopeUrl, (mini with { Hub = ModelHub.ModelScope }).Url);
    }

    [Fact]
    public void Tiers_grow_with_their_size_and_never_point_at_a_vision_sidecar()
    {
        for (var i = 1; i < Tiers.Length; i++)
            Assert.True(Tiers[i].ExpectedBytes > Tiers[i - 1].ExpectedBytes, $"{Tiers[i].FileName} should be larger than {Tiers[i - 1].FileName}");
        Assert.All(Tiers, tier => Assert.EndsWith(".gguf", tier.FileName, StringComparison.Ordinal));
        Assert.All(Tiers, tier => Assert.DoesNotContain("mmproj", tier.FileName, StringComparison.OrdinalIgnoreCase));
        Assert.Equal([AICoreSettings.ModelSize.MINI, AICoreSettings.ModelSize.SMALL, AICoreSettings.ModelSize.MEDIUM, AICoreSettings.ModelSize.LARGE], Tiers.Select(tier => tier.Size));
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
        Assert.Equal(Path.Combine(layout.Root, "models", "Qwen3.5-2B-Q4_K_M.gguf"), layout.ModelPath(RuntimeCatalog.Mini));
    }
}
