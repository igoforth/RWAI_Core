using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using AICore.Conversations;
using AICore.Jobs;
using AICore.Ledger;
using AICore.Providers;

namespace AICore.Tests;

// The conversation request against the fixtures the Python builder wrote for the same jobs (Fixtures/Jobs/converse): the
// instructions and the prompt word for word, the schema node for node, the token ceiling, and the grammar accepting
// the same replies as the server's; then the server's own cases for the shape and the reply, ported.
[Collection("Prompts")]
public class ConversationBuilderTests : IDisposable
{
    private const string GistText = "Ada's table manners at supper";

    private static readonly JsonSerializerOptions ReplyJson = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static readonly Job.Conversation Insult = ConversationFixtures.Insult();

    private static readonly JsonObject GoodSides = new()
    {
        ["Bo→Ada"] = Change("insulted", -12),
        ["Ada→Bo"] = Change("none", 0),
    };

    public void Dispose()
    {
        Prompts.Lookup = static _ => null;
        GC.SuppressFinalize(this);
    }

    private static string Fixture(string folder, string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Jobs", "converse", folder, file));

    private static ConversationFacts Facts(Job.Conversation job) => new(job, ConversationFixtures.Names(job));

    private static BuildContext Context(bool constrained = false, SupportedLanguage language = SupportedLanguage.English) => new(null, null, language, constrained);

    private static StructuredRequest Build(Job.Conversation job, bool constrained = false, SupportedLanguage language = SupportedLanguage.English) =>
        new ConversationBuilder().Build(job, Context(constrained, language) with { Names = ConversationFixtures.Names(job) });

    private static JobResult.Conversation Parse(Job.Conversation job, JsonNode reply, bool constrained = false) =>
        Assert.IsType<JobResult.Conversation>(new ConversationBuilder().Parse(reply.ToJsonString(ReplyJson), job, Context(constrained) with { Names = ConversationFixtures.Names(job) }));

    private static string Prompt(Job.Conversation job) => ConversationPrompt.Build(Facts(job));

    private static string Instructions(Job.Conversation job) => ConversationBuilder.Instructions(Facts(job), SupportedLanguage.English);

    private static JsonObject Schema(Job.Conversation job) => ConversationShape.Build(Facts(job), SupportedLanguage.English).ToSchema();

    private static string Grammar(Job.Conversation job, SupportedLanguage language = SupportedLanguage.English) => ConversationShape.Build(Facts(job), language).ToGrammar();

    private static IEnumerable<string> Properties(JsonObject schema) => ((JsonObject)schema["properties"]!).Select(p => p.Key);

    private static JsonObject Change(string reaction, int opinion) => new() { ["reaction"] = reaction, ["opinion"] = opinion };

    private static JsonObject Spoken(string pawn, string text) => new() { ["pawn"] = pawn, ["line"] = text[0] is '"' or '*' ? text : "\"" + text + "\"" };

    private static JsonArray Said(params string[] texts) => new([.. texts.Select((text, i) => (JsonNode)Spoken(i % 2 == 0 ? "Ada" : "Bo", text))]);

    private static JsonArray RoundOf(params (string Pawn, string Text)[] lines) => new([.. lines.Select(l => (JsonNode)Spoken(l.Pawn, l.Text))]);

    // A reply in the schema's order: topics (when given), the interaction, the changes, the escalation (null leaves it
    // out) and the gist (null leaves it out).
    private static JsonObject Exchange(JsonArray? lines = null, JsonObject? sides = null, string? escalation = "none", string? gist = GistText, JsonArray? used = null, bool changes = true)
    {
        var reply = new JsonObject();
        if (used is not null) reply["topics"] = used;
        reply["interaction"] = lines is null ? Said("You eat like a pig.", "Say that again!") : (JsonArray)lines.DeepClone();
        if (changes) reply["changes"] = (JsonObject)(sides ?? GoodSides).DeepClone();
        if (escalation is not null) reply["escalation"] = escalation;
        if (gist is not null) reply["gist"] = gist;
        return reply;
    }

    private static JsonObject Bare(JsonArray lines, string? gist = GistText) => Exchange(lines, escalation: null, gist: gist, changes: false);

    private static JsonObject Sides(params (string Key, string Reaction, int Opinion)[] sides)
    {
        var all = (JsonObject)GoodSides.DeepClone();
        foreach (var (key, reaction, opinion) in sides) all[key] = Change(reaction, opinion);
        return all;
    }

    private static (bool Grammar, bool Schema) Agree(Job.Conversation job, JsonObject data, SupportedLanguage language = SupportedLanguage.English)
    {
        var shape = ConversationShape.Build(Facts(job), language);
        return (new GbnfGrammar(shape.ToGrammar()).Accepts(data.ToJsonString(ReplyJson)), SchemaCheck.Error(shape.ToSchema(), data.ToJsonString(ReplyJson)) is null);
    }

    // --- the golden fixtures ------------------------------------------------------------------------------------------

    public static TheoryData<string> Golden
    {
        get
        {
            var data = new TheoryData<string>();
            foreach (var name in ConversationFixtures.Cases.Keys) data.Add(name);
            return data;
        }
    }

    [Theory]
    [MemberData(nameof(Golden))]
    public void The_request_is_the_servers_word_for_word(string name)
    {
        var job = ConversationFixtures.Cases[name]();
        var request = Build(job);

        Assert.Equal(ConversationBuilder.RequestName, request.Name);
        Assert.Same(Sampling.Dialogue, request.Sampling);
        Assert.Equal(Fixture(name, "instructions.txt"), request.Instructions);
        Assert.Equal(Fixture(name, "prompt.txt"), request.Prompt);
        Assert.Equal(int.Parse(Fixture(name, "tokens.txt"), System.Globalization.CultureInfo.InvariantCulture), request.MaxTokens);
        var expected = (JsonObject)JsonNode.Parse(Fixture(name, "schema.json"))!;
        var actual = request.Shape.ToSchema();
        _ = expected.Remove("$schema");
        _ = actual.Remove("$schema");
        Assert.True(JsonNode.DeepEquals(expected, actual), actual.ToJsonString());
        AssertGrammarParity(name, job, request.Shape.ToGrammar());
    }

    // The grammar's rules are laid out differently from the server's; both take the same replies.
    private static void AssertGrammarParity(string name, Job.Conversation job, string grammar)
    {
        var theirs = new GbnfGrammar(Fixture(name, "grammar.gbnf"));
        var ours = new GbnfGrammar(grammar);
        var good = GoodReply(job);
        Assert.True(theirs.Accepts(good.ToJsonString(ReplyJson)), good.ToJsonString(ReplyJson));
        foreach (var sample in Samples(job, good))
        {
            var text = sample.ToJsonString(ReplyJson);
            Assert.True(theirs.Accepts(text) == ours.Accepts(text), text);
        }
    }

    // A reply the job's shape takes: the first speaker opens aloud, then others follow up to Min lines; every side its
    // first reaction at its lowest opinion; the first escalation word when there is a choice; nothing learned.
    private static JsonObject GoodReply(Job.Conversation job)
    {
        var facts = Facts(job);
        var reply = new JsonObject();
        if (facts.ItemIds.Count > 0) reply["topics"] = new JsonArray(facts.ItemIds[0]);
        var lines = new JsonArray(Spoken(facts.Labels[0], "Hello there."));
        for (var i = 1; i < Math.Max(2, job.Lines.Min); i++) lines.Add(Spoken(facts.Labels[i % facts.Labels.Count], i % 2 == 0 ? "*Not again.*" : "What now?"));
        if (lines.Count > job.Lines.Max) lines.RemoveAt(lines.Count - 1);
        reply["interaction"] = lines;
        if (job.Trigger.Sides.Count > 0)
        {
            var changes = new JsonObject();
            foreach (var side in job.Trigger.Sides) changes[facts.SideKey(side)] = Change(ConversationFacts.Tag(side.Thoughts[0]), side.Thoughts[0].Min);
            reply["changes"] = changes;
        }
        if (facts.AsksEscalation) reply["escalation"] = facts.Escalations[0];
        if (facts.Knows.Count > 0)
        {
            var knows = new JsonObject();
            foreach (var ask in facts.Knows) knows[facts.KnowsKey(ask)] = new JsonObject { ["learned"] = new JsonArray(), ["impression"] = "Steady as ever." };
            reply["knows"] = knows;
        }
        reply["gist"] = GistText;
        return reply;
    }

    private static IEnumerable<JsonObject> Samples(Job.Conversation job, JsonObject good)
    {
        var facts = Facts(job);
        yield return good;
        yield return With(good, r => _ = r.Remove("gist"));
        yield return With(good, r => r["gist"] = new string('g', Gist.Max + 1));
        yield return With(good, r => ((JsonArray)r["interaction"]!).Add(Spoken("Zed", "Hush.")));
        yield return With(good, r => ((JsonArray)r["interaction"]!)[0] = Spoken(facts.Labels[0], "*Thinking first.*"));
        yield return With(good, r => ((JsonArray)r["interaction"]!)[0] = Spoken(facts.Labels[0], new string('a', job.Lines.Budget + 1)));
        yield return With(good, r => ((JsonArray)r["interaction"]!)[0] = Spoken(facts.Labels[0], new string('a', job.Lines.Budget - 20 * (Math.Max(2, job.Lines.Min) - 1))));
        yield return With(good, r => r["escalation"] = "social_fight");
        yield return With(good, r => r["topics"] = new JsonArray("t9"));
        yield return With(good, r => r["changes"] = new JsonObject { ["Zed→Ada"] = Change("none", 0) });
        yield return With(good, r => r["knows"] = new JsonObject());
        for (var n = 0; n < 9; n++)
        {
            var count = n + 1;
            yield return With(good, r =>
            {
                var lines = new JsonArray(Spoken(facts.Labels[0], "One."));
                for (var i = 1; i < count; i++) lines.Add(Spoken(facts.Labels[i % facts.Labels.Count], "And another one here."));
                r["interaction"] = lines;
            });
        }
    }

    private static JsonObject With(JsonObject reply, Action<JsonObject> change)
    {
        var copy = (JsonObject)reply.DeepClone();
        change(copy);
        return copy;
    }

    [Fact]
    public void A_chinese_prompt_states_the_budget_in_its_own_characters_and_the_grammar_counts_them_by_weight()
    {
        Prompts.Lookup = Keyed("ChineseSimplified");
        var request = Build(Insult, language: SupportedLanguage.ChineseSimplified);
        Assert.Equal(Fixture("chinese", "instructions.txt"), request.Instructions);
        Assert.Equal(Fixture("chinese", "prompt.txt"), request.Prompt);
        Assert.Contains("144", request.Instructions, StringComparison.Ordinal);
        Assert.DoesNotContain("360", request.Instructions, StringComparison.Ordinal);
        Assert.Contains("Ada", request.Instructions, StringComparison.Ordinal);
        var theirs = new GbnfGrammar(Fixture("chinese", "grammar.gbnf"));
        var ours = new GbnfGrammar(request.Shape.ToGrammar());
        // 360 by weight is 144 Han, 18 units of 8
        var within = Exchange(Said(new string('你', 71) + "。", new string('好', 71) + "。")).ToJsonString(ReplyJson);
        var over = Exchange(Said(new string('你', 72) + "。", new string('好', 72) + "。")).ToJsonString(ReplyJson);
        Assert.True(ours.Accepts(within) && theirs.Accepts(within));
        Assert.False(ours.Accepts(over) || theirs.Accepts(over));
        Assert.True(new GbnfGrammar(Grammar(Insult)).Accepts(over));
        Assert.Equal(8, ConversationShape.UnitCharsFor(SupportedLanguage.ChineseSimplified));
        Assert.Equal(20, ConversationShape.UnitCharsFor(SupportedLanguage.German));
    }

    private static Func<string, string?> Keyed(string language)
    {
        string? path = null;
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null && path is null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "Languages", language, "Keyed", "Prompts.xml");
            if (File.Exists(candidate)) path = candidate;
        }
        Assert.NotNull(path);
        var texts = XDocument.Load(path).Root!.Elements().ToDictionary(e => e.Name.LocalName, e => e.Value.Replace("\\n", "\n", StringComparison.Ordinal), StringComparer.Ordinal);
        return key => texts.GetValueOrDefault(key);
    }

    [Fact]
    public void The_timeout_follows_the_provider_and_the_touched_topics_the_grammar_path()
    {
        Assert.Equal(ConversationBuilder.ConstrainedTimeout, Build(Insult, constrained: true).Timeout);
        Assert.Equal(ConversationBuilder.HostedTimeout, Build(Insult).Timeout);
        var topical = ConversationFixtures.Topical();
        var reply = Exchange(Said("Remember the raid? You carried me inside.", "Hm."), used: new JsonArray("t3"));
        Assert.Equal([0], Parse(topical, reply).Used);
        Assert.Equal([1, 0], Parse(topical, reply, constrained: true).Used);
    }

    // --- the grammar and the schema agree (test_schemas.py) -------------------------------------------------------

    public static TheoryData<string, JsonObject, bool> ConverseCases => new()
    {
        { "the grammar's own shape", Exchange(), true },
        { "four lines", Exchange(Said("You eat like a pig.", "Say that again!", "Gladly. Pig.", "Enough…")), true },
        { "eight lines", Exchange(Said([.. Enumerable.Range(0, 8).Select(i => $"Line {i}.")])), true },
        { "a long line and a one-word answer", Exchange(Said(new string('a', 299) + ".", "Fine!")), true },
        { "unicode lines and their own marks", Exchange(Said("Du isst wie ein Schwein.", "黙れ。")), true },
        { "an Arabic question", Exchange(Said("لماذا تقول هذا؟", "Because.")), true },
        { "a line without a closing mark", Exchange(Said("You eat like a pig", "Say that again")), true },
        { "a thought between the spoken lines", Exchange(Said("You eat like a pig.", "*Not again.*", "Pig.")), true },
        { "a closing thought", Exchange(Said("You eat like a pig.", "*Breathe.*")), true },
        { "the other thought at the edge of its range", Exchange(sides: Sides(("Bo→Ada", "slighted", -5))), true },
        { "a cold shoulder", Exchange(escalation: "cold_shoulder"), true },
        { "a social fight the roll did not start", Exchange(escalation: "social_fight"), false },
        { "no escalation when there is a choice of one", Exchange(escalation: null), false },
        { "one line under a least of two", Exchange(Said("You eat like a pig.")), false },
        { "no lines", Exchange([]), false },
        { "nine lines", Exchange(Said([.. Enumerable.Range(0, 9).Select(i => $"Line {i}.")])), false },
        { "a line longer than the whole budget", Exchange(Said(new string('a', 360) + ".", "Fine!")), false },
        { "a line without its marks", Exchange(new JsonArray(new JsonObject { ["pawn"] = "Ada", ["line"] = "You eat like a pig." }, Spoken("Bo", "Fine!"))), false },
        { "a line between mismatched marks", Exchange(Said("\"You eat like a pig.*", "Fine!")), false },
        { "a line between typographic quotes", Exchange(new JsonArray(new JsonObject { ["pawn"] = "Ada", ["line"] = "“You eat like a pig.”" }, Spoken("Bo", "Fine!"))), false },
        { "an empty line", Exchange(Said("\"\"", "Say that again!")), false },
        { "an empty thought", Exchange(Said("**", "Say that again!")), false },
        { "a line with a quote inside", Exchange(Said("\"He said \"pig\".\"", "Fine!")), false },
        { "a line with an asterisk inside", Exchange(Said("\"You *pig*.\"", "Fine!")), false },
        { "a line with a line break", Exchange(Said("You eat.\nLike a pig.", "Fine!")), false },
        { "a speaker who is not in the conversation", Exchange(new JsonArray(Spoken("Cy", "Hush."), Spoken("Bo", "y."))), false },
        { "a line with an extra field", Exchange(new JsonArray(With(Spoken("Ada", "You pig."), l => l["tone"] = "angry"), Spoken("Bo", "Fine!"))), false },
        { "the old shape of a line", Exchange(new JsonArray(new JsonObject { ["speaker"] = "Ada", ["text"] = "You pig." })), false },
        { "an opinion outside the reaction's range", Exchange(sides: Sides(("Bo→Ada", "insulted", -4))), false },
        { "an opinion in the other reaction's range", Exchange(sides: Sides(("Ada→Bo", "slighted", -5))), false },
        { "a reaction not offered for the pair", Exchange(sides: Sides(("Ada→Bo", "insulted", -5))), false },
        { "a reaction named as a thought", Exchange(sides: With(GoodSides, s => s["Ada→Bo"] = new JsonObject { ["thought"] = "none", ["opinion"] = 0 })), false },
        { "a change missing", Exchange(sides: new JsonObject { ["Bo→Ada"] = Change("insulted", -12) }), false },
        { "a change not asked for", Exchange(sides: Sides(("Cy→Ada", "none", 0))), false },
        { "an opinion as text", Exchange(sides: With(GoodSides, s => s["Ada→Bo"] = new JsonObject { ["reaction"] = "none", ["opinion"] = "0" })), false },
        { "an escalation the trigger has no word for", Exchange(escalation: "murder"), false },
        { "a decision", With(Exchange(), r => r["decision"] = "yes"), false },
        { "a gist in another script", Exchange(gist: "アダの食べ方"), true },
        { "a gist at its cap", Exchange(gist: new string('g', Gist.Max)), true },
        { "a gist with an asterisk", Exchange(gist: "the *pig* at supper"), true },
        { "no gist", Exchange(gist: null), false },
        { "a gist too short", Exchange(gist: "ok"), false },
        { "a gist past its cap", Exchange(gist: new string('g', Gist.Max + 1)), false },
        { "a gist with a quote", Exchange(gist: "the word \"pig\""), false },
        { "topics when nothing was listed", Exchange(used: []), false },
    };

    [Theory]
    [MemberData(nameof(ConverseCases))]
    public void The_conversation_grammar_and_schema_agree(string name, JsonObject data, bool expected)
    {
        Assert.Equal((expected, expected), Agree(Insult, data));
        Assert.NotNull(name);
    }

    public static TheoryData<string, JsonObject, bool> SidelessCases => new()
    {
        { "the interaction and the gist", Bare(Said("Will you?", "No.")), true },
        { "an escalation when there is no choice of one", With(Bare(Said("Will you?", "No.")), r => r["escalation"] = "none"), false },
        { "changes when none are offered", new JsonObject { ["interaction"] = Said("Will you?", "No."), ["changes"] = new JsonObject(), ["gist"] = GistText }, false },
        { "a decision", With(Bare(Said("Will you?", "No.")), r => r["decision"] = "no"), false },
    };

    [Theory]
    [MemberData(nameof(SidelessCases))]
    public void A_conversation_without_sides_and_a_rolled_outcome_agree_and_take_no_decision(string name, JsonObject data, bool expected)
    {
        Assert.Equal((expected, expected), Agree(ConversationFixtures.Sideless(), data));
        Assert.Equal((expected, expected), Agree(ConversationFixtures.Rolled(), data));
        Assert.NotNull(name);
    }

    [Fact]
    public void A_reply_without_a_choice_of_escalation_reads_as_the_only_word()
    {
        Assert.Equal("none", Parse(ConversationFixtures.Sideless(), Bare(Said("Will you?", "No."))).Escalation);
    }

    private static readonly JsonArray Alone = new(Spoken("Ada", "\"Leave me be.\""));

    public static TheoryData<string, JsonObject, bool> MonologueCases => new()
    {
        { "one line", Bare(Alone), true },
        { "two lines", Bare(new JsonArray(Spoken("Ada", "Leave me be."), Spoken("Ada", "Leave me be."))), true },
        { "a line and a thought", Bare(new JsonArray(Spoken("Ada", "Leave me be."), Spoken("Ada", "*Not now.*"))), true },
        { "three lines", Bare(new JsonArray(Spoken("Ada", "Leave me be."), Spoken("Ada", "Leave me be."), Spoken("Ada", "Leave me be."))), false },
        { "a second voice", Bare(new JsonArray(Spoken("Ada", "Leave me be."), Spoken("Bo", "Fine."))), false },
        { "changes", new JsonObject { ["interaction"] = new JsonArray(Spoken("Ada", "Leave me be.")), ["changes"] = new JsonObject(), ["gist"] = GistText }, false },
    };

    [Theory]
    [MemberData(nameof(MonologueCases))]
    public void A_monologues_grammar_and_schema_agree(string name, JsonObject data, bool expected)
    {
        Assert.Equal((expected, expected), Agree(ConversationFixtures.Monologue(), data));
        Assert.NotNull(name);
    }

    [Fact]
    public void The_grammar_holds_the_budget_and_the_first_speaker_the_schema_leaves_to_the_parser()
    {
        // 360 characters are 18 units of 20; each line spends the units its length rounds up to
        Assert.Equal((true, true), Agree(Insult, Exchange(Said(new string('a', 100), new string('b', 100), new string('c', 100), new string('d', 60)))));
        var over = Exchange(Said(new string('a', 100), new string('b', 100), new string('c', 100), new string('d', 61)));
        Assert.Equal((false, true), Agree(Insult, over));
        Assert.True(Parse(Insult, over).Lines.Sum(l => l.Text.Length) <= 360);
        var boFirst = Exchange(RoundOf(("Bo", "One."), ("Ada", "Two.")));
        Assert.Equal((false, true), Agree(Insult, boFirst));
        var error = Assert.Throws<StructuredReplyException>(() => Parse(Insult, boFirst));
        Assert.Contains("initiator", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_grammar_opens_aloud_and_the_parser_takes_an_opening_thought()
    {
        var thinkingFirst = Exchange(Said("*Here we go.*", "What?"));
        Assert.Equal((false, true), Agree(Insult, thinkingFirst));
        Assert.Equal([new ConversationLine(0, "Here we go.", true), new ConversationLine(1, "What?")], Parse(Insult, thinkingFirst).Lines);
    }

    [Fact]
    public void The_same_speaker_may_speak_twice_in_a_row()
    {
        var twice = Exchange(RoundOf(("Ada", "One."), ("Ada", "*Two.*"), ("Bo", "Three.")));
        Assert.Equal((true, true), Agree(Insult, twice));
        Assert.Equal([0, 0, 1], Parse(Insult, twice).Lines.Select(l => l.Speaker));
    }

    public static TheoryData<string, JsonObject, bool> FightCases => new()
    {
        { "two lines and the fight", Exchange(escalation: null), true },
        { "six lines climbing to it", Exchange(Said("You eat like a pig.", "Say that again.", "Pig!", "Take it back.", "Never.", "Then come here!"), escalation: null), true },
        { "a longer climb than the quarrel's budget", Exchange(Said([.. Enumerable.Repeat(new string('a', 79) + ".", 6)]), escalation: null), true },
        { "the fight as an escalation field", Exchange(escalation: "social_fight"), false },
        { "the quarrel passing", Exchange(escalation: "none"), false },
    };

    [Theory]
    [MemberData(nameof(FightCases))]
    public void A_rolled_fights_grammar_and_schema_agree(string name, JsonObject data, bool expected)
    {
        Assert.Equal((expected, expected), Agree(ConversationFixtures.Fight(), data));
        Assert.NotNull(name);
    }

    [Fact]
    public void A_rolled_fight_reads_as_the_fight_and_takes_no_cold_shoulder()
    {
        var fight = ConversationFixtures.Fight();
        Assert.Equal("social_fight", Parse(fight, Exchange(escalation: null)).Escalation);
        Assert.Equal("social_fight", Parse(fight, Exchange(escalation: "cold_shoulder")).Escalation);
        var prompt = Prompt(fight);
        Assert.True(prompt.IndexOf("What happens: Ada insults Bo.", StringComparison.Ordinal) < prompt.IndexOf("How it ends: they come to blows, and the last line is where the fight breaks out.", StringComparison.Ordinal));
        Assert.EndsWith("the fight breaks out.", prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("social_fight", prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("- none", prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("cold_shoulder", prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("escalation", Properties(Schema(fight)));
        Assert.DoesNotContain("escalation", Grammar(fight), StringComparison.Ordinal);
        Assert.DoesNotContain("Escalation", Instructions(fight), StringComparison.Ordinal);
        Assert.Contains("540 characters max", Instructions(fight), StringComparison.Ordinal);
    }

    public static TheoryData<string, JsonObject, bool> TopicCases => new()
    {
        { "no topic taken up", Exchange(used: []), true },
        { "every topic once", Exchange(used: ["t1", "t2", "t3"]), true },
        { "one topic", Exchange(used: ["t3"]), true },
        { "topics in any order", Exchange(used: ["t3", "t1"]), true },
        { "topics left out", Exchange(), false },
        { "an id that was not listed", Exchange(used: ["t4"]), false },
        { "more ids than were listed", Exchange(used: ["t1", "t2", "t3", "t1"]), false },
        { "an id as a number", Exchange(used: [1]), false },
        { "topics without a gist", Exchange(used: ["t1"], gist: null), false },
    };

    [Theory]
    [MemberData(nameof(TopicCases))]
    public void A_conversation_with_topics_grammar_and_schema_agree(string name, JsonObject data, bool expected)
    {
        Assert.Equal((expected, expected), Agree(ConversationFixtures.Topical(), data));
        Assert.NotNull(name);
    }

    [Fact]
    public void The_order_of_the_fields_is_the_grammars_alone()
    {
        var after = Exchange();
        after["topics"] = new JsonArray("t1");
        Assert.Equal((false, true), Agree(ConversationFixtures.Topical(), after));
    }

    [Fact]
    public void Topics_are_numbered_by_speaker_and_read_back_as_the_jobs_indices()
    {
        var topical = ConversationFixtures.Topical();
        Assert.Equal([1, 2, 0], Facts(topical).TopicOrder);
        var result = Parse(topical, Exchange(used: ["t3", "t1", "t9"]));
        Assert.Equal([1, 0], result.Used);
        Assert.Equal(GistText, result.Gist);
    }

    [Fact]
    public void Past_talks_take_the_first_ids_and_travel_back_as_nothing()
    {
        var historied = ConversationFixtures.Historied();
        Assert.Equal(["t1", "t2", "t3", "t4", "t5"], Facts(historied).ItemIds);
        var topics = Schema(historied)["properties"]!["topics"]!;
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse("""{"type":"array","items":{"type":"string","enum":["t1","t2","t3","t4","t5"]},"maxItems":5}"""), topics), topics.ToJsonString());
        Assert.Equal((true, true), Agree(historied, Exchange(used: ["t1", "t5"])));
        Assert.Equal([1, 0], Parse(historied, Exchange(used: ["t1", "t5", "t3"])).Used);
        var alone = ConversationFixtures.Insult(talked: [.. ConversationFixtures.Talked.Take(1)]);
        Assert.Equal(["topics", "interaction", "changes", "escalation", "gist"], Properties(Schema(alone)));
        Assert.Equal((true, true), Agree(alone, Exchange(used: ["t1"])));
        Assert.Empty(Parse(alone, Exchange(used: ["t1"])).Used!);
    }

    [Fact]
    public void The_replys_fields_come_in_the_schemas_order()
    {
        Assert.Equal(["topics", "interaction", "changes", "escalation", "gist"], Properties(Schema(ConversationFixtures.Topical())));
        Assert.Equal(["interaction", "changes", "gist"], Properties(Schema(ConversationFixtures.Fight())));
        Assert.Equal(["interaction", "gist"], Properties(Schema(ConversationFixtures.Monologue())));
        Assert.Equal(["interaction", "changes", "escalation", "knows", "gist"], Properties(Schema(ConversationFixtures.Knowing())));
    }

    [Fact]
    public void A_fixed_reaction_and_opinion_are_constants()
    {
        var change = Schema(Insult)["properties"]!["changes"]!["properties"]!["Ada→Bo"]!["anyOf"]![0]!["properties"];
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse("""{"reaction":{"type":"string","const":"none"},"opinion":{"type":"integer","const":0}}"""), change), change!.ToJsonString());
    }

    [Fact]
    public void Speakers_who_share_a_name_are_told_apart()
    {
        var job = ConversationFixtures.Insult(speakers: [ConversationFixtures.Ada, ConversationFixtures.Bo with { Name = "Ada" }]);
        Assert.Equal(["Ada (1)", "Ada (2)"], Facts(job).Labels);
        var data = Exchange(RoundOf(("Ada (1)", "Hey."), ("Ada (2)", "What?")),
            new JsonObject { ["Ada (2)→Ada (1)"] = Change("slighted", -2), ["Ada (1)→Ada (2)"] = Change("none", 0) });
        Assert.Equal((true, true), Agree(job, data));
        Assert.Equal([0, 1], Parse(job, data).Lines.Select(l => l.Speaker));
    }

    [Fact]
    public void The_grammar_names_its_rules_as_llama_cpp_reads_them()
    {
        foreach (var make in ConversationFixtures.Cases.Values)
        {
            foreach (var line in Grammar(make()).Split('\n', StringSplitOptions.RemoveEmptyEntries))
                Assert.Matches(new Regex("^[A-Za-z0-9-]+$", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)), line.Split("::=")[0].Trim());
        }
    }

    // --- a few gathered ----------------------------------------------------------------------------------------------

    private static readonly Job.Conversation Group = ConversationFixtures.Group();

    private static readonly JsonObject GroupSides = new() { ["Bo→Ada"] = Change("none", 0), ["Cy→Ada"] = Change("none", 0), ["Dee→Ada"] = Change("none", 0) };

    private static readonly JsonArray Everyone = RoundOf(("Ada", "Who dealt?"), ("Bo", "Me."), ("Cy", "*Again.*"), ("Dee", "Deal me in."));

    private static JsonObject Gathered(JsonArray lines, JsonObject? sides = null) => Exchange(lines, sides ?? GroupSides, escalation: null);

    private static JsonArray Lines(params JsonNode?[] items) => new([.. items.Select(i => i!.DeepClone())]);

    public static TheoryData<string, JsonObject, bool> GroupCases => new()
    {
        { "everyone once", Gathered(Everyone), true },
        { "three of four, one twice in a row", Gathered(RoundOf(("Ada", "Who dealt?"), ("Cy", "Me."), ("Cy", "Again."), ("Dee", "Fine."))), true },
        { "a slight from one of them", Gathered(Everyone, With(GroupSides, s => s["Dee→Ada"] = Change("slighted", -2))), true },
        { "two lines under a least of three", Gathered(Lines(Everyone[0], Everyone[1])), false },
        { "nine lines", Gathered(Lines([.. Everyone, .. Everyone, Everyone[1]])), false },
        { "a stranger's line", Gathered(Lines(Everyone[0], Everyone[1], Everyone[2], Spoken("Fay", "Hi."))), false },
        { "the initiator's view asked back", Gathered(Everyone, With(GroupSides, s => s["Ada→Bo"] = Change("none", 0))), false },
        { "a change between two others", Gathered(Everyone, With(GroupSides, s => s["Bo→Cy"] = Change("slighted", -1))), false },
        { "a chitchat reaction", Gathered(Everyone, With(GroupSides, s => s["Bo→Ada"] = Change("chitchat", 0))), false },
        { "an escalation", Exchange(Everyone, GroupSides, escalation: "none"), false },
    };

    [Theory]
    [MemberData(nameof(GroupCases))]
    public void A_groups_grammar_and_schema_agree(string name, JsonObject data, bool expected)
    {
        Assert.Equal((expected, expected), Agree(Group, data));
        Assert.NotNull(name);
    }

    [Fact]
    public void A_groups_grammar_opens_with_the_initiator_and_holds_its_budget()
    {
        Assert.Equal((false, true), Agree(Group, Gathered(RoundOf(("Bo", "Me first."), ("Ada", "No."), ("Cy", "Hush.")))));
        // 420 characters are 21 units of 20
        Assert.Equal((true, true), Agree(Group, Gathered(RoundOf(("Ada", new string('a', 100)), ("Bo", new string('b', 100)), ("Cy", new string('c', 100)), ("Dee", new string('d', 120))))));
        Assert.Equal((false, true), Agree(Group, Gathered(RoundOf(("Ada", new string('a', 100)), ("Bo", new string('b', 100)), ("Cy", new string('c', 100)), ("Dee", new string('d', 121))))));
    }

    [Fact]
    public void A_group_is_defined_as_a_few_gathered_any_of_whom_may_follow_the_first()
    {
        var instructions = Instructions(Group);
        Assert.Contains("Ada opens it, then anyone of them speaks, in any order", instructions, StringComparison.Ordinal);
        Assert.Contains("420 characters max between them.", instructions, StringComparison.Ordinal);
        Assert.Contains("Changes:", instructions, StringComparison.Ordinal);
        Assert.DoesNotContain("Escalation", instructions, StringComparison.Ordinal);
        var pair = Instructions(Insult);
        Assert.DoesNotContain("anyone of them", pair, StringComparison.Ordinal);
        Assert.Contains("Ada opens it;", pair, StringComparison.Ordinal);
        var result = Parse(Group, Gathered(Everyone, With(GroupSides, s => s["Cy→Ada"] = Change("slighted", -2))));
        Assert.Equal([0, 1, 2, 3], result.Lines.Select(l => l.Speaker));
        Assert.True(result.Lines[2].Thought);
        Assert.Equal([new ConversationSide(1, 0, "none", 0), new ConversationSide(2, 0, "slighted", -2), new ConversationSide(3, 0, "none", 0)], result.Sides);
        Assert.Equal("none", result.Escalation);
    }

    // --- pair knowledge -------------------------------------------------------------------------------------------

    private static readonly Job.Conversation Knowing = ConversationFixtures.Knowing();

    private const string Fact = "Bo means to plant barley in the east field come spring.";
    private const string Taken = "Proud as ever, but he listens when it matters.";

    private static JsonObject Pair(JsonArray? learned = null, string impression = Taken) => new() { ["learned"] = learned ?? [], ["impression"] = impression };

    private static JsonObject KnowingReply(JsonObject knows)
    {
        var reply = Exchange(gist: null);
        reply["knows"] = knows;
        reply["gist"] = GistText;
        return reply;
    }

    public static TheoryData<string, JsonObject, bool> KnowsCases => new()
    {
        { "both pairs, one fact", new JsonObject { ["Ada→Bo"] = Pair([Fact]), ["Bo→Ada"] = Pair() }, true },
        { "nothing learned", new JsonObject { ["Ada→Bo"] = Pair(), ["Bo→Ada"] = Pair() }, true },
        { "a fact in another script", new JsonObject { ["Ada→Bo"] = Pair(["博打算春天在东田种大麦。"]), ["Bo→Ada"] = Pair() }, true },
        { "a fact at its cap", new JsonObject { ["Ada→Bo"] = Pair([new string('f', AcquaintanceLimits.FactChars - 1) + "."]), ["Bo→Ada"] = Pair() }, true },
        { "an impression at its cap", new JsonObject { ["Ada→Bo"] = Pair(impression: new string('i', AcquaintanceLimits.ImpressionChars - 1) + "!"), ["Bo→Ada"] = Pair() }, true },
        { "a fact past its cap", new JsonObject { ["Ada→Bo"] = Pair([new string('f', AcquaintanceLimits.FactChars) + "."]), ["Bo→Ada"] = Pair() }, false },
        { "two facts", new JsonObject { ["Ada→Bo"] = Pair([Fact, Fact]), ["Bo→Ada"] = Pair() }, false },
        { "a fact without its closing mark", new JsonObject { ["Ada→Bo"] = Pair(["Bo means to plant barley"]), ["Bo→Ada"] = Pair() }, false },
        { "an impression without its closing mark", new JsonObject { ["Ada→Bo"] = Pair(impression: "Proud as ever"), ["Bo→Ada"] = Pair() }, false },
        { "an empty impression", new JsonObject { ["Ada→Bo"] = Pair(impression: ""), ["Bo→Ada"] = Pair() }, false },
        { "an impression with a quote", new JsonObject { ["Ada→Bo"] = Pair(impression: "He said \"fine\"."), ["Bo→Ada"] = Pair() }, false },
        { "a pair missing", new JsonObject { ["Ada→Bo"] = Pair() }, false },
        { "a pair not asked for", new JsonObject { ["Ada→Bo"] = Pair(), ["Bo→Ada"] = Pair(), ["Cy→Ada"] = Pair() }, false },
        { "an extra field", new JsonObject { ["Ada→Bo"] = With(Pair(), p => p["open"] = new JsonArray()), ["Bo→Ada"] = Pair() }, false },
    };

    [Theory]
    [MemberData(nameof(KnowsCases))]
    public void The_knows_grammar_and_schema_agree(string name, JsonObject knows, bool expected)
    {
        Assert.Equal((expected, expected), Agree(Knowing, KnowingReply(knows)));
        Assert.NotNull(name);
    }

    [Fact]
    public void Knows_sits_between_the_escalation_and_the_gist_and_only_when_asked()
    {
        Assert.DoesNotContain("knows", Properties(Schema(Insult)));
        Assert.DoesNotContain("knows", Grammar(Insult), StringComparison.Ordinal);
        Assert.Equal((false, false), Agree(Insult, KnowingReply(new JsonObject { ["Ada→Bo"] = Pair(), ["Bo→Ada"] = Pair() })));
    }

    private static readonly Job.Conversation GroupKnowing = ConversationFixtures.GroupKnowing();

    private static JsonObject InitiatorPairs()
    {
        var pairs = new JsonObject();
        foreach (var name in new[] { "Bo", "Cy", "Dee" })
        {
            pairs[$"Ada→{name}"] = Pair();
            pairs[$"{name}→Ada"] = Pair();
        }
        return pairs;
    }

    public static TheoryData<string, JsonObject, bool> GroupKnowsCases => new()
    {
        { "every initiator pair", InitiatorPairs(), true },
        { "a fact on one of them", With(InitiatorPairs(), p => p["Cy→Ada"] = Pair([Fact])), true },
        { "a pair between two others", With(InitiatorPairs(), p => p["Bo→Cy"] = Pair()), false },
        { "an initiator pair missing", With(InitiatorPairs(), p => _ = p.Remove("Dee→Ada")), false },
    };

    [Theory]
    [MemberData(nameof(GroupKnowsCases))]
    public void A_groups_knows_grammar_and_schema_agree(string name, JsonObject knows, bool expected)
    {
        var reply = Gathered(Everyone);
        _ = reply.Remove("gist");
        reply["knows"] = knows;
        reply["gist"] = GistText;
        Assert.Equal((expected, expected), Agree(GroupKnowing, reply));
        Assert.NotNull(name);
    }

    // --- the reply (test_conversation.py) ----------------------------------------------------------------------------

    [Fact]
    public void The_reply_maps_speakers_to_indices_and_keeps_the_jobs_side_order()
    {
        var reply = Exchange(Said("You eat like a pig.", "*Not again.*", "Pig."), escalation: "cold_shoulder");
        reply["changes"] = new JsonObject { ["Ada→Bo"] = Change("slighted", -2), ["Bo→Ada"] = Change("insulted", -12) };
        var result = Parse(Insult, reply);
        Assert.Equal([new ConversationLine(0, "You eat like a pig."), new ConversationLine(1, "Not again.", true), new ConversationLine(0, "Pig.")], result.Lines);
        Assert.Equal([new ConversationSide(1, 0, "insulted", -12), new ConversationSide(0, 1, "slighted", -2)], result.Sides);
        Assert.Equal("cold_shoulder", result.Escalation);
        Assert.Null(result.Note);
        Assert.Empty(result.Used!);
        Assert.Equal(GistText, result.Gist);
        Assert.Empty(result.Knows!);
        Assert.Equal("insult", result.Key);
    }

    [Fact]
    public void What_each_pair_learned_maps_back_in_the_order_asked_and_a_bad_entry_is_left_out()
    {
        var reply = Exchange();
        reply["knows"] = new JsonObject
        {
            ["Bo→Ada"] = new JsonObject { ["learned"] = new JsonArray(), ["impression"] = "  Sharper   than ever.  " },
            ["Ada→Bo"] = new JsonObject { ["learned"] = new JsonArray("Bo means to plant barley come spring."), ["impression"] = 7 },
            ["Cy→Ada"] = new JsonObject { ["learned"] = new JsonArray("Not asked."), ["impression"] = "Not asked." },
        };
        Assert.Equal([new KnowsLearned(0, 1, "Bo means to plant barley come spring.", null), new KnowsLearned(1, 0, null, "Sharper than ever.")], Parse(Knowing, reply).Knows);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("\"nothing\"")]
    [InlineData("""{"Ada→Bo": "x"}""")]
    [InlineData("""{"Ada→Bo": {"learned": "not a list", "impression": "ok"}}""")]
    [InlineData("""{"Ada→Bo": {"learned": ["long"], "impression": "i"}}""")]
    public void A_malformed_knows_never_fails_the_talk(string? knows)
    {
        var reply = Exchange();
        if (knows is not null) reply["knows"] = JsonNode.Parse(knows.Replace("long", new string('f', 91), StringComparison.Ordinal));
        var result = Parse(Knowing, reply);
        Assert.Empty(result.Knows!);
        Assert.Equal(2, result.Lines.Count);
    }

    [Fact]
    public void Impressions_are_facts_in_the_prompt_and_knows_is_defined_only_when_asked()
    {
        var prompt = Prompt(Knowing);
        Assert.Contains("How Bo sees Ada: Sharp-tongued, but she fed Oakhollow through the winter.", prompt, StringComparison.Ordinal);
        Assert.True(prompt.IndexOf("How Bo sees Ada", StringComparison.Ordinal) > prompt.IndexOf("How Bo is right now", StringComparison.Ordinal));
        var instructions = Instructions(Knowing);
        Assert.Contains("Knows: for each pair A→B", instructions, StringComparison.Ordinal);
        Assert.True(instructions.IndexOf("Knows:", StringComparison.Ordinal) < instructions.IndexOf("Gist:", StringComparison.Ordinal));
        Assert.DoesNotContain("Knows:", Instructions(Insult), StringComparison.Ordinal);
        Assert.Equal(ConversationBuilder.OutputTokens(Facts(Insult)) + 2 * ConversationBuilder.KnowsTokens, ConversationBuilder.OutputTokens(Facts(Knowing)));
    }

    [Theory]
    [InlineData("Grandfather and grandson trade complaints about heat, work,", "Grandfather and grandson trade complaints about heat, work")]
    [InlineData("Lester falls; Watkins and Arielle flee, torn between survival and going back for him at once", "Lester falls; Watkins and Arielle flee")]
    [InlineData("Lester falls and Watkins and Arielle flee the raiders together while the husky holds the gate open for", "Lester falls and Watkins and Arielle flee the raiders together while the husky holds the")]
    public void A_gist_that_reached_its_cap_ends_whole(string gist, string kept)
    {
        Assert.Equal(kept, Parse(Insult, Exchange(gist: gist[..Math.Min(gist.Length, Gist.Max)])).Gist);
    }

    [Fact]
    public void A_gist_in_an_unspaced_script_keeps_the_characters_that_fit()
    {
        var gist = string.Concat(Enumerable.Repeat("祖父", 60));
        Assert.Equal(string.Concat(Enumerable.Repeat("祖父", 45)), Parse(Insult, Exchange(gist: gist[..Gist.Max])).Gist);
    }

    [Fact]
    public void The_system_text_asks_for_less_than_the_cap()
    {
        Assert.Contains($"at most {Gist.Target} characters", Instructions(Insult), StringComparison.Ordinal);
        Assert.True(Gist.Target < Gist.Max);
    }

    [Theory]
    [InlineData(GistText, GistText)]
    [InlineData("  the   pig\tat supper ", "the pig at supper")]
    [InlineData("ok", null)]
    [InlineData(null, null)]
    public void A_gist_is_kept_on_one_line_or_not_at_all(string? gist, string? kept)
    {
        Assert.Equal(kept, Parse(Insult, Exchange(gist: gist)).Gist);
        var number = Exchange(gist: null);
        number["gist"] = 7;
        Assert.Null(Parse(Insult, number).Gist);
    }

    public static TheoryData<string, string> OutOfBounds => new()
    {
        { "[]", "not an object" },
        { Exchange(escalation: "murder").ToJsonString(ReplyJson), "escalation" },
        { Exchange(sides: new JsonObject { ["Bo→Ada"] = Change("insulted", -30), ["Ada→Bo"] = Change("none", 0) }).ToJsonString(ReplyJson), "Bo→Ada" },
        { Exchange(sides: new JsonObject { ["Bo→Ada"] = Change("insulted", -12) }).ToJsonString(ReplyJson), "Ada→Bo" },
        { Exchange(sides: With(GoodSides, s => s["Ada→Bo"] = new JsonObject { ["reaction"] = "none", ["opinion"] = true })).ToJsonString(ReplyJson), "Ada→Bo" },
        { Exchange(sides: With(GoodSides, s => s["Ada→Bo"] = new JsonObject { ["thought"] = "none", ["opinion"] = 0 })).ToJsonString(ReplyJson), "Ada→Bo" },
        { """{"changes": {"Bo→Ada": {"reaction": "insulted", "opinion": -12}, "Ada→Bo": {"reaction": "none", "opinion": 0}}, "escalation": "none"}""", "no interaction" },
        { Exchange(Said("Only me.")).ToJsonString(ReplyJson), "at least 2" },
        { Exchange(new JsonArray(Spoken("Ada", "Only me."), new JsonObject { ["pawn"] = "Bo", ["line"] = "Bo's words, unmarked" })).ToJsonString(ReplyJson), "at least 2" },
        { Exchange(RoundOf(("Bo", "Me first."), ("Ada", "No."))).ToJsonString(ReplyJson), "initiator" },
        { Exchange(RoundOf(("Bo", "*Me first.*"), ("Ada", "No."))).ToJsonString(ReplyJson), "initiator" },
        { "not json", "not JSON" },
    };

    [Theory]
    [MemberData(nameof(OutOfBounds))]
    public void A_reply_outside_the_bounds_fails_the_talk(string reply, string match)
    {
        var error = Assert.Throws<StructuredReplyException>(() => new ConversationBuilder().Parse(reply, Insult, Context()));
        Assert.Contains(match, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void An_overrun_is_trimmed_to_the_budget_and_keeps_the_last_line()
    {
        // a deep talk run long, as Haiku writes one: eight lines past the budget
        var longLines = Enumerable.Range(0, 7).Select(i => $"{new string('a', 70)} {i}. And then some more.").Append("Then sit by me now.").ToArray();
        var result = Parse(Insult, Exchange(Said(longLines)));
        Assert.True(result.Lines.Sum(l => l.Text.Length) <= Insult.Lines.Budget);
        Assert.StartsWith(new string('a', 70), result.Lines[0].Text, StringComparison.Ordinal);
        Assert.Equal(new ConversationLine(1, "Then sit by me now."), result.Lines[^1]);
    }

    [Fact]
    public void The_budget_counts_the_visible_text_of_spoken_lines_and_thoughts()
    {
        // the marks are no part of what a bubble shows: 180 + 180 characters fill a 360 budget exactly
        var result = Parse(Insult, Exchange(Said(new string('a', 179) + ".", "*" + new string('b', 179) + ".*")));
        Assert.Equal([180, 180], result.Lines.Select(l => l.Text.Length));
        Assert.True(result.Lines[1].Thought);
    }

    [Fact]
    public void A_lines_marks_are_read_off_and_its_spaces_folded()
    {
        Assert.Equal(("Hush, you.", false), ConversationReply.SplitLine("\"  Hush,   you. \""));
        Assert.Equal(("Not again.", true), ConversationReply.SplitLine("*Not again.*"));
        foreach (var bad in new[] { "\"Hush.*", "Hush.", "\"\"", "* *", "*", "\"" })
            Assert.Null(ConversationReply.SplitLine(bad));
    }

    // --- the prompt and the instructions ---------------------------------------------------------------------------

    [Fact]
    public void The_prompt_holds_the_facts_cards_first_by_pawn_id()
    {
        var job = ConversationFixtures.Insult(
            speakers: [ConversationFixtures.Ada with { Pawn = 2000 }, ConversationFixtures.Bo],
            listeners: [new ConversationListener(5, "Cy", "eating at the next table"), new ConversationListener(6, "Dee", "")],
            shared: "Yesterday Ada and Bo fought off the raid together.",
            about: new ConversationAbout(3, "Dorn", "Dorn, the old hunter."),
            talked: ["the clay for the oven (3 hours ago)", "the last of the bread (yesterday)"],
            topics: ConversationFixtures.Topics);
        var prompt = Prompt(job);
        string[] order =
        [
            "Bo (male, 29): Bo, proud.",
            "Ada (female, 34): Ada, blunt.",
            "About Dorn, who is spoken of and takes no part:\nDorn, the old hunter.",
            "Where and when it happens: Evening. The dining room.",
            "Lately between them: Yesterday Ada and Bo",
            "How Ada is right now: Ada is eating.\nHow Bo is right now: Bo is tired.",
            "Past interactions:\n- [t1] the clay for the oven (3 hours ago).\n- [t2] the last of the bread (yesterday).",
            "Ada might bring up:\n- [t3] shared, 2 days ago: the raid; Bo carried her inside\n- [t4] her new knife",
            "Bo might bring up:\n- [t5] a want: a table where Ada eats beside him",
            "What happens: Ada insults Bo.",
            "Within earshot: Cy (eating at the next table), Dee.",
            "How things may stand between them afterwards (escalation):\n- none: it passes",
            "- cold_shoulder: the offended one",
        ];
        var places = order.Select(part => prompt.IndexOf(part, StringComparison.Ordinal)).ToList();
        Assert.DoesNotContain(-1, places);
        Assert.Equal(places.Order(), places);
        Assert.EndsWith("refuses to talk with the other for a while", prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("\n\n\n", prompt, StringComparison.Ordinal);
        // the reactions and their ranges live in the shape alone
        Assert.DoesNotContain("insulted", prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("slighted", prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("Write", prompt, StringComparison.Ordinal);
    }

    [Fact]
    public void The_instructions_define_each_field_the_reply_holds_in_its_order()
    {
        var instructions = Instructions(ConversationFixtures.Topical());
        string[] order =
        [
            "You're a RimWorld DM. You roleplay.\n\n",
            "Topics: the ids of the listed items",
            "The interaction: Ada opens it; each line is either spoken aloud (use double quotes)",
            "360 characters max between them.",
            "Changes: how the exchange left each of them.",
            "Escalation: how things stand between them afterwards",
            "Gist: a summary of the encounter, in a short phrase of at most 60 characters.",
        ];
        var places = order.Select(part => instructions.IndexOf(part, StringComparison.Ordinal)).ToList();
        Assert.DoesNotContain(-1, places);
        Assert.Equal(places.Order(), places);
        Assert.DoesNotContain("8", instructions, StringComparison.Ordinal);
        var bare = Instructions(ConversationFixtures.Sideless());
        Assert.DoesNotContain("Topics:", bare, StringComparison.Ordinal);
        Assert.DoesNotContain("Changes:", bare, StringComparison.Ordinal);
        Assert.DoesNotContain("Escalation", bare, StringComparison.Ordinal);
        Assert.Contains("Gist:", bare, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(ConversationEnding.RomanceAccepted, "How it ends: Bo returns Ada's feelings, and the two become lovers.")]
    [InlineData(ConversationEnding.RomanceRebuffed, "How it ends: Bo turns Ada down.")]
    [InlineData(ConversationEnding.ProposalAccepted, "How it ends: Ada asks Bo to marry, and Bo says yes.")]
    [InlineData(ConversationEnding.ProposalRejected, "How it ends: Ada asks Bo to marry, and Bo says no.")]
    [InlineData(ConversationEnding.BrokeUp, "How it ends: Ada ends the relationship with Bo, here and now")]
    [InlineData(ConversationEnding.TalkedOut, "How it ends: Ada comes close to ending the relationship with Bo, and the two talk it through")]
    [InlineData(ConversationEnding.Recruited, "How it ends: Bo agrees to join the colony.")]
    [InlineData(ConversationEnding.ResistanceBroken, "How it ends: Bo has no resistance left to joining")]
    [InlineData(ConversationEnding.ResistanceWorn, "How it ends: Bo still refuses to join, a little less firmly than before.")]
    public void A_decided_outcome_is_stated_as_the_ending_with_the_names(ConversationEnding ending, string stated)
    {
        var job = ConversationFixtures.Insult(sides: [], escalations: [ConversationEscalation.None], ending: ending);
        var prompt = Prompt(job);
        Assert.True(prompt.IndexOf("What happens:", StringComparison.Ordinal) < prompt.IndexOf(stated, StringComparison.Ordinal), prompt);
        Assert.DoesNotContain("escalation", prompt, StringComparison.Ordinal);
        Assert.Equal(["interaction", "gist"], Properties(Schema(job)));
        Assert.DoesNotContain("Changes:", Instructions(job), StringComparison.Ordinal);
        var result = Parse(job, Exchange(escalation: null));
        Assert.Empty(result.Sides);
        Assert.Equal("none", result.Escalation);
    }

    [Fact]
    public void One_speaker_alone_speaks_aloud_to_no_one()
    {
        var job = ConversationFixtures.Monologue();
        var instructions = Instructions(job);
        Assert.Contains("The interaction: what this one person says or thinks, alone;", instructions, StringComparison.Ordinal);
        Assert.Contains("160 characters max in all.", instructions, StringComparison.Ordinal);
        Assert.DoesNotContain("opens it", instructions, StringComparison.Ordinal);
        Assert.DoesNotContain("between them", instructions, StringComparison.Ordinal);
        Assert.Equal(["Ada"], ((JsonArray)Schema(job)["properties"]!["interaction"]!["items"]!["properties"]!["pawn"]!["enum"]!).Select(n => n!.GetValue<string>()));
        var grammar = Grammar(job);
        Assert.DoesNotContain("sp1", grammar, StringComparison.Ordinal);
        Assert.Contains("spk ::= sp0", grammar, StringComparison.Ordinal);
        var result = Parse(job, new JsonObject { ["interaction"] = RoundOf(("Ada", "Nobody listens to me."), ("Ada", "*Fine.*")), ["gist"] = "nobody listens" });
        Assert.Equal([(0, (bool?)null), (0, true)], result.Lines.Select(l => (l.Speaker, l.Thought)));
        Assert.Equal("none", result.Escalation);
    }

    [Fact]
    public void A_remark_is_a_reaction_with_how_each_speaker_took_it_in()
    {
        var job = ConversationFixtures.Remark(null, new PerceivedBy(0, true), new PerceivedBy(1, false));
        var prompt = Prompt(job);
        var instructions = Instructions(job);
        Assert.Contains("What happens: Cy was killed by a raider (gunshot).\nAda saw it happen.\nBo did not see it, only heard it from nearby.", prompt, StringComparison.Ordinal);
        Assert.Contains("Ada reacts first, on the spot, to what just happened, and the other answers", instructions, StringComparison.Ordinal);
        Assert.Contains("240 characters max between them.", instructions, StringComparison.Ordinal);
        Assert.DoesNotContain("Changes", instructions, StringComparison.Ordinal);
        Assert.DoesNotContain("Escalation", instructions, StringComparison.Ordinal);
        Assert.DoesNotContain("opens it", instructions, StringComparison.Ordinal);
        var result = Parse(job, new JsonObject { ["interaction"] = RoundOf(("Ada", "Cy! No!"), ("Bo", "What happened? Was that Cy?")), ["gist"] = "Cy shot" });
        Assert.Equal([0, 1], result.Lines.Select(l => l.Speaker));
        Assert.Empty(result.Sides);
        Assert.Equal("none", result.Escalation);
    }

    [Fact]
    public void The_one_a_remark_is_about_comes_with_its_gender_its_side_and_what_it_did()
    {
        var prompt = Prompt(ConversationFixtures.RemarkPair());
        Assert.Contains("About Tombstone (female), who is spoken of and takes no part:\na drifter.\nTombstone is an enemy of the colony, of the Filth Slickers.", prompt, StringComparison.Ordinal);
        Assert.Contains("Just before, Tombstone brought down Ada 2 hours ago and carried Bo off 1 hour ago.", prompt, StringComparison.Ordinal);
        var bare = Prompt(ConversationFixtures.Remark(ConversationFixtures.Tombstone with { Side = null, Did = null, Gender = null }, new PerceivedBy(0, true)));
        Assert.DoesNotContain("Tombstone is", bare, StringComparison.Ordinal);
        Assert.DoesNotContain("Just before", bare, StringComparison.Ordinal);
        Assert.Contains("About Tombstone, who is spoken of and takes no part:", bare, StringComparison.Ordinal);
    }

    [Fact]
    public void A_felt_remark_says_the_speaker_has_just_taken_it_in_and_a_lone_one_is_one_persons_reaction()
    {
        var felt = ConversationFixtures.Felt();
        Assert.Contains("Ada did not see it; Ada has just taken it in, and feels it.", Prompt(felt), StringComparison.Ordinal);
        Assert.Contains("About Cy (male), who is spoken of and takes no part:\nsteady, kind.", Prompt(felt), StringComparison.Ordinal);
        var saw = ConversationFixtures.Remark(null, new PerceivedBy(0, true));
        var instructions = Instructions(saw);
        Assert.Contains("The interaction: how Ada reacts on the spot to what just happened", instructions, StringComparison.Ordinal);
        Assert.Contains("160 characters max in all.", instructions, StringComparison.Ordinal);
        Assert.Contains("Ada saw it happen.", Prompt(saw), StringComparison.Ordinal);
        Assert.DoesNotContain("saw it happen", Prompt(Insult), StringComparison.Ordinal);
    }

    [Fact]
    public void Without_listed_items_the_reply_holds_no_topics_and_a_passed_roll_says_nothing_of_blows()
    {
        var prompt = Prompt(Insult);
        Assert.DoesNotContain("might bring up", prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("Past interactions", prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("topics", Properties(Schema(Insult)));
        Assert.DoesNotContain("\"topics\"", Grammar(Insult), StringComparison.Ordinal);
        Assert.DoesNotContain("Topics:", Instructions(Insult), StringComparison.Ordinal);
        Assert.DoesNotContain("blows", prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("How it ends", prompt, StringComparison.Ordinal);
        Assert.Contains("360 characters max between them.", Instructions(Insult), StringComparison.Ordinal);
    }

    [Fact]
    public void The_prompt_leaves_out_what_the_trigger_does_not_have()
    {
        var job = ConversationFixtures.Insult(sides: [], escalations: [ConversationEscalation.None], scene: "",
            speakers: [ConversationFixtures.Ada with { Situation = "" }, ConversationFixtures.Bo with { Situation = "" }]);
        var prompt = Prompt(job);
        foreach (var absent in new[] { "Where and when", "blows", "Within earshot", "How Ada", "none", "escalation", "cold_shoulder" })
            Assert.DoesNotContain(absent, prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("changes", Properties(Schema(job)));
        Assert.DoesNotContain("\"changes\"", Grammar(job), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(300, 484)]
    [InlineData(360, 520)]
    [InlineData(420, 556)]
    [InlineData(540, 628)]
    public void The_token_budget_follows_the_length_asked_for(int characters, int tokens)
    {
        Assert.Equal(tokens, Build(ConversationFixtures.Insult(lines: new LineBounds(2, 8, characters))).MaxTokens);
        var topical = ConversationFixtures.Insult(topics: ConversationFixtures.Topics, talked: ["the roof (2 days ago)"]);
        Assert.Equal(ConversationBuilder.OutputTokens(Facts(Insult)) + ConversationBuilder.UsedTokens * 4, ConversationBuilder.OutputTokens(Facts(topical)));
    }

    // --- what the lines touched ----------------------------------------------------------------------------------

    [Fact]
    public void The_lines_touch_a_topic_when_they_say_a_share_of_its_words()
    {
        var touching = Facts(ConversationFixtures.Topical());
        // the raid's words are said (raid, carried, inside); the want's "table" alone is one of its words, and a knife is not named
        Assert.Equal([1], ConversationReply.Touched(touching, [new ConversationLine(0, "Remember the raid? You carried me inside."), new ConversationLine(1, "I'd want a table for us.")]));
        Assert.Equal([2], ConversationReply.Touched(touching, [new ConversationLine(0, "Look at this new knife of mine.")]));
        // the speakers' names count for nothing
        Assert.Empty(ConversationReply.Touched(touching, [new ConversationLine(0, "Ada and Bo, Bo and Ada.")]));
    }

    [Fact]
    public void Unspaced_scripts_compare_their_characters_in_pairs()
    {
        var words = ConversationReply.ContentWords("突袭那天他把我背进屋里");
        Assert.Contains("突袭", words);
        Assert.Contains("背进", words);
        Assert.DoesNotContain("that", ConversationReply.ContentWords("that pig, 2024"));
        Assert.DoesNotContain("2024", ConversationReply.ContentWords("that pig, 2024"));
    }

    [Fact]
    public void A_name_placeholder_in_the_jobs_texts_reads_as_the_current_name()
    {
        var job = ConversationFixtures.Insult(scene: "The hall of ⟦colony|New Tribe⟧.", impressions: [new PairImpression(1, 0, "She fed ⟦colony|New Tribe⟧.")]);
        var rendered = Prompt(job);
        Assert.Contains("Where and when it happens: The hall of Oakhollow.", rendered, StringComparison.Ordinal);
        Assert.Contains("How Bo sees Ada: She fed Oakhollow.", rendered, StringComparison.Ordinal);
        var stored = ConversationPrompt.Build(new ConversationFacts(job, null));
        Assert.Contains("The hall of New Tribe.", stored, StringComparison.Ordinal);
    }
}
