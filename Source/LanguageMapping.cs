using Steamworks;
using Verse;
using Verse.Steam;

namespace AICore;

public static class LanguageMapping
{
    public static readonly Dictionary<string, SupportedLanguage> LanguageMap =
        new(StringComparer.Ordinal)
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
            { "Ukrainian", SupportedLanguage.Ukrainian }
        };

    public static string FindKeyByValue(SupportedLanguage value)
    {
        foreach (var pair in LanguageMap)
            if (pair.Value == value) return pair.Key;
        return "English";
    }

    // The game's active language wins; Steam's game language is the fallback.
    // (Application.systemLanguage is hard-coded to English on 1.7, so it is not consulted.)
    public static SupportedLanguage GetLanguage()
    {
        var folderName = LanguageDatabase.activeLanguage?.folderName?.Trim();
        if (folderName != null)
        {
            if (LanguageMap.TryGetValue(folderName, out var full)) return full;

            // folder names like "ChineseSimplified (简体中文)" carry a suffix
            var spaceIndex = folderName.IndexOf(' ', StringComparison.Ordinal);
            if (spaceIndex > 0 && LanguageMap.TryGetValue(folderName[..spaceIndex], out var trimmed)) return trimmed;
        }

        if (SteamManager.Initialized)
        {
            var steamLang = SteamApps.GetCurrentGameLanguage()?.CapitalizeFirst()?.Trim();
            if (steamLang != null && LanguageMap.TryGetValue(steamLang, out var fromSteam)) return fromSteam;
        }

        return SupportedLanguage.English;
    }
}
