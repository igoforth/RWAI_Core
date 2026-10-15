namespace AICore.Tests;

public class GameLanguageTests
{
    [Fact]
    public void Current_defaults_to_English_without_a_loaded_language()
    {
        Assert.Equal(SupportedLanguage.English, GameLanguage.Current());
    }
}
