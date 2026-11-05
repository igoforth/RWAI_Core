using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using AICore.Conversations;
using AICore.Ledger;
using AICore.Profiles;
using AICore.Providers;

namespace AICore.Jobs;

// Pawn conversations: what two or more pawns say to each other, and how it leaves them. The job carries everything
// the prompt needs, rendered on the game thread; the request asks once and the reply is read against exactly the
// bounds the job set (CONVERSATION.md 23): the interaction mapped back to speaker indices with each line's kind, the
// changes as sides in the order the job gave them, the escalation chosen or the only word offered, the ids taken up
// as indices into the drawn topics, the gist, and what each asked pair learned. The model never decides an outcome:
// an ending the game rolled is stated as how it ends, and a rolled fight stands whatever the reply says.
public sealed class ConversationBuilder : IJobBuilder
{
    public const string RequestName = "converse";

    // A reaction to an event the speakers saw, heard or felt (CONVERSATION.md 26).
    public const string RemarkKind = "event_remark";

    // Output ceilings (CONVERSATION.md 4.5): the reply's frame (sides, escalation) for a dyad or a group of three or
    // more, each line's speaker and quotes, its text at TextTokensPerChar of the budget (generous enough for a script
    // the local tokenizer splits finely), then the ids, the gist and each asked pair's knowledge.
    public const int DyadFrameTokens = 120;
    public const int GroupFrameTokens = 160;
    public const int LineFrameTokens = 16;
    public const double TextTokensPerChar = 0.6;
    public const int GistTokens = 56;
    public const int UsedTokens = 6;
    public const int KnowsTokens = 80;

    public static TimeSpan ConstrainedTimeout { get; } = TimeSpan.FromSeconds(30);

    public static TimeSpan HostedTimeout { get; } = TimeSpan.FromSeconds(45);

    public StructuredRequest Build(Job job, BuildContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var facts = new ConversationFacts((Job.Conversation)job, context.Names);
        return new StructuredRequest(RequestName, Instructions(facts, context.Language), ConversationPrompt.Build(facts),
            ConversationShape.Build(facts, context.Language), context.Language, Sampling.Dialogue, OutputTokens(facts),
            context.Constrained ? ConstrainedTimeout : HostedTimeout);
    }

    public JobResult Parse(string reply, Job job, BuildContext context)
    {
        ArgumentNullException.ThrowIfNull(reply);
        ArgumentNullException.ThrowIfNull(context);
        var facts = new ConversationFacts((Job.Conversation)job, context.Names);
        var result = ConversationReply.Read(reply, facts);
        return context.Constrained ? ConversationReply.WithTouched(result, facts) : result;
    }

    // The system text: the role, then one definition for each field the reply holds, in the reply's order, with the
    // budget in the language's own characters. The interaction is defined for one speaker alone, a pair, a few gathered
    // (three or more, any of whom may speak after the first), or one or two remarking on what just happened.
    public static string Instructions(ConversationFacts facts, SupportedLanguage language)
    {
        ArgumentNullException.ThrowIfNull(facts);
        var fields = new List<string>();
        if (facts.ItemIds.Count > 0) fields.Add(Prompts.Text(Prompts.Talk.ConverseFieldTopics));
        var budget = SituationText.Stated(facts.Job.Lines.Budget, language);
        var first = facts.Label(0);
        fields.Add((facts.IsRemark, facts.Speakers.Count) switch
        {
            (true, 1) => Prompts.Text(Prompts.Talk.ConverseFieldInteractionRemark, first, budget),
            (true, 2) => Prompts.Text(Prompts.Talk.ConverseFieldInteractionRemarkPair, first, budget),
            (_, 1) => Prompts.Text(Prompts.Talk.ConverseFieldInteractionAlone, budget),
            (_, 2) => Prompts.Text(Prompts.Talk.ConverseFieldInteraction, first, budget),
            _ => Prompts.Text(Prompts.Talk.ConverseFieldInteractionGroup, first, budget),
        });
        if (facts.Trigger.Sides.Count > 0) fields.Add(Prompts.Text(Prompts.Talk.ConverseFieldChanges));
        if (facts.AsksEscalation) fields.Add(Prompts.Text(Prompts.Talk.ConverseFieldEscalation));
        if (facts.Knows.Count > 0) fields.Add(Prompts.Text(Prompts.Talk.ConverseFieldKnows, AcquaintanceLimits.FactChars, AcquaintanceLimits.ImpressionChars));
        fields.Add(Prompts.Text(Prompts.Talk.ConverseFieldGist, Gist.Target));
        return Prompts.Text(Prompts.Talk.ConverseSystem) + "\n\n" + string.Join('\n', fields);
    }

    // The reply's token ceiling: its frame, each line's, the text the budget allows, the ids, the gist and the knowledge.
    public static int OutputTokens(ConversationFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        var frame = facts.Speakers.Count <= 2 ? DyadFrameTokens : GroupFrameTokens;
        var after = GistTokens + UsedTokens * facts.ItemIds.Count + KnowsTokens * facts.Knows.Count;
        return frame + after + LineFrameTokens * facts.Job.Lines.Max + (int)Math.Ceiling(TextTokensPerChar * facts.Job.Lines.Budget);
    }
}

// A conversation's reply read against the job: the lines (the initiator's first, at least Min, held to the bounds by
// ConversationLines.Fit), the sides, the escalation, the ids taken up, the gist and the knowledge. The lines, the
// sides and the escalation are checked and fail the talk when they break the bounds; the topics, the gist and the
// knowledge inform later talks and decide nothing, so a reply may lack them or hold a malformed entry without failing.
public static partial class ConversationReply
{
    // A topic counts as touched by the lines when this share of its content words is said (at least 2 of them, or its
    // only one); a word of fewer than MinWord letters is no content word, and in a script written without spaces each
    // pair of neighbouring characters counts as one.
    public const double TouchedShare = 0.25;
    public const int MinWord = 4;

    // English words of that length that carry no content; another language relies on the length alone.
    private static readonly HashSet<string> FunctionWords = new(
        "that this these those with from they them their there then than have were when what which while would could should about into your just been some more over only also like will said each very much".Split(' '),
        StringComparer.Ordinal);

    [GeneratedRegex(@"\w+", RegexOptions.CultureInvariant, 2000)]
    private static partial Regex Words();

    public static JobResult.Conversation Read(string reply, ConversationFacts facts)
    {
        ArgumentNullException.ThrowIfNull(reply);
        ArgumentNullException.ThrowIfNull(facts);
        JsonNode? data;
        try
        {
            data = JsonNode.Parse(reply);
        }
        catch (JsonException ex)
        {
            throw new StructuredReplyException("reply is not JSON: " + ex.Message, ex);
        }
        if (data is not JsonObject root) throw new StructuredReplyException("reply is not an object");
        return new JobResult.Conversation(facts.Job.Key, Lines(root, facts), Sides(root, facts), Escalation(root, facts), null,
            Used(root, facts), GistOf(root), Knows(root, facts));
    }

    // A reply's line as its visible text and whether it is an unspoken thought: "…" is spoken, *…* thought. Null for a
    // line in neither form or with nothing inside its marks.
    public static (string Text, bool Thought)? SplitLine(string line)
    {
        ArgumentNullException.ThrowIfNull(line);
        var trimmed = line.Trim();
        if (trimmed.Length < 3 || trimmed[0] != trimmed[^1] || trimmed[0] is not (ConversationShape.SpokenMark or ConversationShape.ThoughtMark)) return null;
        var text = Fold(trimmed[1..^1]);
        return text.Length == 0 ? null : (text, trimmed[0] == ConversationShape.ThoughtMark);
    }

    private static IReadOnlyList<ConversationLine> Lines(JsonObject root, ConversationFacts facts)
    {
        if (root["interaction"] is not JsonArray raw) throw new StructuredReplyException("reply has no interaction");
        var read = new List<ConversationLine>();
        foreach (var item in raw)
        {
            var speaker = item is JsonObject o && Str(o["pawn"]) is { } label ? IndexOf(facts.Labels, label) : -1;
            var parts = item is JsonObject obj && Str(obj["line"]) is { } line ? SplitLine(line) : null;
            if (speaker < 0 || parts is not { } found) break;
            read.Add(new ConversationLine(speaker, found.Text, found.Thought ? true : null));
        }
        if (read.Count > 0 && read[0].Speaker != 0) throw new StructuredReplyException($"reply's first line is not the initiator's ({facts.Label(0)})");
        if (read.Count < facts.Job.Lines.Min) throw new StructuredReplyException($"reply has {read.Count} usable lines; at least {facts.Job.Lines.Min} are asked for");
        return ConversationLines.Fit(read, facts.Job.Lines);
    }

    private static List<ConversationSide> Sides(JsonObject root, ConversationFacts facts)
    {
        if (facts.Trigger.Sides.Count == 0) return [];
        if (root["changes"] is not JsonObject raw) throw new StructuredReplyException("reply has no changes");
        var effects = new List<ConversationSide>();
        foreach (var side in facts.Trigger.Sides)
        {
            var key = facts.SideKey(side);
            var item = raw[key] as JsonObject;
            var reaction = item is null ? null : Str(item["reaction"]);
            var thought = side.Thoughts.FirstOrDefault(t => string.Equals(ConversationFacts.Tag(t), reaction, StringComparison.Ordinal));
            var opinion = item is null ? null : Int(item["opinion"]);
            if (thought is null || opinion is not { } value || value < thought.Min || value > thought.Max)
                throw new StructuredReplyException($"reply's change '{key}' is not one of the reactions and ranges offered");
            effects.Add(new ConversationSide(side.From, side.To, ConversationFacts.Tag(thought), (int)value));
        }
        return effects;
    }

    private static string Escalation(JsonObject root, ConversationFacts facts)
    {
        if (!facts.AsksEscalation) return facts.Escalations[0];
        var escalation = Str(root["escalation"]);
        if (escalation is null || !facts.Escalations.Contains(escalation, StringComparer.Ordinal))
            throw new StructuredReplyException($"reply's escalation '{escalation}' was not offered");
        return escalation;
    }

    // The drawn topics the reply says the interaction took up, as indices into the job's topics, each once, in the
    // prompt's order; a past talk's id and an id that was not listed are passed over.
    private static IReadOnlyList<int> Used(JsonObject root, ConversationFacts facts)
    {
        if (root["topics"] is not JsonArray raw) return [];
        var picked = new HashSet<int>();
        foreach (var item in raw)
        {
            var at = Str(item) is { } id ? IndexOf(facts.TopicIds, id) : -1;
            if (at >= 0) _ = picked.Add(facts.TopicOrder[at]);
        }
        return [.. facts.TopicOrder.Where(picked.Contains)];
    }

    private static string? GistOf(JsonObject root)
    {
        if (Str(root["gist"]) is not { } raw) return null;
        var gist = Gist.Fit(raw);
        return gist.Length >= Gist.Min ? gist : null;
    }

    // What each asked pair learned, in the order asked; an entry that is missing or malformed is left out, and one with a
    // fact but no usable impression keeps its fact.
    private static List<KnowsLearned> Knows(JsonObject root, ConversationFacts facts)
    {
        if (facts.Knows.Count == 0 || root["knows"] is not JsonObject raw) return [];
        var found = new List<KnowsLearned>();
        foreach (var ask in facts.Knows)
        {
            if (raw[facts.KnowsKey(ask)] is not JsonObject item) continue;
            var learned = item["learned"] is JsonArray { Count: > 0 } list ? KnowsText(list[0], AcquaintanceLimits.FactChars) : null;
            var impression = KnowsText(item["impression"], AcquaintanceLimits.ImpressionChars);
            if (learned is not null || impression is not null) found.Add(new KnowsLearned(ask.From, ask.To, learned, impression));
        }
        return found;
    }

    private static string? KnowsText(JsonNode? node, int cap)
    {
        if (Str(node) is not { } value) return null;
        var text = Fold(value);
        return text.Length >= AcquaintanceLimits.MinChars && text.Length <= cap ? text : null;
    }

    // The words of the text that carry its content: lowercased words of MinWord letters or more outside skip, and in a
    // script written without spaces each pair of neighbouring characters.
    public static IReadOnlySet<string> ContentWords(string text, IReadOnlySet<string>? skip = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        var words = new HashSet<string>(StringComparer.Ordinal);
#pragma warning disable CA1308 // the words are compared lowered, as the server compared them
        foreach (Match match in Words().Matches(text.ToLowerInvariant()))
#pragma warning restore CA1308
        {
            var word = match.Value;
            foreach (var chunk in Runs(word, unspaced: true))
                for (var i = 0; i < Math.Max(1, chunk.Length - 1); i++) _ = words.Add(chunk.Substring(i, Math.Min(2, chunk.Length - i)));
            foreach (var part in Runs(word, unspaced: false))
                if (part.Length >= MinWord && !part.All(char.IsAsciiDigit)) _ = words.Add(part);
        }
        words.ExceptWith(FunctionWords);
        if (skip is not null) words.ExceptWith(skip);
        return words;
    }

    // The topics whose content the lines say: TouchedShare of a topic's content words (at least 2, or its only one), the
    // speakers' names left out, which every line may hold.
    public static IReadOnlyList<int> Touched(ConversationFacts facts, IEnumerable<ConversationLine> lines)
    {
        ArgumentNullException.ThrowIfNull(facts);
        ArgumentNullException.ThrowIfNull(lines);
        var skip = new HashSet<string>(facts.Speakers.SelectMany(s => ContentWords(s.Name)), StringComparer.Ordinal);
        var said = ContentWords(string.Join(' ', lines.Select(l => l.Text)), skip);
        var found = new List<int>();
        foreach (var index in facts.TopicOrder)
        {
            var words = ContentWords(facts.Topics[index].Text, skip);
            var need = Math.Min(words.Count, Math.Max(2, (int)Math.Ceiling(TouchedShare * words.Count)));
            var hits = words.Count(said.Contains);
            if (words.Count > 0 && hits >= need) found.Add(index);
        }
        return found;
    }

    // Used as the union of what the reply named and what its lines say, in the prompt's order.
    public static JobResult.Conversation WithTouched(JobResult.Conversation result, ConversationFacts facts)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(facts);
        var found = new HashSet<int>(result.Used ?? []);
        found.UnionWith(Touched(facts, result.Lines));
        return result with { Used = [.. facts.TopicOrder.Where(found.Contains)] };
    }

    // The word's runs of unspaced characters, or of every other character, as the server split them.
    private static string[] Runs(string word, bool unspaced)
    {
        var chars = word.Select(c => Unspaced(c) == unspaced ? c : ' ').ToArray();
        return new string(chars).Split(' ', StringSplitOptions.RemoveEmptyEntries);
    }

    private static bool Unspaced(char c) => NameTokens.IsUnspaced(c) && !char.IsSurrogate(c);

    private static string Fold(string text) => string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static int IndexOf(IReadOnlyList<string> values, string value)
    {
        for (var i = 0; i < values.Count; i++)
            if (string.Equals(values[i], value, StringComparison.Ordinal)) return i;
        return -1;
    }

    private static long? Int(JsonNode? node) =>
        node is JsonValue value && value.GetValueKind() == JsonValueKind.Number && value.TryGetValue<long>(out var number) ? number : null;

    private static string? Str(JsonNode? node) =>
        node is JsonValue value && value.GetValueKind() == JsonValueKind.String ? value.GetValue<string>() : null;
}
