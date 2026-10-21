using AICore.Profiles;
using Verse;

namespace AICore;

// The pawn card's labels in the game's language, from the RWAI_Card* keys (KeyedText), built once per active language.
public static class CardLabels
{
    private static LoadedLanguage? language;
    private static PawnCardLabels current = PawnCardLabels.English;

    public static PawnCardLabels Current
    {
        get
        {
            var active = LanguageDatabase.activeLanguage;
            if (active is null || ReferenceEquals(active, language)) return current;
            var english = PawnCardLabels.English;
            current = new PawnCardLabels
            {
                Temperament = Frame("RWAI_CardTemperament", english.Temperament),
                Speech = Frame("RWAI_CardSpeech", english.Speech),
                Outlook = Frame("RWAI_CardOutlook", english.Outlook),
                Persona = Frame("RWAI_CardPersona", english.Persona),
                Wants = Frame("RWAI_CardWants", english.Wants),
                Fears = Frame("RWAI_CardFears", english.Fears),
                Habit = Frame("RWAI_CardHabit", english.Habit),
                Origin = Frame("RWAI_CardOrigin", english.Origin),
                Saga = Frame("RWAI_CardSaga", english.Saga),
                Memory = Frame("RWAI_CardMemory", english.Memory),
                ListSeparator = TextFrame.Separator(english.ListSeparator, Text("RWAI_CardComma")),
                PhraseSeparator = TextFrame.Separator(english.PhraseSeparator, Text("RWAI_CardSemicolon")),
                FullStop = Text("RWAI_CardFullStop")?.Trim() is { Length: > 0 } stop ? stop : english.FullStop,
            };
            language = active;
            return current;
        }
    }

    private static string Frame(string key, string english) => KeyedText.Frame(key, english);

    private static string? Text(string key) => KeyedText.Text(key);
}

// Keyed strings that go into a prompt rather than onto the screen: a frame is trusted only when it takes the English
// frame's placeholders, and a missing key reads as English's text, or null when neither language has it.
public static class KeyedText
{
    public static string Frame(string key, string english) => TextFrame.Checked(english, Text(key));

    public static string? Text(string key) => key.TryTranslate(out var text) || LanguageDatabase.defaultLanguage?.TryGetTextFromKey(key, out text) == true
        ? text.RawText
        : null;

    // Whether labels set inside a sentence take a lowercase first letter: the game's English labels are lowercase
    // already and its job reports open capitalised; another language keeps the game's casing.
    public static bool LowerLabels => IsDefaultLanguage;

    // Whether the game runs in its default language, English.
    public static bool IsDefaultLanguage => LanguageDatabase.activeLanguage is null || ReferenceEquals(LanguageDatabase.activeLanguage, LanguageDatabase.defaultLanguage);
}
