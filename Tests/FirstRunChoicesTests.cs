namespace AICore.Tests;

public class FirstRunChoicesTests
{
    private static readonly IReadOnlyDictionary<ModelSize, (string name, int vramMb)> MiniOnly = ModelTiers.Available(0);
    private static readonly IReadOnlyDictionary<ModelSize, (string name, int vramMb)> SmallAndBelow = ModelTiers.Available(6000);
    private static readonly IReadOnlyDictionary<ModelSize, (string name, int vramMb)> AllTiers = ModelTiers.Available(int.MaxValue);

    [Fact]
    public void Enable_carries_the_choices_made_in_the_dialog()
    {
        var choices = new FirstRunChoices(ModelProvider.Local, ModelSize.MINI, AllTiers)
        {
            Provider = ModelProvider.ChatGpt,
            ModelSize = ModelSize.MEDIUM,
        };

        Assert.Equal(new FirstRunResult(true, ModelProvider.ChatGpt, ModelSize.MEDIUM), choices.Enable());
    }

    [Fact]
    public void Dismiss_turns_the_mod_off_and_keeps_the_saved_provider_and_tier()
    {
        var choices = new FirstRunChoices(ModelProvider.CustomServer, ModelSize.SMALL, AllTiers)
        {
            Provider = ModelProvider.Local,
            ModelSize = ModelSize.LARGE,
        };

        Assert.Equal(new FirstRunResult(false, ModelProvider.CustomServer, ModelSize.SMALL), choices.Dismiss());
    }

    [Fact]
    public void A_saved_tier_this_machine_cannot_run_falls_back_to_mini()
    {
        var choices = new FirstRunChoices(ModelProvider.Local, ModelSize.LARGE, MiniOnly);

        Assert.Equal(ModelSize.MINI, choices.ModelSize);
        Assert.Equal(ModelSize.MINI, choices.Enable().ModelSize);
        Assert.Equal(ModelSize.LARGE, choices.Dismiss().ModelSize);
    }

    [Fact]
    public void An_available_saved_tier_is_kept()
    {
        var choices = new FirstRunChoices(ModelProvider.Local, ModelSize.CUSTOM, MiniOnly);

        Assert.Equal(ModelSize.CUSTOM, choices.ModelSize);
        Assert.Same(MiniOnly, choices.AvailableTiers);
    }

    [Fact]
    public void This_computer_is_recommended_from_the_small_tier_up_and_chatgpt_below_it()
    {
        Assert.Equal(ModelProvider.Local, FirstRunChoices.RecommendedFor(SmallAndBelow));
        Assert.Equal(ModelProvider.Local, FirstRunChoices.RecommendedFor(AllTiers));
        Assert.Equal(ModelProvider.ChatGpt, FirstRunChoices.RecommendedFor(MiniOnly));
        Assert.Equal(ModelProvider.ChatGpt, new FirstRunChoices(ModelProvider.Local, ModelSize.MINI, MiniOnly).Recommended);
    }

    [Fact]
    public void The_download_is_llamafile_and_the_chosen_tier_for_this_computer_and_nothing_for_a_plan()
    {
        var choices = new FirstRunChoices(ModelProvider.Local, ModelSize.MEDIUM, AllTiers);

        Assert.Equal(RuntimeCatalog.Llamafile.ExpectedBytes + RuntimeCatalog.Medium.ExpectedBytes, choices.DownloadBytes(ModelProvider.Local));
        Assert.Equal(0L, choices.DownloadBytes(ModelProvider.ChatGpt));
        Assert.Equal(0L, choices.DownloadBytes(ModelProvider.CustomServer));
        Assert.Equal(RuntimeCatalog.ClaudeCodeExpectedBytes, choices.DownloadBytes(ModelProvider.ClaudeCode));
        choices.ModelSize = ModelSize.MINI;
        Assert.Equal(RuntimeCatalog.Llamafile.ExpectedBytes + RuntimeCatalog.Mini.ExpectedBytes, choices.DownloadBytes(ModelProvider.Local));
    }
}
