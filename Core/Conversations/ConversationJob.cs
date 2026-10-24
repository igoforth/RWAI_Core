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

// A pawn talked about who has no voice (the deceased at a funeral, the one a remark's event happened to): its card and
// its gender's label in the game's language (null for a pawn without one), so the lines refer to it rightly; who it is
// to the colony (Side, SideWords: "an enemy of the colony, of the Filth Slickers"); and what it did to the speakers or
// the colony's own just before (Did: verb phrases with how long ago, "brought down Lester 2 hours ago", RecentDeeds),
// all in the game's language.
public sealed record ConversationAbout(int Pawn, string Name, string Card, string? Gender = null, string? Side = null, IReadOnlyList<string>? Did = null);

// Something one speaker (an index into the speakers) might bring up, as the prompt shows it: how it is offered
// ("shared, 2 days ago", "a want") and the thing itself, both in the game's language (TopicPool). The server numbers
// the topics t1 on, grouped by speaker, and the reply's used names them back as indices into this list.
public sealed record TopicOffer(int Speaker, string Label, string Text);

// What started the conversation: Kind names the trigger family ("interaction" for the chat loop), Def the vanilla
// InteractionDef, Label its label, Seed vanilla's rendered sentence (or the code's own description). Sides are the
// thought choices per side (5.2), empty for a consequential trigger; Escalations the words offered, and Ending the
// outcome the game already decided (a rolled fight, romance, proposal or breakup, a recruit attempt's result), which the
// prompt states; for a rolled fight Escalations holds it alone. Perceived says, for a remark, how each speaker took in
// the event it reacts to (null for every other trigger).
public sealed record ConversationTrigger(
    string Kind,
    string? Def,
    string Label,
    ConversationTier Tier,
    int Severity,
    string Seed,
    ConversationAbout? About,
    IReadOnlyList<SideOptions> Sides,
    IReadOnlyList<ConversationEscalation> Escalations,
    ConversationEnding? Ending = null,
    IReadOnlyList<PerceivedBy>? Perceived = null);

// How a speaker (an index into the speakers) took in the event it remarks on: saw it happen, only heard it, or felt it
// (a thought about another pawn it just gained: it learned of it, or only now feels what it means).
public sealed record PerceivedBy(int Speaker, bool Saw, bool Felt = false)
{
    public string Sense => Felt ? "felt" : Saw ? "saw" : "heard";
}

// How long the reply runs (CONVERSATION.md 18): Budget characters in all as SituationText.Measure counts them, in Min
// to Max lines, the initiator's first and any speaker's after. The prompt states only the budget; the line counts are
// guard rails the grammar, the schema and Fit hold.
public sealed record LineBounds(int Min, int Max, int Budget)
{
    public const int DyadMinLines = 1;
    public const int MostLines = 8;
    public const int MonologueLines = 2;
    public const int GroupMinLines = 3;

    public static LineBounds Dyad(int budget) => new(DyadMinLines, MostLines, budget);

    // One speaker alone: a line or two.
    public static LineBounds Monologue(int budget) => new(1, MonologueLines, budget);

    // A few gathered: three lines at least, so more than two of them may speak.
    public static LineBounds Group(int budget) => new(GroupMinLines, MostLines, budget);

    // Two remarking on what they just saw: a line each at least, a few words between them.
    public static LineBounds Remark(int budget) => new(2, RemarkRules.PairMaxLines, budget);
}

// A reply's lines checked against the request: speakers that index no speaker are dropped, text is trimmed, empty
// lines go, a thought stays marked true and every other line reads as spoken (null), and Fit holds the rest to the
// bounds.
public static class ConversationLines
{
    // A sentence ends after one of these that no other follows, where a space comes next or the mark is full width.
    private const string LineEnds = ".!?…。！？؟";
    private const string FullWidthEnds = "。！？";

    public static IReadOnlyList<ConversationLine> Clean(IEnumerable<ConversationLine>? lines, int speakers, LineBounds bounds)
    {
        ArgumentNullException.ThrowIfNull(bounds);
        var kept = new List<ConversationLine>();
        foreach (var line in lines ?? [])
        {
            if (line is null || line.Speaker < 0 || line.Speaker >= speakers) continue;
            var text = string.Join(' ', (line.Text ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            if (text.Length == 0) continue;
            kept.Add(line with { Text = text, Thought = line.Thought == true ? true : null });
        }
        return Fit(kept, bounds);
    }

    // The lines held to Max and to the budget, keeping the first line and the last, the close of the exchange (in a
    // fight, the blow); the server's conversation.fit is the same rule, step for step. Past Max, the heaviest line
    // between the first and the last goes, until Max are left. Over the budget, one line before the last is cut back
    // to whole sentences when one cut covers the excess (the cut that removes least); else, while more than Min lines
    // are left, the heaviest line between the first and the last goes; else the heaviest line before the last loses
    // its final sentence, then the last line does; and when no sentence is left to cut, the heaviest line before the
    // last is clipped at a word, the last only once the others are down to an ellipsis.
    public static IReadOnlyList<ConversationLine> Fit(IReadOnlyList<ConversationLine> lines, LineBounds bounds)
    {
        ArgumentNullException.ThrowIfNull(lines);
        ArgumentNullException.ThrowIfNull(bounds);
        var kept = lines.ToList();
        while (kept.Count > bounds.Max) kept.RemoveAt(Heaviest(kept, Enumerable.Range(1, kept.Count - 2)));
        int total;
        while ((total = kept.Sum(l => SituationText.Measure(l.Text))) > bounds.Budget)
        {
            var excess = total - bounds.Budget;
            var before = kept.Count > 1 ? Enumerable.Range(0, kept.Count - 1).ToList() : [0];
            (int Removed, int Index, string Cut)? best = null;
            foreach (var i in before)
            {
                var whole = SituationText.Measure(kept[i].Text);
                foreach (var cut in Shortened(kept[i].Text))
                {
                    var removed = whole - SituationText.Measure(cut);
                    if (removed >= excess && (best is null || removed < best.Value.Removed)) best = (removed, i, cut);
                }
            }
            if (best is { } found)
            {
                kept[found.Index] = kept[found.Index] with { Text = found.Cut };
                continue;
            }
            if (kept.Count > bounds.Min && kept.Count >= 3)
            {
                kept.RemoveAt(Heaviest(kept, Enumerable.Range(1, kept.Count - 2)));
                continue;
            }
            var cuttable = before.Where(i => Shortened(kept[i].Text).Count > 0).ToList();
            if (cuttable.Count == 0 && Shortened(kept[^1].Text).Count > 0) cuttable = [kept.Count - 1];
            if (cuttable.Count > 0)
            {
                var i = Heaviest(kept, cuttable);
                kept[i] = kept[i] with { Text = Shortened(kept[i].Text)[^1] };
                continue;
            }
            var clippable = before.Where(i => SituationText.Measure(kept[i].Text) > 1).ToList();
            if (clippable.Count == 0) clippable = [kept.Count - 1];
            var at = Heaviest(kept, clippable);
            kept[at] = kept[at] with { Text = Clip(kept[at].Text, Math.Max(1, SituationText.Measure(kept[at].Text) - excess)) };
        }
        return kept;
    }

    // The index of the longest line among the indices, the first of equals.
    private static int Heaviest(List<ConversationLine> lines, IEnumerable<int> indices)
    {
        var best = -1;
        foreach (var i in indices)
        {
            if (best < 0 || SituationText.Measure(lines[i].Text) > SituationText.Measure(lines[best].Text)) best = i;
        }
        return best;
    }

    // The text cut back to each of its whole-sentence beginnings, shortest first.
    private static List<string> Shortened(string text)
    {
        var cuts = new List<string>();
        for (var end = 1; end < text.Length; end++)
        {
            var mark = text[end - 1];
            var after = text[end];
            if (!LineEnds.Contains(mark, StringComparison.Ordinal) || LineEnds.Contains(after, StringComparison.Ordinal)) continue;
            if (!char.IsWhiteSpace(after) && !FullWidthEnds.Contains(mark, StringComparison.Ordinal)) continue;
            var cut = text[..end].TrimEnd();
            if (cut.Length > 0) cuts.Add(cut);
        }
        return cuts;
    }

    // The text held to room by measure: cut at a word (when one falls in the second half) and closed with an ellipsis.
    private static string Clip(string text, int room)
    {
        if (SituationText.Measure(text) <= room) return text;
        var size = 0.0;
        var length = 0;
        while (length < text.Length)
        {
            // a surrogate pair is one character, as the server counts it, and weighs its two halves
            var step = char.IsHighSurrogate(text[length]) && length + 1 < text.Length ? 2 : 1;
            var next = size + SituationText.Weight(text[length]) + (step == 2 ? SituationText.Weight(text[length + 1]) : 0);
            if (next > room - 1) break;
            size = next;
            length += step;
        }
        var cut = text[..length];
        var space = cut.LastIndexOf(' ');
        if (space > length / 2) cut = cut[..space];
        return cut.TrimEnd(' ', ',', ';', ':', '、', '，') + "…";
    }

    // Lines with their names replaced by placeholders (NameTokens) for the store.
    public static IReadOnlyList<ConversationLine> Tokenize(IEnumerable<ConversationLine> lines, NameSet names)
    {
        ArgumentNullException.ThrowIfNull(lines);
        ArgumentNullException.ThrowIfNull(names);
        return [.. lines.Select(l => l with { Text = names.Tokenize(l.Text) })];
    }
}
