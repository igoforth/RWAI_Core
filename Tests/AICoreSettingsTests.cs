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

    [Fact]
    public void A_notice_read_at_one_version_covers_the_data_it_named()
    {
        var settings = new AICoreSettings { Provider = ModelProvider.ChatGpt, AcceptedProviderNotice = ProviderNotice.StoriesVersion };

        // the stories of people were named at version 2; the artist only from version 3
        Assert.True(ProviderNotice.Read(settings, ProviderNotice.StoriesVersion));
        Assert.False(ProviderNotice.Read(settings, ProviderNotice.ArtistsVersion));
        Assert.True(ProviderNotice.Needed(settings));

        // books and the one in a sarcophagus only from version 4
        settings.AcceptedProviderNotice = ProviderNotice.ArtistsVersion;
        Assert.False(ProviderNotice.Read(settings, ProviderNotice.BooksVersion));
        Assert.False(ProviderNotice.Read(settings, ProviderNotice.BuriedVersion));

        settings.AcceptedProviderNotice = ProviderNotice.Version;

        Assert.True(ProviderNotice.Read(settings, ProviderNotice.StoriesVersion));
        Assert.True(ProviderNotice.Read(settings, ProviderNotice.ArtistsVersion));
        Assert.True(ProviderNotice.Read(settings, ProviderNotice.BooksVersion));
        Assert.True(ProviderNotice.Read(settings, ProviderNotice.BuriedVersion));
        Assert.True(ProviderNotice.Read(settings, ProviderNotice.EpitaphsVersion));
        Assert.True(ProviderNotice.Read(settings, ProviderNotice.RelicsVersion));
        Assert.False(ProviderNotice.Needed(settings));

        // epitaphs and relic legends only from version 5
        settings.AcceptedProviderNotice = ProviderNotice.BooksVersion;
        Assert.False(ProviderNotice.Read(settings, ProviderNotice.EpitaphsVersion));
        Assert.False(ProviderNotice.Read(settings, ProviderNotice.RelicsVersion));
    }
}
