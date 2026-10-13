namespace AICore;

// The game's UI language as a job language, refreshed on the game thread so patches never read it mid-change.
public static class UpdateLanguage
{
    public static SupportedLanguage ActiveLanguage { get; private set; } = LanguageMapping.GetLanguage();

    public static void Task() => ActiveLanguage = LanguageMapping.GetLanguage();
}
