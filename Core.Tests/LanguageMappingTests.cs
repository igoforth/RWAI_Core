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
    [InlineData("German", SupportedLanguage.German)]
    [InlineData("ChineseSimplified (简体中文)", SupportedLanguage.ChineseSimplified)]
    [InlineData("  French \n", SupportedLanguage.French)]
    [InlineData("Klingon", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void FromFolderName_drops_the_native_name_suffix_and_unknown_folders(string? folderName, SupportedLanguage? expected)
    {
        Assert.Equal(expected, LanguageMapping.FromFolderName(folderName));
    }
}

[Collection("UpdateLanguage")]
public class UpdateLanguageTests
{
    [Fact]
    public void Reads_the_installed_reader_lazily_and_again_on_refresh()
    {
        var language = SupportedLanguage.Korean;
        try
        {
            UpdateLanguage.Install(() => language);
            Assert.Equal(SupportedLanguage.Korean, UpdateLanguage.ActiveLanguage);

            language = SupportedLanguage.Polish;
            Assert.Equal(SupportedLanguage.Korean, UpdateLanguage.ActiveLanguage);
            UpdateLanguage.Refresh();
            Assert.Equal(SupportedLanguage.Polish, UpdateLanguage.ActiveLanguage);
        }
        finally
        {
            UpdateLanguage.Install(static () => SupportedLanguage.English);
        }
    }
}
