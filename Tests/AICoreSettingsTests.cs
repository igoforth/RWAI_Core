namespace AICore.Tests;

public class AICoreSettingsTests
{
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
