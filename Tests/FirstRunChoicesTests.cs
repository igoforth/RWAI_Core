namespace AICore.Tests;

public class FirstRunChoicesTests
{
    private static readonly IReadOnlyDictionary<AICoreSettings.ModelSize, (string name, int vramMb)> MiniOnly = ModelTiers.Available(0);
    private static readonly IReadOnlyDictionary<AICoreSettings.ModelSize, (string name, int vramMb)> AllTiers = ModelTiers.Available(int.MaxValue);

    [Fact]
    public void Enable_carries_the_choices_made_in_the_dialog()
    {
        var choices = new FirstRunChoices(false, AICoreSettings.ModelSize.MINI, AllTiers)
        {
            AutoUpdate = true,
            ModelSize = AICoreSettings.ModelSize.MEDIUM,
        };

        Assert.Equal(new FirstRunResult(true, true, AICoreSettings.ModelSize.MEDIUM), choices.Enable());
    }

    [Fact]
    public void Dismiss_turns_everything_off_and_keeps_the_saved_tier()
    {
        var choices = new FirstRunChoices(true, AICoreSettings.ModelSize.SMALL, AllTiers)
        {
            ModelSize = AICoreSettings.ModelSize.LARGE,
        };

        Assert.Equal(new FirstRunResult(false, false, AICoreSettings.ModelSize.SMALL), choices.Dismiss());
    }

    [Fact]
    public void A_saved_tier_this_machine_cannot_run_falls_back_to_mini()
    {
        var choices = new FirstRunChoices(false, AICoreSettings.ModelSize.LARGE, MiniOnly);

        Assert.Equal(AICoreSettings.ModelSize.MINI, choices.ModelSize);
        Assert.Equal(AICoreSettings.ModelSize.MINI, choices.Enable().ModelSize);
        Assert.Equal(AICoreSettings.ModelSize.LARGE, choices.Dismiss().ModelSize);
    }

    [Fact]
    public void An_available_saved_tier_is_kept()
    {
        var choices = new FirstRunChoices(true, AICoreSettings.ModelSize.CUSTOM, MiniOnly);

        Assert.Equal(AICoreSettings.ModelSize.CUSTOM, choices.ModelSize);
        Assert.True(choices.AutoUpdate);
        Assert.Same(MiniOnly, choices.AvailableTiers);
    }
}
