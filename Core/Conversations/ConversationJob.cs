using AICore.Ledger;
using AICore.Profiles;

namespace AICore.Conversations;

// The parts of a conversation request (CONVERSATION.md 4.1), as the job carries them; JsonRpcTransport maps them to
// the converse wire. Speakers are indexed from 0, the initiator first; every index in the trigger and the reply
// refers to that order.

// A voiced pawn: its card (PawnCard.Render without the situation, the stable part a model server can cache across
// calls) and its situation apart.
public sealed record ConversationSpeaker(int Pawn, string Name, string? Gender, int Age, string Card, string Situation);

// A pawn in earshot who does not speak, with a short note on what it is doing.
public sealed record ConversationListener(int Pawn, string Name, string Note);

// A pawn talked about who has no voice (the deceased at a funeral): its card only.
public sealed record ConversationAbout(int Pawn, string Name, string Card);

// A consequential outcome the reply decides: the question in plain words, the speaker who decides it, the vanilla
// prior and the answers offered (DecisionOdds.Allowed: already cut by the floor, ceiling and drift guard).
public sealed record ConversationAsk(DecisionKind Kind, string Question, int Decider, float Prior, IReadOnlyList<string> Allowed);

// The vanilla fight chance behind an offered social_fight and its floor; the server drops the word when the prior is
// under the floor, as the mod already did.
public sealed record ConversationFight(float Prior, float Floor);

// What started the conversation: Kind names the trigger family ("interaction" for the chat loop), Def the vanilla
// InteractionDef, Label its label, Seed vanilla's rendered sentence (or the code's own description). Sides are the
// thought choices per side (5.2), empty for a consequential trigger; Escalations the words offered, and Fight the prior
// and floor whenever social_fight is among them.
public sealed record ConversationTrigger(
    string Kind,
    string? Def,
    string Label,
    ConversationTier Tier,
    int Severity,
    string Seed,
    ConversationAbout? About,
    ConversationAsk? Decision,
    IReadOnlyList<SideOptions> Sides,
    IReadOnlyList<ConversationEscalation> Escalations,
    ConversationFight? Fight = null);

// How many lines the reply holds, whether they alternate between the two speakers of a dyad (initiator first), and
// the longest a line may be.
public sealed record LineBounds(int Min, int Max, bool Alternate, int MaxChars)
{
    public const int LineChars = 140;

    public static LineBounds Dyad { get; } = new(2, 4, Alternate: true, LineChars);

    public static LineBounds Monologue { get; } = new(1, 2, Alternate: false, LineChars);

    public static LineBounds Group { get; } = new(3, 6, Alternate: false, LineChars);
}

// A reply's lines checked against the request: speakers that index no speaker are dropped, text is trimmed and held
// to the line length, empty lines go, and at most Max lines are kept.
public static class ConversationLines
{
    public static IReadOnlyList<ConversationLine> Clean(IEnumerable<ConversationLine>? lines, int speakers, LineBounds bounds)
    {
        ArgumentNullException.ThrowIfNull(bounds);
        var kept = new List<ConversationLine>();
        foreach (var line in lines ?? [])
        {
            if (line is null || line.Speaker < 0 || line.Speaker >= speakers) continue;
            var text = string.Join(' ', (line.Text ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            if (text.Length == 0) continue;
            if (text.Length > bounds.MaxChars) text = ProfileText.Clip(text, bounds.MaxChars);
            kept.Add(line with { Text = text });
            if (kept.Count == bounds.Max) break;
        }
        return kept;
    }

    // Lines with their names replaced by placeholders (NameTokens) for the store.
    public static IReadOnlyList<ConversationLine> Tokenize(IEnumerable<ConversationLine> lines, NameSet names)
    {
        ArgumentNullException.ThrowIfNull(lines);
        ArgumentNullException.ThrowIfNull(names);
        return [.. lines.Select(l => l with { Text = names.Tokenize(l.Text) })];
    }
}
