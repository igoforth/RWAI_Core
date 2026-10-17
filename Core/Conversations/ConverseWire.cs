using AICore.Conversations;
using System.Text.Json.Serialization;
using AICore.Ledger;

namespace AICore;

// The converse method's wire (CONVERSATION.md 4.1), snake_case like every method. The job's records map here and
// back in one place (ConverseWire), so a change to the server's shape touches this file and nothing else.
//
// params:
//   language, trigger {kind, def, label, tier, severity, seed, about, decision, sides, escalations, fight},
//   speakers [{pawn, name, gender, age, card, situation}] (2 to 6), listeners [{pawn, name, note}], scene, shared,
//   lines {min, max, alternate, max_chars}, names {key: name} (the object the other jobs take)
// trigger.sides is one entry per side, in the order the reply fills them: {from, to, thoughts: [{tag, min, max}]},
// chitchat and none as min = max = 0. trigger.about ({pawn, name, card}), trigger.decision ({question, decider,
// prior, allowed}) and trigger.fight ({prior, floor}, required while social_fight is offered) travel as null when
// absent. escalations always holds "none".
// result: {decision, lines: [{speaker, text}], sides: [{from, to, thought, opinion}] in the params' order, escalation, note}
// A bad param is -32602, a reply that does not parse -32603, a provider failure -32603 with data {code, status}.
public sealed record ConverseParams(
    SupportedLanguage Language,
    ConverseTriggerWire Trigger,
    IReadOnlyList<ConverseSpeakerWire> Speakers,
    IReadOnlyList<ConverseListenerWire> Listeners,
    string Scene,
    string Shared,
    ConverseLinesWire Lines,
    IReadOnlyDictionary<string, string> Names);

public sealed record ConverseTriggerWire(
    string Kind,
    string? Def,
    string Label,
    string Tier,
    int Severity,
    string Seed,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] ConverseAboutWire? About,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] ConverseDecisionWire? Decision,
    IReadOnlyList<ConverseSideWire> Sides,
    IReadOnlyList<string> Escalations,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] ConverseFightWire? Fight);

public sealed record ConverseFightWire(float Prior, float Floor);

public sealed record ConverseAboutWire(int Pawn, string Name, string Card);

public sealed record ConverseDecisionWire(string Question, int Decider, float Prior, IReadOnlyList<string> Allowed);

public sealed record ConverseSideWire(int From, int To, IReadOnlyList<ConverseThoughtWire> Thoughts);

public sealed record ConverseThoughtWire(string Tag, int Min, int Max);

public sealed record ConverseSpeakerWire(int Pawn, string Name, string? Gender, int Age, string Card, string Situation);

public sealed record ConverseListenerWire(int Pawn, string Name, string Note);

public sealed record ConverseLinesWire(int Min, int Max, bool Alternate, int MaxChars);

public sealed record ConverseWireResult(
    string? Decision,
    IReadOnlyList<ConversationLine>? Lines,
    IReadOnlyList<ConversationSide>? Sides,
    string? Escalation,
    string? Note);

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
                trigger.About is { } about ? new ConverseAboutWire(about.Pawn, about.Name, about.Card) : null,
                trigger.Decision is { } ask ? new ConverseDecisionWire(ask.Question, ask.Decider, ask.Prior, ask.Allowed) : null,
                [.. trigger.Sides.Select(Side)],
                [.. trigger.Escalations.Select(ConversationWords.Of)],
                trigger.Fight is { } fight ? new ConverseFightWire(fight.Prior, fight.Floor) : null),
            [.. job.Speakers.Select(s => new ConverseSpeakerWire(s.Pawn, s.Name, s.Gender, s.Age, s.Card, s.Situation))],
            [.. job.Listeners.Select(l => new ConverseListenerWire(l.Pawn, l.Name, l.Note))],
            job.Scene,
            job.Shared,
            new ConverseLinesWire(job.Lines.Min, job.Lines.Max, job.Lines.Alternate, job.Lines.MaxChars),
            Names(job.Names));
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
        return new JobResult.Conversation(job.Key, wire.Decision, wire.Lines ?? [], wire.Sides ?? [], wire.Escalation ?? "none", wire.Note);
    }
}
