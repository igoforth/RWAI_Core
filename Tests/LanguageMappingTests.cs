namespace AICore.Tests;

public class LanguageMappingTests
{
    [Fact]
    public void Every_supported_language_has_a_folder_name()
    {
        foreach (var language in Enum.GetValues<SupportedLanguage>())
            Assert.Contains(language, LanguageMapping.LanguageMap.Values);
    }

    [Fact]
    public void Folder_names_match_RimWorld_language_folders()
    {
        Assert.Equal(SupportedLanguage.ChineseSimplified, LanguageMapping.LanguageMap["ChineseSimplified"]);
        Assert.Equal(SupportedLanguage.PortugueseBrazilian, LanguageMapping.LanguageMap["PortugueseBrazilian"]);
        Assert.Equal(SupportedLanguage.SpanishLatin, LanguageMapping.LanguageMap["SpanishLatin"]);
    }

    [Theory]
    [InlineData(SupportedLanguage.English, "English")]
    [InlineData(SupportedLanguage.ChineseTraditional, "ChineseTraditional")]
    [InlineData(SupportedLanguage.Ukrainian, "Ukrainian")]
    public void FindKeyByValue_round_trips(SupportedLanguage language, string folder)
    {
        Assert.Equal(folder, LanguageMapping.FindKeyByValue(language));
        Assert.Equal(language, LanguageMapping.LanguageMap[LanguageMapping.FindKeyByValue(language)]);
    }

    [Fact]
    public void GetLanguage_defaults_to_English_without_a_loaded_language()
    {
        Assert.Equal(SupportedLanguage.English, LanguageMapping.GetLanguage());
    }
}
