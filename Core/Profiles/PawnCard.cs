using System.Text;

namespace AICore.Profiles;

// The pawn card: what every job that voices a pawn puts into that pawn's system prompt, in a fixed order. The
// persona line (how the pawn acts and speaks), the origin's two parts, the saga oldest first and the memory (what it
// talks about), then the situation, which the caller renders at use time and is not stored. Every part is held to
// its cap here as well, so a card stays near BudgetTokens whatever the rows hold: the table's 1,100 tokens for the
// parts at about 3.5 characters per token, plus the card's own labels.
public static class PawnCard
{
    public const double CharsPerToken = 3.5;
    public const int BudgetTokens = 1150;
    public const int SituationTokens = 250;
    public const int MaxMemoryLength = 600;

    public static string Render(string name, Persona? persona, PawnOrigin? origin, PawnSaga? saga, string? memory, string? situation = null)
    {
        ArgumentNullException.ThrowIfNull(name);
        var text = new StringBuilder();
        text.Append(name);
        if (persona is not null)
        {
            var p = persona.Clipped();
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
        if (origin?.Clipped() is { } o)
        {
            if (o.Childhood.Length > 0) text.Append("Childhood: ").Append(o.Childhood).Append('\n');
            if (o.Adulthood is { Length: > 0 } adulthood) text.Append("Adulthood: ").Append(adulthood).Append('\n');
        }
        var entries = saga?.Entries.OrderBy(e => e.Tick).TakeLast(SagaLimits.MaxEntries).ToList() ?? [];
        if (entries.Count > 0)
        {
            text.Append("Saga:\n");
            foreach (var entry in entries) text.Append("- ").Append(ProfileText.Clip(entry.Text, ProfileLimits.MaxSagaEntry)).Append('\n');
        }
        if (ProfileText.Clip(memory, MaxMemoryLength) is { Length: > 0 } mind) text.Append("Memory: ").Append(mind).Append('\n');
        if (!string.IsNullOrWhiteSpace(situation)) text.Append(situation.Trim()).Append('\n');
        return text.ToString();
    }

    public static int Tokens(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return (int)Math.Ceiling(text.Length / CharsPerToken);
    }
}
