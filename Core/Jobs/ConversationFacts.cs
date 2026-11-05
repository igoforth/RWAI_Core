using System.Globalization;
using AICore.Conversations;
using AICore.Profiles;

namespace AICore.Jobs;

// One conversation job as the prompt, the shape and the parser see it: each speaker's label (a name two speakers
// share gets its position), the ids the reply's topics may name (the pair's past talks first, then the drawn items
// grouped by speaker), the keys of the changes and of the knowledge asked, and the escalation words offered. Every
// text the job carries is rendered with the job's names (a placeholder the map lacks reads as the name it stored) and
// trimmed, as the server did on receipt.
public sealed class ConversationFacts
{
    public const string Arrow = "→";

    private readonly IReadOnlyDictionary<string, string>? names;

    public ConversationFacts(Job.Conversation job, IReadOnlyDictionary<string, string>? names)
    {
        ArgumentNullException.ThrowIfNull(job);
        Job = job;
        this.names = names;
        var plain = job.Speakers.Select(s => s.Name.Trim()).ToList();
        var shared = plain.GroupBy(name => name, StringComparer.Ordinal).Where(g => g.Skip(1).Any()).Select(g => g.Key).ToHashSet(StringComparer.Ordinal);
        Labels = [.. plain.Select((name, i) => shared.Contains(name) ? $"{name} ({I(i + 1)})" : name)];
        Talked = [.. (job.Talked ?? []).Select(Render)];
        Topics = job.Topics ?? [];
        TopicOrder = [.. Enumerable.Range(0, Topics.Count).OrderBy(i => Topics[i].Speaker)];
        TalkedIds = [.. Enumerable.Range(0, Talked.Count).Select(k => "t" + I(k + 1))];
        TopicIds = [.. Enumerable.Range(0, Topics.Count).Select(k => "t" + I(Talked.Count + k + 1))];
        ItemIds = [.. TalkedIds, .. TopicIds];
        Escalations = [.. job.Trigger.Escalations.Select(ConversationWords.Of)];
        Knows = job.Knows ?? [];
    }

    public Job.Conversation Job { get; }

    public ConversationTrigger Trigger => Job.Trigger;

    public IReadOnlyList<ConversationSpeaker> Speakers => Job.Speakers;

    public IReadOnlyList<string> Labels { get; }

    public IReadOnlyList<string> Talked { get; }

    public IReadOnlyList<TopicOffer> Topics { get; }

    // The job's topic indices in the order the prompt lists them: grouped by speaker, the initiator's first, each
    // speaker's in the order sent. The topic at position k is shown as TopicIds[k].
    public IReadOnlyList<int> TopicOrder { get; }

    public IReadOnlyList<string> TalkedIds { get; }

    public IReadOnlyList<string> TopicIds { get; }

    public IReadOnlyList<string> ItemIds { get; }

    public IReadOnlyList<string> Escalations { get; }

    public IReadOnlyList<KnowsAsk> Knows { get; }

    // Whether the reply chooses an escalation: only when the trigger offers more than one word. With none alone, or the
    // rolled fight alone, the reply has no such field and reads as that word.
    public bool AsksEscalation => Escalations.Count > 1;

    public bool IsRemark => string.Equals(Trigger.Kind, ConversationBuilder.RemarkKind, StringComparison.Ordinal);

    public string Label(int speaker) => Labels[speaker];

    public string SideKey(SideOptions side)
    {
        ArgumentNullException.ThrowIfNull(side);
        return Labels[side.From] + Arrow + Labels[side.To];
    }

    public string KnowsKey(KnowsAsk ask)
    {
        ArgumentNullException.ThrowIfNull(ask);
        return Labels[ask.From] + Arrow + Labels[ask.To];
    }

    public static string Tag(ThoughtRange thought)
    {
        ArgumentNullException.ThrowIfNull(thought);
        return ConversationWords.Of(thought.Thought);
    }

    public string Render(string? text) => text is null ? "" : NameTokens.Render(text, key => names is not null && names.TryGetValue(key, out var name) ? name : null).Trim();

    private static string I(int i) => i.ToString(CultureInfo.InvariantCulture);
}
