using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using AICore.Ledger;
using AICore.Perception;
using AICore.Phrasing;
using AICore.Providers;

namespace AICore.Jobs;

// Memory consolidation: one pawn's perceived events, sorted by the model at the pawn's lull. The window and the
// pawn's anchors are read from the open ledger; the prompt asks for one verdict per event (a short reason, a 0-10
// score, a decay class and whom the pawn would tell it) and a condensed memory. The reply's shape is fixed twice over:
// the grammar tags the events with their seqs in order, so the local sampler never copies a number; the schema keys
// them by seq, so a hosted reply carries those seqs and no others; Parse reads either and drops a stray.
// ConsolidationLedger.Apply writes the salience rows and the memory row.
public sealed class ConsolidationBuilder : IJobBuilder
{
    public const string RequestName = "consolidate";

    // What the anchors (the pawn's state rows and top memories) may take of the prompt, in characters.
    public const int AnchorBudgetChars = 2500;

    // One event line in the prompt, in characters; a conversation's carries up to two quoted lines besides its facts.
    public const int MaxEventChars = 200;
    public const int MaxConversationEventChars = Grounding.ConversationLinesChars + 160;

    // The reply: about 48 tokens an event (seq, reason, score, decay, open) and the memory text.
    public const int TokensPerEvent = 64;
    public const int TokensForMemory = 300;

    // The decay classes and the openness words by their wire names, as the ledger numbers them.
    public static IReadOnlyList<string> DecayNames { get; } = ["fleeting", "ordinary", "lasting", "permanent"];

    public static IReadOnlyList<string> OpennessNames { get; } = ["open", "close", "private"];

    private static readonly Regex RegexSpecials = new(@"[\\^$.|?*+()\[\]{}]", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    public StructuredRequest Build(Job job, BuildContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var consolidation = (Job.Consolidation)job;
        var ledger = context.Ledger ?? throw new InvalidOperationException("a consolidation reads the open ledger");
        var events = Window(ledger, consolidation);
        if (events.Count == 0) throw new InvalidOperationException($"the window ({consolidation.SinceSeq}, {consolidation.ThroughSeq}] holds no event of pawn {consolidation.Pawn}");
        var anchors = Grounding.Block(ledger, consolidation.Pawn, budgetChars: AnchorBudgetChars, limit: 0, nowTick: consolidation.NowTick,
            memoryLimit: ConsolidationLimits.AnchorMemories, rebuiltThrough: consolidation.Rebuild ? consolidation.SinceSeq : null, names: context.Names);
        var seqs = events.Select(e => e.Seq).ToList();
        return new StructuredRequest(RequestName, "", Prompt(consolidation, events, anchors, context.Names), Shape(seqs, consolidation.Facts.Name),
            context.Language, null, TokensPerEvent * seqs.Count + TokensForMemory, StructuredRequest.DefaultTimeout);
    }

    public JobResult Parse(string reply, Job job, BuildContext context)
    {
        ArgumentNullException.ThrowIfNull(reply);
        ArgumentNullException.ThrowIfNull(context);
        var consolidation = (Job.Consolidation)job;
        var ledger = context.Ledger ?? throw new InvalidOperationException("a consolidation reads the open ledger");
        var seqs = Window(ledger, consolidation).Select(e => e.Seq).ToList();
        var (events, memory) = Read(reply, seqs);
        return new JobResult.Consolidation(consolidation.Pawn, consolidation.ThroughSeq, events, memory);
    }

    // The window's events, oldest first: the most severe when there are more than the job allows.
    public static IReadOnlyList<StoredEvent> Window(LedgerQuery ledger, Job.Consolidation job)
    {
        ArgumentNullException.ThrowIfNull(ledger);
        ArgumentNullException.ThrowIfNull(job);
        return ledger.WindowEvents(job.Pawn, job.SinceSeq, job.ThroughSeq, Math.Min(job.MaxEvents, ConsolidationLimits.MaxEvents));
    }

    public static string Prompt(Job.Consolidation job, IReadOnlyList<StoredEvent> events, string anchors, IReadOnlyDictionary<string, string>? names)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(events);
        var facts = job.Facts;
        var traits = Prompts.ListComma(facts.Traits);
        return Prompts.Text(Prompts.Consolidation.Consolidate,
            facts.Name, facts.Age, facts.Gender ?? "-", traits.Length > 0 ? traits : "-", facts.Mood, anchors, events.Count,
            string.Join('\n', events.Select(e => DescribeWindowEvent(e, job.Pawn, names))), DescribePeople(events, job.Pawn));
    }

    // "[seq] line": the event as its grounding line, without the list dash, held to the line cap.
    public static string DescribeWindowEvent(StoredEvent stored, int pawn, IReadOnlyDictionary<string, string>? names = null)
    {
        ArgumentNullException.ThrowIfNull(stored);
        var line = Grounding.DescribeEvent(stored, pawn, null, names);
        if (line.StartsWith("- ", StringComparison.Ordinal)) line = line[2..];
        var cap = stored.Kind == EventKind.Conversation ? MaxConversationEventChars : MaxEventChars;
        if (line.Length > cap) line = line[..(cap - 3)].TrimEnd() + "...";
        return "[" + stored.Seq.ToString(CultureInfo.InvariantCulture) + "] " + line;
    }

    // The other pawns the window's events name, each once in order of appearance, with the gender when the ledger has
    // it ("Morg (male), Icamdue (female)"), so the memory refers to them rightly; "-" when there are none.
    public static string DescribePeople(IReadOnlyList<StoredEvent> events, int pawn)
    {
        ArgumentNullException.ThrowIfNull(events);
        var people = new Dictionary<int, PawnRef>();
        var order = new List<int>();
        foreach (var stored in events)
        {
            foreach (var person in People(stored))
            {
                if (person.Id == pawn) continue;
                if (!people.TryGetValue(person.Id, out var known))
                {
                    order.Add(person.Id);
                    people[person.Id] = person;
                }
                else if (known.Gender is null) people[person.Id] = person;
            }
        }
        var listed = Prompts.ListComma(order.Select(id => people[id]).Select(p => p.Gender is { } gender ? $"{p.Name} ({gender})" : p.Name));
        return listed.Length > 0 ? listed : "-";
    }

    // Every pawn a payload names, in field order; a payload this build cannot read names none.
    public static IReadOnlyList<PawnRef> People(StoredEvent stored)
    {
        ArgumentNullException.ThrowIfNull(stored);
        EventPayload? payload;
        try
        {
            payload = stored.Fmt == EventPayload.Format ? stored.DecodePayload() : null;
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
            payload = null;
        }
        return payload switch
        {
            EventPayload.Death death => Some(death.Pawn, death.Killer),
            EventPayload.Downed downed => Some(downed.Pawn, downed.Attacker),
            EventPayload.MentalState mental => Some(mental.Pawn, mental.Other),
            EventPayload.Tale tale => [.. tale.Pawns ?? []],
            EventPayload.Interaction interaction => Some(interaction.Initiator, interaction.Recipient),
            EventPayload.CarriedOff carried => Some(carried.Pawn, carried.Carrier),
            EventPayload.Thought thought => Some(thought.Pawn, thought.Other),
            EventPayload.Conversation conversation => [conversation.Initiator, .. conversation.Speakers ?? [], .. Some(conversation.About)],
            _ => [],
        };
    }

    private static List<PawnRef> Some(params PawnRef?[] refs) => [.. refs.OfType<PawnRef>()];

    // The reply's shape for exactly these events, in this order, then the memory opening with the pawn's name (a forced
    // third-person start keeps a small model from drifting into the first person; the rest counts toward the cap with it).
    public static ReplyShape Shape(IReadOnlyList<long> seqs, string name)
    {
        ArgumentNullException.ThrowIfNull(seqs);
        ArgumentNullException.ThrowIfNull(name);
        if (seqs.Count == 0) throw new ArgumentException("a consolidation shape needs at least one event", nameof(seqs));
        if (name.Length == 0) throw new ArgumentException("a consolidation shape needs the pawn's name", nameof(name));
        return ReplyShape.Obj(
            ("events", ReplyShape.Custom(EventsSchema(seqs), EventsGrammar(seqs), "events")),
            ("memory", ReplyShape.Custom(MemorySchema(name), MemoryGrammar(name), "memory")));
    }

    private static JsonObject EventsSchema(IReadOnlyList<long> seqs)
    {
        var properties = new JsonObject();
        var required = new JsonArray();
        foreach (var seq in seqs)
        {
            var key = seq.ToString(CultureInfo.InvariantCulture);
            properties[key] = Verdict();
            required.Add(key);
        }
        return new JsonObject { ["type"] = "object", ["properties"] = properties, ["required"] = required, ["additionalProperties"] = false };
    }

    private static JsonObject Verdict() => new()
    {
        ["type"] = "object",
        ["properties"] = new JsonObject
        {
            ["reason"] = new JsonObject { ["type"] = "string", ["pattern"] = "^" + CharClass.Text.Pattern + Repeat(1, ConsolidationLimits.MaxReasonLength) + "$" },
            ["score"] = new JsonObject { ["type"] = "integer", ["enum"] = new JsonArray([.. Enumerable.Range(SalienceRow.MinScore, SalienceRow.MaxScore - SalienceRow.MinScore + 1).Select(v => (JsonNode)JsonValue.Create(v))]) },
            ["decay"] = new JsonObject { ["type"] = "string", ["enum"] = new JsonArray([.. DecayNames.Select(d => (JsonNode)JsonValue.Create(d))]) },
            ["open"] = new JsonObject { ["type"] = "string", ["enum"] = new JsonArray([.. OpennessNames.Select(o => (JsonNode)JsonValue.Create(o))]) },
        },
        ["required"] = new JsonArray("reason", "score", "decay", "open"),
        ["additionalProperties"] = false,
    };

    private static JsonObject MemorySchema(string name) =>
        new() { ["type"] = "string", ["pattern"] = "^" + RegexLiteral(name) + " " + CharClass.Text.Pattern + Repeat(1, MemoryChars(name)) + "$" };

    // The events as an array tagged with their seqs in order; char is shared with the memory rule beside it.
    private static string EventsGrammar(IReadOnlyList<long> seqs)
    {
        var rules = new StringBuilder();
        rules.Append("events ::= \"[\" ").Append(string.Join(" \",\" ", seqs.Select((_, i) => "e" + I(i)))).Append(" \"]\"\n");
        for (var i = 0; i < seqs.Count; i++)
        {
            rules.Append('e').Append(I(i)).Append(" ::= ")
                .Append(GrammarWriter.Literal("{\"seq\":" + seqs[i].ToString(CultureInfo.InvariantCulture) + ",\"reason\":\""))
                .Append(" reason ").Append(GrammarWriter.Literal("\",\"score\":")).Append(" score ").Append(GrammarWriter.Literal(",\"decay\":\""))
                .Append(" decay ").Append(GrammarWriter.Literal("\",\"open\":\"")).Append(" open ").Append(GrammarWriter.Literal("\"}")).Append('\n');
        }
        rules.Append("reason ::= char").Append(Repeat(1, ConsolidationLimits.MaxReasonLength)).Append('\n');
        rules.Append("char ::= ").Append(CharClass.Text.Pattern).Append('\n');
        rules.Append("score ::= \"10\" | [0-9]\n");
        rules.Append("decay ::= ").Append(string.Join(" | ", DecayNames.Select(GrammarWriter.Literal))).Append('\n');
        rules.Append("open ::= ").Append(string.Join(" | ", OpennessNames.Select(GrammarWriter.Literal))).Append('\n');
        return rules.ToString();
    }

    private static string MemoryGrammar(string name) =>
        "memory ::= \"\\\"\" " + GrammarWriter.StringLiteral(name) + " \" \" char" + Repeat(1, MemoryChars(name)) + " \"\\\"\"\n";

    private static int MemoryChars(string name) => Math.Max(1, ConsolidationLimits.MaxMemoryLength - name.Length - 1);

    private static string Repeat(int min, int max) => string.Create(CultureInfo.InvariantCulture, $"{{{min},{max}}}");

    private static string I(int i) => i.ToString(CultureInfo.InvariantCulture);

    // The text as a regular expression matching itself, in the syntax JSON Schema and .NET share.
    public static string RegexLiteral(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return RegexSpecials.Replace(text, m => "\\" + m.Value);
    }

    // The verdicts for the given seqs (anything else is dropped) and the memory text, from either reply shape.
    public static (IReadOnlyList<ScoredEvent> Events, string Memory) Read(string reply, IReadOnlyList<long> seqs)
    {
        ArgumentNullException.ThrowIfNull(reply);
        ArgumentNullException.ThrowIfNull(seqs);
        JsonNode? data;
        try
        {
            data = JsonNode.Parse(reply);
        }
        catch (JsonException ex)
        {
            throw new StructuredReplyException("reply is not JSON: " + ex.Message, ex);
        }
        if (data is not JsonObject root || root["events"] is not (JsonArray or JsonObject)) throw new StructuredReplyException("reply has no events");
        var wanted = seqs.ToHashSet();
        var scored = new List<ScoredEvent>();
        foreach (var (seq, item) in Verdicts(root["events"]!))
        {
            if (seq is not { } known || !wanted.Contains(known)) continue;
            if (Int(item["score"]) is not { } score || score is < SalienceRow.MinScore or > SalienceRow.MaxScore) continue;
            var decay = Str(item["decay"]);
            var reason = Str(item["reason"]);
            if (decay is null || !DecayNames.Contains(decay, StringComparer.Ordinal) || reason is null) continue;
            _ = wanted.Remove(known);
            var openness = Str(item["open"]);
            scored.Add(new ScoredEvent(known, (int)score, decay, Clip(reason.Trim(), ConsolidationLimits.MaxReasonLength),
                openness is not null && OpennessNames.Contains(openness, StringComparer.Ordinal) ? openness : null));
        }
        var memory = Str(root["memory"]);
        return (scored, memory is null ? "" : WholeSentences.Keep(Clip(memory.Trim(), ConsolidationLimits.MaxMemoryLength)));
    }

    // Each verdict with the seq it claims: tagged items from the grammar's array, keys from the schema's object.
    private static IEnumerable<(long? Seq, JsonObject Item)> Verdicts(JsonNode events)
    {
        if (events is JsonArray array)
        {
            foreach (var item in array)
                if (item is JsonObject verdict) yield return (Int(verdict["seq"]), verdict);
        }
        else if (events is JsonObject keyed)
        {
            foreach (var (key, item) in keyed)
            {
                if (item is not JsonObject verdict) continue;
                yield return (key.Length > 0 && key.All(char.IsAsciiDigit) && long.TryParse(key, NumberStyles.None, CultureInfo.InvariantCulture, out var seq) ? seq : null, verdict);
            }
        }
    }

    private static long? Int(JsonNode? node) =>
        node is JsonValue value && value.GetValueKind() == JsonValueKind.Number && value.TryGetValue<long>(out var number) ? number : null;

    private static string? Str(JsonNode? node) =>
        node is JsonValue value && value.GetValueKind() == JsonValueKind.String ? value.GetValue<string>() : null;

    private static string Clip(string text, int max) => text.Length <= max ? text : text[..max];
}
