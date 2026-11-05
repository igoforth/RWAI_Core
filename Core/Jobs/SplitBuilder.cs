using System.Globalization;
using AICore.Conversations;
using AICore.Ledger;
using AICore.Profiles;
using AICore.Providers;

namespace AICore.Jobs;

// split_origin: the origin paragraph retold as the Bio tab's two backstory texts, childhood and (for an adult)
// adulthood, adding nothing, and one openness word for each of the paragraph's sentences (TopicText.Sentences,
// numbered in the prompt), saying whom the pawn would tell it. An origin of more sentences than the split judges goes
// unjudged rather than refused.
public sealed class SplitBuilder : IJobBuilder
{
    public const string RequestName = "split_origin";

    // a part cut by its cap keeps its whole sentences when at least this much survives
    public const int MinKeptChars = 120;

    public const int Tokens = 2 * ProfileLimits.MaxOriginPart + 100;

    // each sentence's openness word with its quotes and comma
    public const int TokensPerSentence = 4;

    private static readonly string[] OpennessWords = [.. Enum.GetValues<MemoryOpenness>().Select(MemoryOpennessRules.Word)];

    public StructuredRequest Build(Job job, BuildContext context)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(context);
        var split = (Job.OriginSplit)job;
        var sentences = Sentences(split);
        return new StructuredRequest(RequestName, Prompts.Text(Prompts.Storytelling.Storyteller), Prompt(split, sentences), Shape(split.Facts.Name, split.Facts.Adult, sentences.Count),
            context.Language, Sampling.Factual, Tokens + TokensPerSentence * sentences.Count, StructuredRequest.DefaultTimeout);
    }

    // The origin's sentences the split judges: none when there are more than it takes.
    public static IReadOnlyList<string> Sentences(Job.OriginSplit job)
    {
        ArgumentNullException.ThrowIfNull(job);
        var found = TopicText.Sentences(job.Text);
        return found.Count <= ProfileOpenness.MaxJudgedSentences ? found : [];
    }

    // The childhood text, opening with the pawn's name, for an adult the adulthood text after it, then one openness
    // word per sentence sent (no field when none was).
    public static ReplyShape Shape(string name, bool adult, int sentences)
    {
        var fields = new List<(string, ReplyShape)> { ("childhood", ReplyShape.Named(name, ProfileLimits.MaxOriginPart)) };
        if (adult) fields.Add(("adulthood", ReplyShape.Str(1, ProfileLimits.MaxOriginPart)));
        if (sentences > 0) fields.Add(("open", ReplyShape.Arr(ReplyShape.Enum(OpennessWords), sentences, sentences)));
        return ReplyShape.Obj(fields);
    }

    public static string Prompt(Job.OriginSplit job, IReadOnlyList<string> sentences)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(sentences);
        var facts = job.Facts;
        var name = facts.Name;
        var parts = new List<string> { Prompts.Text(facts.Adult ? Prompts.Storytelling.SplitChildhood : Prompts.Storytelling.SplitChild, name) };
        if (facts.Adult) parts.Add(Prompts.Text(Prompts.Storytelling.SplitAdulthood, name));
        if (sentences.Count > 0)
        {
            var numbered = string.Join('\n', sentences.Select((sentence, i) => $"[{(i + 1).ToString(CultureInfo.InvariantCulture)}] {sentence}"));
            parts.Add(Prompts.Text(Prompts.Storytelling.SplitOpen, sentences.Count, name, numbered));
        }
        return Prompts.Text(Prompts.Storytelling.Split, name, facts.Age, JobText.Gender(facts.Gender), JobText.Traits(facts.Traits), job.Text.Trim(), string.Join('\n', parts));
    }

    public JobResult Parse(string reply, Job job, BuildContext context)
    {
        ArgumentNullException.ThrowIfNull(job);
        var split = (Job.OriginSplit)job;
        var (childhood, adulthood, openness) = ParseReply(reply, split.Facts.Adult, Sentences(split).Count);
        return new JobResult.OriginSplit(split.Pawn, childhood, adulthood, openness);
    }

    // The parts, and the openness words when the reply holds exactly one known word per sentence sent (else null: the
    // mod reads every sentence by its kind).
    public static (string Childhood, string? Adulthood, IReadOnlyList<MemoryOpenness>? Openness) ParseReply(string reply, bool adult, int sentences)
    {
        var data = JobText.Reply(reply, RequestName);
        var childhood = JobText.Text(data, "childhood", ProfileLimits.MaxOriginPart, MinKeptChars, RequestName);
        var adulthood = adult ? JobText.Text(data, "adulthood", ProfileLimits.MaxOriginPart, MinKeptChars, RequestName) : null;
        return (childhood, adulthood, Openness(data, sentences));
    }

    private static IReadOnlyList<MemoryOpenness>? Openness(System.Text.Json.Nodes.JsonObject data, int sentences)
    {
        if (sentences == 0 || data["open"] is not System.Text.Json.Nodes.JsonArray words || words.Count != sentences) return null;
        var parsed = words.Select(w => w is System.Text.Json.Nodes.JsonValue v && v.TryGetValue<string>(out var word) ? MemoryOpennessRules.Parse(word) : null).ToList();
        return parsed.TrueForAll(o => o is not null) ? [.. parsed.Select(o => o!.Value)] : null;
    }
}
