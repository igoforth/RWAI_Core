using System.Text.Json;
using System.Text.Json.Nodes;
using AICore.Jobs;
using AICore.Ledger;
using AICore.Perception;
using AICore.Providers;

namespace AICore.Tests;

// The consolidation request against the fixtures the Python builder wrote from the same ledger (Fixtures/Jobs/consolidate):
// the prompt word for word, the schema node for node, and the grammar accepting the same replies.
[Collection("Prompts")]
public class ConsolidationBuilderTests : LedgerTest
{
    private static readonly string[] Decoration = ["$schema"];

    private static string Fixture(string folder, string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Jobs", "consolidate", folder, file));

    private static JsonObject Bare(JsonObject schema)
    {
        foreach (var key in Decoration) _ = schema.Remove(key);
        return schema;
    }

    private static long[] Seqs(string folder) => [.. Fixture(folder, "seqs.txt").Split(' ').Select(long.Parse)];

    private static string Tagged(IEnumerable<JsonObject> verdicts, string memory) =>
        new JsonObject { ["events"] = new JsonArray([.. verdicts.Select(v => v.DeepClone())]), ["memory"] = memory }.ToJsonString(ReplyJson);

    private static string Keyed(IEnumerable<JsonObject> verdicts, string memory)
    {
        var events = new JsonObject();
        foreach (var verdict in verdicts)
        {
            var seq = verdict["seq"]!.GetValue<long>().ToString(System.Globalization.CultureInfo.InvariantCulture);
            var copy = (JsonObject)verdict.DeepClone();
            _ = copy.Remove("seq");
            events[seq] = copy;
        }
        return new JsonObject { ["events"] = events, ["memory"] = memory }.ToJsonString(ReplyJson);
    }

    private static readonly JsonSerializerOptions ReplyJson = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static JsonObject Verdict(long seq, int score = 5, string decay = "ordinary", string reason = "saw a friend fall", string? openness = "open")
    {
        var verdict = new JsonObject { ["seq"] = seq, ["reason"] = reason, ["score"] = score, ["decay"] = decay };
        if (openness is not null) verdict["open"] = openness;
        return verdict;
    }

    private (Job.Consolidation Window, Job.Consolidation Rebuild, RawLedger Ledger) Written()
    {
        var w = new RawLedger(OpenFile());
        var seqs = ConsolidationFixture.Write(w);
        return (ConsolidationFixture.WindowJob(seqs, DbPath()), ConsolidationFixture.RebuildJob(seqs, DbPath()), w);
    }

    [Theory]
    [InlineData("window", false)]
    [InlineData("rebuild", true)]
    public void The_request_is_the_servers_word_for_word(string folder, bool rebuild)
    {
        var (window, rebuildJob, w) = Written();
        using (w)
        {
            using var query = w.Query(TimelineChain.Only(ConsolidationFixture.Timeline));
            var job = rebuild ? rebuildJob : window;
            var request = new ConsolidationBuilder().Build(job, new BuildContext(query, ConsolidationFixture.Names, SupportedLanguage.English));

            Assert.Equal(ConsolidationBuilder.RequestName, request.Name);
            Assert.Equal("", request.Instructions);
            Assert.Null(request.Sampling);
            Assert.Equal(Fixture(folder, "prompt.txt"), request.Prompt);
            var expected = Bare((JsonObject)JsonNode.Parse(Fixture(folder, "schema.json"))!);
            var actual = Bare(request.Shape.ToSchema());
            Assert.True(JsonNode.DeepEquals(expected, actual), actual.ToJsonString());
            var seqs = Seqs(folder);
            Assert.Equal(ConsolidationBuilder.TokensPerEvent * seqs.Length + ConsolidationBuilder.TokensForMemory, request.MaxTokens);

            // the grammar's rules are laid out differently; both take the same replies
            var theirs = new GbnfGrammar(Fixture(folder, "grammar.gbnf"));
            var ours = new GbnfGrammar(request.Shape.ToGrammar());
            var good = seqs.Select(seq => Verdict(seq)).ToList();
            foreach (var reply in new[]
            {
                Tagged(good, "Ana saw the raid end and slept badly."),
                Tagged(good, "Bo saw the raid end."),
                Tagged(good.Skip(1), "Ana slept."),
                Tagged([.. good.Take(1), .. good.Skip(2), good[1]], "Ana slept."),
                Tagged(good.Select(v => Verdict(v["seq"]!.GetValue<long>(), 10, "permanent", new string('r', ConsolidationLimits.MaxReasonLength), "private")), "Ana " + new string('m', ConsolidationLimits.MaxMemoryLength - 4)),
                Tagged(good, "Ana " + new string('m', ConsolidationLimits.MaxMemoryLength - 3)),
            })
            {
                Assert.Equal(theirs.Accepts(reply), ours.Accepts(reply));
            }
            Assert.True(ours.Accepts(Tagged(good, "Ana saw the raid end and slept badly.")));
        }
    }

    [Fact]
    public void The_window_keeps_the_most_severe_events_and_the_prompt_names_the_others_once()
    {
        var (window, _, w) = Written();
        using (w)
        {
            using var query = w.Query(TimelineChain.Only(ConsolidationFixture.Timeline));
            var events = ConsolidationBuilder.Window(query, window);
            Assert.Equal(Seqs("window"), events.Select(e => e.Seq));
            Assert.Equal("Gex (male), Bo (male), Mol, Cy, Dee (female)", ConsolidationBuilder.DescribePeople(events, ConsolidationFixture.Ana));
            Assert.Equal("-", ConsolidationBuilder.DescribePeople([], ConsolidationFixture.Ana));
            Assert.Equal("Bo (male), Ana (female)", ConsolidationBuilder.DescribePeople([.. events.Where(e => e.Kind == EventKind.Conversation)], 99));
        }
    }

    [Fact]
    public void A_window_event_line_is_capped_and_tagged_with_its_seq()
    {
        var stored = new StoredEvent(42, "T", 60_000 * 2 + 2_500 * 14, EventKind.Note, 1, EventPayload.Format, new EventPayload.Note(new string('x', 400)).ToJson())
        {
            Pawns = [new EventPawn(7, PawnRole.Witness)],
        };
        var line = ConsolidationBuilder.DescribeWindowEvent(stored, 7);
        Assert.StartsWith("[42] day 3, 14h: note: xxx", line, StringComparison.Ordinal);
        Assert.EndsWith("...", line, StringComparison.Ordinal);
        Assert.Equal(ConsolidationBuilder.MaxEventChars + 5, line.Length);
    }

    [Fact]
    public void Build_needs_a_ledger_and_a_window_with_events()
    {
        var (window, _, w) = Written();
        using (w)
        {
            using var query = w.Query(TimelineChain.Only(ConsolidationFixture.Timeline));
            var builder = new ConsolidationBuilder();
            _ = Assert.Throws<InvalidOperationException>(() => builder.Build(window, new BuildContext(null, null, SupportedLanguage.English)));
            var empty = window with { SinceSeq = window.ThroughSeq };
            _ = Assert.Throws<InvalidOperationException>(() => builder.Build(empty, new BuildContext(query, null, SupportedLanguage.English)));
        }
    }

    [Fact]
    public void Parse_reads_the_window_again_and_answers_for_the_job()
    {
        var (window, _, w) = Written();
        using (w)
        {
            using var query = w.Query(TimelineChain.Only(ConsolidationFixture.Timeline));
            var seqs = Seqs("window");
            var reply = Tagged([Verdict(seqs[0], 9, "lasting", "the raid came", "close"), Verdict(99, 3, "fleeting", "not in the window")], "Ana held the gate.");
            var result = Assert.IsType<JobResult.Consolidation>(new ConsolidationBuilder().Parse(reply, window, new BuildContext(query, ConsolidationFixture.Names, SupportedLanguage.English)));
            Assert.Equal((ConsolidationFixture.Ana, window.ThroughSeq, "Ana held the gate."), (result.Pawn, result.ThroughSeq, result.Memory));
            Assert.Equal([new ScoredEvent(seqs[0], 9, "lasting", "the raid came", "close")], result.Events);
        }
    }

    // --- the grammar and the schema agree (test_schemas.py) -------------------------------------------------------

    private static readonly long[] Three = [12, 3, 40];

    private static readonly JsonObject[] Good = [Verdict(12, 0, "fleeting"), Verdict(3, 10, "permanent"), Verdict(40, 7, "lasting")];

    private const string Memory = "Ana saw the raid end and slept badly.";

    private static (bool Grammar, bool Schema) Agree(IEnumerable<JsonObject> verdicts, string memory)
    {
        var shape = ConsolidationBuilder.Shape(Three, "Ana");
        var grammar = new GbnfGrammar(shape.ToGrammar()).Accepts(Tagged(verdicts, memory));
        var schema = SchemaCheck.Error(shape.ToSchema(), Keyed(verdicts, memory)) is null;
        return (grammar, schema);
    }

    private static JsonObject Without(JsonObject verdict, string key)
    {
        var copy = (JsonObject)verdict.DeepClone();
        _ = copy.Remove(key);
        return copy;
    }

    public static TheoryData<string, JsonObject[], string, bool> Cases => new()
    {
        { "the grammar's own shape", Good, Memory, true },
        { "unicode text", [Verdict(12, reason: "vit en vän falla"), Verdict(3), Verdict(40)], "Ana sov dåligt. Ça ira.", true },
        { "a reason of the full length", [Verdict(12, reason: new string('r', 160)), Verdict(3), Verdict(40)], Memory, true },
        { "a memory of the full length", Good, "Ana " + new string('m', 1200 - 4), true },
        { "every openness word", [Verdict(12, openness: "open"), Verdict(3, openness: "close"), Verdict(40, openness: "private")], Memory, true },
        { "a seq the window does not hold", [Verdict(12), Verdict(3), Verdict(41)], Memory, false },
        { "a missing seq", [Verdict(12), Verdict(3)], Memory, false },
        { "an extra seq", [.. Good, Verdict(99)], Memory, false },
        { "a score over 10", [Verdict(12, 11), Verdict(3), Verdict(40)], Memory, false },
        { "a negative score", [Verdict(12, -1), Verdict(3), Verdict(40)], Memory, false },
        { "a decay class the model made up", [Verdict(12, decay: "forever"), Verdict(3), Verdict(40)], Memory, false },
        { "a decay class in the wrong case", [Verdict(12, decay: "Lasting"), Verdict(3), Verdict(40)], Memory, false },
        { "an empty reason", [Verdict(12, reason: ""), Verdict(3), Verdict(40)], Memory, false },
        { "a reason over the cap", [Verdict(12, reason: new string('r', 161)), Verdict(3), Verdict(40)], Memory, false },
        { "a reason with a line break", [Verdict(12, reason: "two\nlines"), Verdict(3), Verdict(40)], Memory, false },
        { "a reason with a quote", [Verdict(12, reason: "said \"no\""), Verdict(3), Verdict(40)], Memory, false },
        { "a reason with a backslash", [Verdict(12, reason: "a\\b"), Verdict(3), Verdict(40)], Memory, false },
        { "a verdict missing its reason", [Without(Verdict(12), "reason"), Verdict(3), Verdict(40)], Memory, false },
        { "a verdict missing its openness", [Verdict(12, openness: null), Verdict(3), Verdict(40)], Memory, false },
        { "an openness word the model made up", [Verdict(12, openness: "secret"), Verdict(3), Verdict(40)], Memory, false },
        { "an openness word in the wrong case", [Verdict(12, openness: "Open"), Verdict(3), Verdict(40)], Memory, false },
        { "a memory that opens with another name", Good, "Bo saw the raid end.", false },
        { "a memory that is only the name", Good, "Ana", false },
        { "a memory of the name and a space", Good, "Ana ", false },
        { "a memory over the cap", Good, "Ana " + new string('m', 1200 - 3), false },
        { "a memory with a line break", Good, "Ana slept.\nBadly.", false },
        { "an empty memory", Good, "", false },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void The_grammar_and_the_schema_agree(string name, JsonObject[] verdicts, string memory, bool expected)
    {
        Assert.Equal((expected, expected), Agree(verdicts, memory));
        Assert.NotNull(name);
    }

    [Fact]
    public void The_schema_takes_a_verdict_with_an_extra_field_and_a_score_as_text_no_more_than_the_grammar_does()
    {
        var extra = (JsonObject)Verdict(12).DeepClone();
        extra["note"] = "x";
        Assert.Equal((false, false), Agree([extra, Verdict(3), Verdict(40)], Memory));
        var text = (JsonObject)Verdict(12).DeepClone();
        text["score"] = "5";
        Assert.Equal((false, false), Agree([text, Verdict(3), Verdict(40)], Memory));
    }

    [Fact]
    public void The_grammar_fixes_the_order_the_schema_leaves_to_the_keys()
    {
        JsonObject[] reordered = [Good[1], Good[0], Good[2]];
        Assert.Equal((false, true), Agree(reordered, Memory));
        var (fromKeys, keyedMemory) = ConsolidationBuilder.Read(Keyed(reordered, Memory), Three);
        var (fromTags, taggedMemory) = ConsolidationBuilder.Read(Tagged(Good, Memory), Three);
        Assert.Equal([.. fromTags.OrderBy(s => s.Seq)], [.. fromKeys.OrderBy(s => s.Seq)]);
        Assert.Equal(taggedMemory, keyedMemory);
    }

    [Fact]
    public void A_name_with_regex_and_json_characters_is_matched_literally()
    {
        const string name = "Bo \"Tiny\" O'Neil (Jr.)";
        var shape = ConsolidationBuilder.Shape([1], name);
        var schema = shape.ToSchema();
        Assert.Null(SchemaCheck.Error(schema, Keyed([Verdict(1, 1, "fleeting", "x", "close")], name + " slept.")));
        Assert.Contains("memory", SchemaCheck.Error(schema, Keyed([Verdict(1, 1, "fleeting", "x", "close")], "Bo Tiny ONeil Jr slept."))!, StringComparison.Ordinal);
        var grammar = new GbnfGrammar(shape.ToGrammar());
        Assert.True(grammar.Accepts(Tagged([Verdict(1)], name + " slept.")));
        Assert.False(grammar.Accepts(Tagged([Verdict(1)], "Bo slept.")));
        Assert.Equal("a\\.b\\*c", ConsolidationBuilder.RegexLiteral("a.b*c"));
    }

    [Fact]
    public void The_shape_needs_events_and_a_name()
    {
        _ = Assert.Throws<ArgumentException>(() => ConsolidationBuilder.Shape([], "Ana"));
        _ = Assert.Throws<ArgumentException>(() => ConsolidationBuilder.Shape([1], ""));
        Assert.StartsWith("^Ana ", ConsolidationBuilder.Shape(Three, "Ana").ToSchema()["properties"]!["memory"]!["pattern"]!.GetValue<string>(), StringComparison.Ordinal);
    }

    // --- the reply (test_consolidation.py) -------------------------------------------------------------------------

    [Fact]
    public void A_reply_in_the_grammars_shape_parses_and_strays_are_dropped()
    {
        var reply = Tagged(
        [
            Verdict(3, 9, "lasting", " a friend fell ", "private"),
            Verdict(3, 1, "fleeting", "again", null),
            Verdict(99, 5, "ordinary", "not asked", null),
            Verdict(4, 11, "ordinary", "too high", null),
            Verdict(5, 2, "forever", "bad class", null),
        ], " Ana grieves. ");
        var (scored, memory) = ConsolidationBuilder.Read(reply, [3, 4, 5]);
        Assert.Equal([new ScoredEvent(3, 9, "lasting", "a friend fell", "private")], scored);
        Assert.Equal("Ana grieves.", memory);
        _ = Assert.Throws<StructuredReplyException>(() => ConsolidationBuilder.Read("\"not an object\"", [3]));
        _ = Assert.Throws<StructuredReplyException>(() => ConsolidationBuilder.Read("""{"memory":"x"}""", [3]));
        _ = Assert.Throws<StructuredReplyException>(() => ConsolidationBuilder.Read("not json", [3]));
    }

    [Fact]
    public void The_schemas_keyed_shape_parses_to_the_same_verdicts()
    {
        const string keyed = """
            {"events": {"3": {"reason": "a friend fell", "score": 9, "decay": "lasting"}, "99": {"reason": "not asked", "score": 5, "decay": "ordinary"},
            "x": {"reason": "no seq", "score": 5, "decay": "ordinary"}, "4": {"reason": "too high", "score": 11, "decay": "ordinary"}, "5": "not a verdict"},
            "memory": "Ana grieves."}
            """;
        var tagged = Tagged([Verdict(3, 9, "lasting", "a friend fell", null), Verdict(99, 5, "ordinary", "not asked", null), Verdict(4, 11, "ordinary", "too high", null)], "Ana grieves.");
        var (fromTags, taggedMemory) = ConsolidationBuilder.Read(tagged, [3, 4, 5]);
        var (fromKeys, keyedMemory) = ConsolidationBuilder.Read(keyed, [3, 4, 5]);
        Assert.Equal(fromTags, fromKeys);
        Assert.Equal(taggedMemory, keyedMemory);
        Assert.Equal([3L], ConsolidationBuilder.Read(keyed, [3, 4, 5]).Events.Select(s => s.Seq));
    }

    [Fact]
    public void A_memory_cut_by_the_cap_keeps_whole_sentences()
    {
        var first = string.Concat(Enumerable.Repeat("Ana remembers the raid. ", 10));
        var (_, memory) = ConsolidationBuilder.Read(Tagged([], first + "She also remembers the long walk back to the"), []);
        Assert.Equal(first.Trim(), memory);
    }

    [Fact]
    public void A_verdict_without_a_known_openness_word_keeps_its_score_unjudged()
    {
        var reply = Tagged([Verdict(3, 9, "lasting", "a friend fell", "close"), Verdict(4, 2, "fleeting", "a fine meal", null), Verdict(5, 4, "ordinary", "a bad day", "secret")], "Ana grieves.");
        var (scored, _) = ConsolidationBuilder.Read(reply, [3, 4, 5]);
        Assert.Equal([(3L, "close"), (4L, null), (5L, null)], scored.Select(s => (s.Seq, s.Openness)));
    }

    [Fact]
    public void A_score_as_a_fraction_or_a_flag_is_no_score()
    {
        const string reply = """{"events":[{"seq":3,"reason":"x","score":5.0,"decay":"ordinary"},{"seq":4,"reason":"x","score":true,"decay":"ordinary"}],"memory":"Ana."}""";
        Assert.Empty(ConsolidationBuilder.Read(reply, [3, 4]).Events);
    }
}
