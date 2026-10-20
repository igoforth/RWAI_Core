namespace AICore.Tests;

public class AICoreSettingsTests
{
    [Fact]
    public void A_model_picked_for_one_provider_is_not_sent_to_another()
    {
        var settings = new AICoreSettings { Provider = ModelProvider.ClaudeCode };
        settings.SetModel(ModelProvider.ClaudeCode, "sonnet");

        settings.Provider = ModelProvider.ChatGpt;

        Assert.Equal(new ProviderChoice(ModelProvider.ChatGpt, null), settings.ProviderChoice);
        Assert.Equal("", settings.ModelFor(ModelProvider.ChatGpt));
    }

    [Fact]
    public void Each_provider_keeps_its_own_pick_across_switches()
    {
        var settings = new AICoreSettings { Provider = ModelProvider.ChatGpt };
        settings.SetModel(ModelProvider.ChatGpt, "gpt-6.1-sol");
        settings.SetModel(ModelProvider.ClaudeCode, "sonnet");

        settings.Provider = ModelProvider.ClaudeCode;
        Assert.Equal(new ProviderChoice(ModelProvider.ClaudeCode, "sonnet"), settings.ProviderChoice);

        settings.Provider = ModelProvider.ChatGpt;
        Assert.Equal(new ProviderChoice(ModelProvider.ChatGpt, "gpt-6.1-sol"), settings.ProviderChoice);
    }

    [Fact]
    public void An_empty_pick_leaves_the_choice_to_the_server()
    {
        var settings = new AICoreSettings { Provider = ModelProvider.ClaudeCode };
        settings.SetModel(ModelProvider.ClaudeCode, " haiku ");
        Assert.Equal("haiku", settings.ModelFor(ModelProvider.ClaudeCode));

        settings.SetModel(ModelProvider.ClaudeCode, "  ");

        Assert.Equal(new ProviderChoice(ModelProvider.ClaudeCode, null), settings.ProviderChoice);
    }

    [Fact]
    public void The_local_model_is_never_a_pick()
    {
        var settings = new AICoreSettings { Provider = ModelProvider.Local };
        settings.SetModel(ModelProvider.Local, "sonnet");

        Assert.Equal(ProviderChoice.LocalModel, settings.ProviderChoice);
    }
}
