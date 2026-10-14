namespace AICore;

// The game's UI language as a job language, refreshed on the game thread so patches never read it mid-change.
public static class UpdateLanguage
{
    public static SupportedLanguage ActiveLanguage { get; private set; } = LanguageMapping.GetLanguage();

    public static void Task() => ActiveLanguage = LanguageMapping.GetLanguage();
}

// Leaving a game goes through GenScene.GoToMainMenu, which disposes the Game without reaching its components, so
// the ledger session is closed from here once no game is loaded.
public static class LedgerIdle
{
    public static void Task()
    {
        if (Verse.Current.Game is null) AICoreMod.Ledger?.Close();
    }
}
