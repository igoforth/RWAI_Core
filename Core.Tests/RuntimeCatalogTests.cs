namespace AICore.Tests;

public class RuntimeCatalogTests
{
    private static readonly ModelSpec[] Tiers = [RuntimeCatalog.Mini, RuntimeCatalog.Small, RuntimeCatalog.Medium, RuntimeCatalog.Large];

    [Theory]
    [InlineData(ModelSize.LARGE, "gemma-4-26B_q4_0-it.gguf")]
    [InlineData(ModelSize.MEDIUM, "Qwen3.5-9B-Q4_K_M.gguf")]
    [InlineData(ModelSize.SMALL, "Qwen3.5-4B-Q4_K_M.gguf")]
    [InlineData(ModelSize.MINI, "Qwen3.5-2B-Q4_K_M.gguf")]
    [InlineData(ModelSize.CUSTOM, "Qwen3.5-2B-Q4_K_M.gguf")]
    public void SelectModel_picks_the_same_file_on_both_hubs(ModelSize size, string expectedFile)
    {
        Assert.Equal(expectedFile, RuntimeCatalog.SelectModel(size, useChineseDomains: false).FileName);
        Assert.Equal(expectedFile, RuntimeCatalog.SelectModel(size, useChineseDomains: true).FileName);
    }

    [Fact]
    public void The_download_is_llamafile_plus_the_tier_model_and_nothing_for_a_hosted_provider()
    {
        Assert.Equal(RuntimeCatalog.Llamafile.ExpectedBytes, RuntimeCatalog.RuntimeFilesBytes);
        Assert.Equal(0L, RuntimeCatalog.DownloadBytes(null));
        Assert.Equal(RuntimeCatalog.Llamafile.ExpectedBytes + RuntimeCatalog.Medium.ExpectedBytes, RuntimeCatalog.DownloadBytes(ModelSize.MEDIUM));
        Assert.Equal(RuntimeCatalog.Llamafile.ExpectedBytes + RuntimeCatalog.Mini.ExpectedBytes, RuntimeCatalog.DownloadBytes(ModelSize.CUSTOM));
    }

    [Theory]
    [InlineData(ModelSize.LARGE, "gemma-4-26B_q4_0-it.gguf")]
    [InlineData(ModelSize.MEDIUM, "Qwen3.5-9B-Q4_K_M.gguf")]
    [InlineData(ModelSize.SMALL, "Qwen3.5-4B-Q4_K_M.gguf")]
    [InlineData(ModelSize.MINI, "Qwen3.5-2B-Q4_K_M.gguf")]
    [InlineData(ModelSize.CUSTOM, null)]
    public void ModelFileFor_names_the_tier_file_and_leaves_custom_to_the_models_folder(ModelSize size, string? expectedFile)
    {
        Assert.Equal(expectedFile, RuntimeCatalog.ModelFileFor(size));
    }

    [Fact]
    public void Chinese_ui_languages_download_from_modelscope_and_others_from_huggingface()
    {
        foreach (var size in Enum.GetValues<ModelSize>())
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
        Assert.Equal([ModelSize.MINI, ModelSize.SMALL, ModelSize.MEDIUM, ModelSize.LARGE], Tiers.Select(tier => tier.Size));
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

    [Fact]
    public void Llamafile_is_pinned_to_one_release_asset()
    {
        var llamafile = RuntimeCatalog.Llamafile;
        Assert.Equal(RuntimeCatalog.LlamafileRelease, llamafile.Tag);
        Assert.Equal($"https://github.com/mozilla-ai/llamafile/releases/download/{RuntimeCatalog.LlamafileRelease}/llamafile-{RuntimeCatalog.LlamafileRelease}", llamafile.Url.AbsoluteUri);
        Assert.Equal(OperatingSystem.IsWindows() ? "llamafile.exe" : "llamafile", llamafile.FileName);
        Assert.Matches(@"^\d+\.\d+\.\d+$", RuntimeCatalog.LlamafileRelease);
    }

    [Fact]
    public void File_names_match_what_the_layout_looks_for()
    {
        var layout = new RuntimeLayout(Path.Combine(Path.GetTempPath(), "rwai-layout"));
        Assert.Equal(Path.Combine(layout.Root, "bin", OperatingSystem.IsWindows() ? "llamafile.exe" : "llamafile"), layout.Llamafile);
        Assert.Equal(Path.Combine(layout.Root, "installed.json"), layout.Installed);
        Assert.Equal(Path.Combine(layout.Root, "providers"), layout.Providers);
        Assert.Equal(Path.Combine(layout.Root, "tmp"), layout.Tmp);
        Assert.Equal(Path.Combine(layout.Root, "models", "Qwen3.5-2B-Q4_K_M.gguf"), layout.ModelPath(RuntimeCatalog.Mini));
        Assert.Equal(layout.ModelPath(RuntimeCatalog.Mini), layout.ModelPath(RuntimeCatalog.Mini.FileName));
    }
}
