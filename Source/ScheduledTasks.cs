using Steamworks;
using Verse;
using Verse.Steam;

namespace AICore;

// The game's UI language as a job language: the active language wins, Steam's game language is the fallback.
// (Application.systemLanguage is hard-coded to English on 1.7, so it is not consulted.) UpdateLanguage reads it
// through this and refreshes on the game thread from the scheduled task table, so patches never read it mid-change.
public static class GameLanguage
{
    public static SupportedLanguage Current()
    {
        if (LanguageMapping.FromFolderName(LanguageDatabase.activeLanguage?.folderName) is { } active) return active;

        if (SteamManager.Initialized)
        {
            var steamLang = SteamApps.GetCurrentGameLanguage()?.CapitalizeFirst()?.Trim();
            if (steamLang != null && LanguageMapping.LanguageMap.TryGetValue(steamLang, out var fromSteam)) return fromSteam;
        }

        return SupportedLanguage.English;
    }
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
