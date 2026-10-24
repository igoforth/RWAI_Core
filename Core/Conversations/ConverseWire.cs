using AICore.Conversations;
using System.Text.Json.Serialization;
using AICore.Ledger;

namespace AICore;

// The converse method's wire (CONVERSATION.md 4.1), snake_case like every method. The job's records map here and
// back in one place (ConverseWire), so a change to the server's shape touches this file and nothing else.
//
// params:
//   language, trigger {kind, def, label, tier, severity, seed, about, sides, escalations, ending, perceived},
//   speakers [{pawn, name, gender, age, card, situation}] (2 to 6), listeners [{pawn, name, note}], scene, shared,
//   lines {min, max, budget} (budget: characters in all as SituationText.Measure counts them), names {key: name} (the object the other jobs take),
//   talked [text] (up to 5, newest first: what the pair already talked about, each with how long ago),
//   topics [{speaker, label, text}] (up to 12: what each speaker might bring up; the server numbers them t1 on by speaker),
//   impressions [{from, to, text}] (how one speaker sees another, a fact of the prompt), knows [{from, to}] (the ordered
//   pairs whose knowledge the reply writes: both of a dyad, the initiator's in a group; empty for none)
// trigger.perceived ([{speaker, sense: "saw" | "heard"}]) says how each speaker of a remark took in its event; absent
// for every other trigger.
// trigger.sides is one entry per side, in the order the reply fills them: {from, to, thoughts: [{tag, min, max}]},
// chitchat and none as min = max = 0. trigger.about ({pawn, name, card}) and trigger.ending (the ending the game
// already decided, ConversationWords.Of(ConversationEnding)) travel as null when absent; about.gender is left out when the
// pawn has none, about.side (who it is to the colony) and about.did (what it did to the speakers' people just before,
// verb phrases) when there is nothing to say; an older server ignores both.
// escalations holds "none", or exactly "social_fight" when that is the ending. One speaker alone is a monologue: no
// sides, lines of that speaker only.
// result: {lines: [{speaker, text, thought?}] (thought true on a line the speaker leaves unsaid, absent on speech), sides: [{from, to, thought, opinion}] in the params' order, escalation, note,
//   used: [index into topics] (on the local provider also what the lines say of them), gist (null when the reply had none),
//   knows: [{from, to, learned, impression}] (each asked pair that learned something; either text null when absent)}
// A bad param is -32602, a reply that does not parse -32603, a provider failure -32603 with data {code, status}.
public sealed record ConverseParams(
    SupportedLanguage Language,
    ConverseTriggerWire Trigger,
    IReadOnlyList<ConverseSpeakerWire> Speakers,
    IReadOnlyList<ConverseListenerWire> Listeners,
    string Scene,
    string Shared,
    ConverseLinesWire Lines,
    IReadOnlyDictionary<string, string> Names,
    IReadOnlyList<string> Talked,
    IReadOnlyList<ConverseTopicWire> Topics,
    IReadOnlyList<ConverseImpressionWire> Impressions,
    IReadOnlyList<ConversePairWire> Knows);

public sealed record ConverseTriggerWire(
    string Kind,
    string? Def,
    string Label,
    string Tier,
    int Severity,
    string Seed,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] ConverseAboutWire? About,
    IReadOnlyList<ConverseSideWire> Sides,
    IReadOnlyList<string> Escalations,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? Ending,
    IReadOnlyList<ConversePerceivedWire>? Perceived = null);

public sealed record ConversePerceivedWire(int Speaker, string Sense);

public sealed record ConverseAboutWire(int Pawn, string Name, string Card, string? Gender = null, string? Side = null, IReadOnlyList<string>? Did = null);

public sealed record ConverseSideWire(int From, int To, IReadOnlyList<ConverseThoughtWire> Thoughts);

public sealed record ConverseThoughtWire(string Tag, int Min, int Max);

public sealed record ConverseSpeakerWire(int Pawn, string Name, string? Gender, int Age, string Card, string Situation);

public sealed record ConverseListenerWire(int Pawn, string Name, string Note);

public sealed record ConverseLinesWire(int Min, int Max, int Budget);

public sealed record ConverseTopicWire(int Speaker, string Label, string Text);

public sealed record ConverseImpressionWire(int From, int To, string Text);

public sealed record ConversePairWire(int From, int To);

public sealed record ConverseKnowsWire(int From, int To, string? Learned, string? Impression);

public sealed record ConverseWireResult(
    IReadOnlyList<ConversationLine>? Lines,
    IReadOnlyList<ConversationSide>? Sides,
    string? Escalation,
    string? Note,
    IReadOnlyList<int>? Used = null,
    string? Gist = null,
    IReadOnlyList<ConverseKnowsWire>? Knows = null);

public static class ConverseWire
{
    public const string Method = "converse";

    public static ConverseParams Params(Job.Conversation job, SupportedLanguage language)
    {
        ArgumentNullException.ThrowIfNull(job);
        var trigger = job.Trigger;
        return new ConverseParams(
            language,
            new ConverseTriggerWire(
                trigger.Kind,
                trigger.Def,
                trigger.Label,
                ConversationWords.Of(trigger.Tier),
                trigger.Severity,
                trigger.Seed,
                trigger.About is { } about ? new ConverseAboutWire(about.Pawn, about.Name, about.Card, about.Gender, about.Side, about.Did is { Count: > 0 } did ? did : null) : null,
                [.. trigger.Sides.Select(Side)],
                [.. trigger.Escalations.Select(ConversationWords.Of)],
                trigger.Ending is { } ending ? ConversationWords.Of(ending) : null,
                trigger.Perceived is { Count: > 0 } perceived ? [.. perceived.Select(p => new ConversePerceivedWire(p.Speaker, p.Sense))] : null),
            [.. job.Speakers.Select(s => new ConverseSpeakerWire(s.Pawn, s.Name, s.Gender, s.Age, s.Card, s.Situation))],
            [.. job.Listeners.Select(l => new ConverseListenerWire(l.Pawn, l.Name, l.Note))],
            job.Scene,
            job.Shared,
            new ConverseLinesWire(job.Lines.Min, job.Lines.Max, job.Lines.Budget),
            Names(job.Names),
            job.Talked ?? [],
            [.. (job.Topics ?? []).Select(t => new ConverseTopicWire(t.Speaker, t.Label, t.Text))],
            [.. (job.Impressions ?? []).Select(i => new ConverseImpressionWire(i.From, i.To, i.Text))],
            [.. (job.Knows ?? []).Select(k => new ConversePairWire(k.From, k.To))]);
    }

    // The first name a key has wins, as NameSet keeps the job's own pawn first.
    private static Dictionary<string, string> Names(IEnumerable<Profiles.NamedText> names)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var name in names) _ = map.TryAdd(name.Key, name.Name);
        return map;
    }

    private static ConverseSideWire Side(SideOptions side) =>
        new(side.From, side.To, [.. side.Thoughts.Select(t => new ConverseThoughtWire(ConversationWords.Of(t.Thought), t.Min, t.Max))]);

    public static JobResult.Conversation Result(Job.Conversation job, ConverseWireResult wire)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(wire);
        var offered = job.Topics?.Count ?? 0;
        IReadOnlyList<int> used = [.. (wire.Used ?? []).Where(i => i >= 0 && i < offered).Distinct()];
        // only what was asked, once a pair
        var asked = (job.Knows ?? []).ToHashSet();
        var knows = (wire.Knows ?? [])
            .Where(k => k is not null && asked.Contains(new KnowsAsk(k.From, k.To)))
            .DistinctBy(k => (k.From, k.To))
            .Select(k => new KnowsLearned(k.From, k.To, k.Learned, k.Impression))
            .ToList();
        return new JobResult.Conversation(job.Key, wire.Lines ?? [], wire.Sides ?? [], wire.Escalation ?? "none", wire.Note, used,
            string.IsNullOrWhiteSpace(wire.Gist) ? null : wire.Gist.Trim(), knows);
    }
}
