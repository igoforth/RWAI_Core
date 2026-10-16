using System.Text;

namespace AICore.Profiles;

// The pawn card: what every job that voices a pawn puts into that pawn's system prompt, in a fixed order. The
// persona line (how the pawn acts and speaks), the origin paragraph, the saga oldest first and the memory (what it
// talks about), then the situation, which the caller renders at use time and is not stored. Every part is held to
// its cap here as well, so a card stays near BudgetTokens whatever the rows hold: the table's 1,100 tokens for the
// parts at about 3.5 characters per token, plus the card's own labels. The parts arrive as stored, names as
// placeholders (NameTokens): names resolves a key to its current name, and a placeholder it does not know reads as the
// name it stored, so a card never carries a placeholder.
public static class PawnCard
{
    public const double CharsPerToken = 3.5;
    public const int BudgetTokens = 1150;
    public const int SituationTokens = 250;
    public const int MaxMemoryLength = 600;

    public static string Render(string name, Persona? persona, PawnOrigin? origin, PawnSaga? saga, string? memory, string? situation = null, Func<string, string?>? names = null)
    {
        ArgumentNullException.ThrowIfNull(name);
        var resolve = names ?? (static _ => null);
        string Fill(string text) => NameTokens.Render(text, resolve);
        // each part is held to its cap after the names are filled in, with room for a longer current name
        string Part(string text, int max) => ProfileText.Fit(Fill(text), max);
        persona = persona is null ? null : persona with
        {
            Temperament = ProfileText.Clip(persona.Temperament, ProfileLimits.MaxPersonaWord),
            Speech = ProfileText.Clip(persona.Speech, ProfileLimits.MaxPersonaWord),
            Outlook = ProfileText.Clip(persona.Outlook, ProfileLimits.MaxPersonaWord),
            Wants = Part(persona.Wants, ProfileLimits.MaxPersonaPhrase),
            Fears = Part(persona.Fears, ProfileLimits.MaxPersonaPhrase),
            Habit = Part(persona.Habit, ProfileLimits.MaxPersonaPhrase),
        };
        var text = new StringBuilder();
        text.Append(name);
        if (persona is not null)
        {
            var p = persona;
            var words = new List<string>();
            if (p.Temperament.Length > 0) words.Add(p.Temperament + " temperament");
            if (p.Speech.Length > 0) words.Add(p.Speech + " speech");
            if (p.Outlook.Length > 0) words.Add(p.Outlook + " outlook");
            if (words.Count > 0) text.Append(": ").AppendJoin(", ", words);
            text.Append('.');
            if (p.Wants.Length > 0) text.Append(" Wants: ").Append(p.Wants).Append('.');
            if (p.Fears.Length > 0) text.Append(" Fears: ").Append(p.Fears).Append('.');
            if (p.Habit.Length > 0) text.Append(" Habit: ").Append(p.Habit).Append('.');
        }
        text.Append('\n');
        if (origin is not null && Part(origin.Text, ProfileLimits.MaxOrigin) is { Length: > 0 } told) text.Append("Origin: ").Append(told).Append('\n');
        var entries = saga?.Entries.OrderBy(e => e.Tick).TakeLast(SagaLimits.MaxEntries).ToList() ?? [];
        if (entries.Count > 0)
        {
            text.Append("Saga:\n");
            foreach (var entry in entries) text.Append("- ").Append(Part(entry.Text, ProfileLimits.MaxSagaEntry)).Append('\n');
        }
        if (memory is not null && Part(memory, MaxMemoryLength) is { Length: > 0 } mind) text.Append("Memory: ").Append(mind).Append('\n');
        if (!string.IsNullOrWhiteSpace(situation)) text.Append(situation.Trim()).Append('\n');
        return text.ToString();
    }

    public static int Tokens(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return (int)Math.Ceiling(text.Length / CharsPerToken);
    }
}
