namespace AICore;

// RimWorld's language folder names as job languages. The game-side lookup (the active language, Steam's game
// language as the fallback) is GameLanguage in the mod.
public static class LanguageMapping
{
    public static readonly IReadOnlyDictionary<string, SupportedLanguage> LanguageMap =
        new Dictionary<string, SupportedLanguage>(StringComparer.Ordinal)
        {
            { "Arabic", SupportedLanguage.Arabic },
            { "ChineseSimplified", SupportedLanguage.ChineseSimplified },
            { "ChineseTraditional", SupportedLanguage.ChineseTraditional },
            { "Czech", SupportedLanguage.Czech },
            { "Danish", SupportedLanguage.Danish },
            { "Dutch", SupportedLanguage.Dutch },
            { "English", SupportedLanguage.English },
            { "Estonian", SupportedLanguage.Estonian },
            { "Finnish", SupportedLanguage.Finnish },
            { "French", SupportedLanguage.French },
            { "German", SupportedLanguage.German },
            { "Hungarian", SupportedLanguage.Hungarian },
            { "Italian", SupportedLanguage.Italian },
            { "Japanese", SupportedLanguage.Japanese },
            { "Korean", SupportedLanguage.Korean },
            { "Norwegian", SupportedLanguage.Norwegian },
            { "Polish", SupportedLanguage.Polish },
            { "Portuguese", SupportedLanguage.Portuguese },
            { "PortugueseBrazilian", SupportedLanguage.PortugueseBrazilian },
            { "Romanian", SupportedLanguage.Romanian },
            { "Russian", SupportedLanguage.Russian },
            { "Slovak", SupportedLanguage.Slovak },
            { "Spanish", SupportedLanguage.Spanish },
            { "SpanishLatin", SupportedLanguage.SpanishLatin },
            { "Swedish", SupportedLanguage.Swedish },
            { "Turkish", SupportedLanguage.Turkish },
            { "Ukrainian", SupportedLanguage.Ukrainian },
        };

    // A language folder name, which may carry the native name as a suffix ("ChineseSimplified (简体中文)").
    public static SupportedLanguage? FromFolderName(string? folderName)
    {
        var name = folderName?.Trim();
        if (string.IsNullOrEmpty(name)) return null;
        if (LanguageMap.TryGetValue(name, out var full)) return full;

        var spaceIndex = name.IndexOf(' ', StringComparison.Ordinal);
        if (spaceIndex > 0 && LanguageMap.TryGetValue(name[..spaceIndex], out var trimmed)) return trimmed;
        return null;
    }
}
