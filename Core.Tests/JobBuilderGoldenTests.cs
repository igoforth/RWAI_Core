using System.Text.Json.Nodes;
using AICore.Jobs;
using AICore.Ledger;
using AICore.Profiles;
using AICore.Providers;

namespace AICore.Tests;

// The requests the Python builders made for the same synthetic jobs, captured in English under Fixtures/Jobs/<kind>/
// (instructions.txt, prompt.txt, schema.json, grammar.gbnf, budget.json). The instructions and the prompt are byte
// equal, the schema equal as parsed JSON (the $schema line aside), the budget and sampling the same; the grammar is
// written by a different emitter (rule names, where the quotes sit), so both grammars are asked whether they accept the
// same sample replies.
internal static class GoldenJobs
{
    public const string Card = "Ana Reed. Wants: a quiet workshop.\nOrigin: Ana Reed carved toys for the children of her caravan.";
    public const string OriginText = "Ana Reed grew up on a farm world. She became a hunter under Old Tamsin. Years later Morg's sling found her.";
    public const string Draft = "Childhood: Reed farmer. Grew up tending the paddies of a water world.\nAdulthood: Caravan carver. Carved toys for the children of a caravan.\nSkills: Crafting 9, Plants 6.";
    public const string Encounter = "Rescued from a crashed escape pod in the hills east of New Tribe on the 3rd of Aprimay, 5500.";

    public static readonly ProfileFacts Facts = new("Ana Reed", 31, "female", ["Kind", "Tough"], true, false);
    public static readonly ProfileFacts Child = new("Bo", 12, null, [], false, false);

    public static readonly Persona Persona = new("calm", "terse", "wary",
        new([new("a quiet workshop"), new("her sister found", MemoryOpenness.Close)]),
        new([new("the sea")]),
        new("hums while cooking"),
        "she let the raiders take her sister");

    public static BuildContext Context(LedgerQuery? ledger = null, IReadOnlyDictionary<string, string>? names = null) => new(ledger, names, SupportedLanguage.English);

    private static string Read(string kind, string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Jobs", kind, file));

    // The request against the kind's fixture; samples are compact JSON replies both grammars must judge alike, at
    // least one of them fitting and one not.
    public static void AssertRequest(string kind, StructuredRequest request, params string[] samples)
    {
        var budget = JsonNode.Parse(Read(kind, "budget.json"))!;
        Assert.Equal(budget["name"]!.GetValue<string>(), request.Name);
        Assert.Equal(budget["max_tokens"]!.GetValue<int>(), request.MaxTokens);
        if (budget["sampling"] is JsonObject sampling)
        {
            Assert.NotNull(request.Sampling);
            Assert.Equal(sampling["temperature"]!.GetValue<double>(), request.Sampling.Temperature);
            Assert.Equal(sampling["presence_penalty"]!.GetValue<double>(), request.Sampling.PresencePenalty);
        }
        else
        {
            Assert.Null(request.Sampling);
        }
        Assert.Equal(Read(kind, "instructions.txt"), request.Instructions);
        Assert.Equal(Read(kind, "prompt.txt"), request.Prompt);

        var expected = (JsonObject)JsonNode.Parse(Read(kind, "schema.json"))!;
        var actual = request.Shape.ToSchema();
        // the fixed schemas carry a title and a description for their readers
        foreach (var decoration in new[] { "$schema", "title", "description" })
        {
            _ = expected.Remove(decoration);
            _ = actual.Remove(decoration);
        }
        Assert.True(JsonNode.DeepEquals(expected, actual), $"{kind} schema:\n{actual.ToJsonString()}\nexpected\n{expected.ToJsonString()}");

        var python = new GbnfGrammar(Read(kind, "grammar.gbnf").Trim());
        var ours = new GbnfGrammar(request.Shape.ToGrammar().Trim());
        Assert.NotEmpty(samples);
        var verdicts = new List<bool>();
        foreach (var sample in samples)
        {
            var theirs = python.Accepts(sample);
            Assert.True(theirs == ours.Accepts(sample), $"{kind}: the grammars differ on {sample} (python {theirs})");
            verdicts.Add(theirs);
        }
        Assert.Contains(true, verdicts);
        Assert.Contains(false, verdicts);
    }
}

public class JobBuilderGoldenTests
{
    private const string Lore = "Vas Jicuvith was found by the fire on the 15th of Septober, 5500. The colony carved the night in jade so no one would forget the cold.";
    private const string Legend = "The faithful say Ashara struck the dagger from the first fire's coals and gave it to the keeper of the hearth. Whoever carries it may not let the flame die.";

    private static readonly string[] ArtSamples =
    [
        $$$"""{"title":"The Cold Night","description":"{{{Lore}}}"}""",
        $$$"""{"title":"","description":"{{{Lore}}}"}""",
        $$$"""{"title":": Rock","description":"{{{Lore}}}"}""",
        """{"title":"The Cold Night","description":"Too short."}""",
        $$$"""{"title":"The Cold Night","description":"{{{Lore}}}","cut_off":false}""",
        $$$"""{"description":"{{{Lore}}}","title":"The Cold Night"}""",
        $$$"""{"title":"The Cold Night","description":"{{{Lore}}}\nAnd more."}""",
    ];

    [Fact]
    public void Art_with_a_tale_and_an_artist()
    {
        var tale = new ArtTale("Vas Jicuvith getting hypothermia", "15th of Septober, 5500", "temperate forest",
            [new ArtPerson("Vas Jicuvith", "male", "tribal grenadier", "Forgaium"), new ArtPerson("Ruff", null, "husky", null)]);
        var job = new Job.ArtDescription(7, new ArtPiece("large sculpture", "jade", "good", tale, new ArtAuthor("Ana Reed", GoldenJobs.Card)), "Rock",
            "This work bears an illustration of Vas Jicuvith crouching next to a fire and shivering uncontrollably.");
        GoldenJobs.AssertRequest("art", new ArtBuilder().Build(job, GoldenJobs.Context()), ArtSamples);
    }

    [Fact]
    public void Art_keeping_its_name_on_a_sarcophagus()
    {
        var job = new Job.ArtDescription(8, new ArtPiece("sarcophagus", null, "awful", null, null, new ArtDeceased("Morg Tallow", "5th of Jugust, 5502", null)),
            "Ember of Gallows", "An abstract swirl of lines.", KeepTitle: true);
        GoldenJobs.AssertRequest("art_named", new ArtBuilder().Build(job, GoldenJobs.Context()), ArtSamples);
    }

    [Fact]
    public void Book_with_effects_and_a_quest()
    {
        var job = new Job.BookDescription(7, new BookFacts("tome", "excellent", ["Shooting", "Melee"], [], ["Bioferrite extraction"], "+8", "2.5%", true),
            "The Hollow Dream", "Pages of cramped script describe a voice beneath the world.");
        GoldenJobs.AssertRequest("book", new BookBuilder().Build(job, GoldenJobs.Context()), ArtSamples);
    }

    [Fact]
    public void Book_without_effects()
    {
        var job = new Job.BookDescription(10, new BookFacts("novel", null, [], [], [], null, null, false), "Plain", "Nothing much.");
        GoldenJobs.AssertRequest("book_bare", new BookBuilder().Build(job, GoldenJobs.Context()), ArtSamples);
    }

    [Fact]
    public void Epitaph_without_a_ledger()
    {
        var job = new Job.Epitaph(7, new EpitaphFacts("Ana Reed", null, null, null, null, "grave"));
        GoldenJobs.AssertRequest("epitaph_bare", new EpitaphBuilder().Build(job, GoldenJobs.Context()),
            """{"text":"She mended every roof but her own."}""",
            """{"text":"Too short."}""",
            """{"text":" She mended every roof but her own."}""",
            $$$"""{"text":"{{{new string('a', 121)}}}"}""",
            """{"text":"She mended every roof but her own.","name":"Ana"}""");
    }

    private static readonly string[] RelicSamples =
    [
        $$$"""{"text":"{{{Legend}}}"}""",
        """{"text":"Too short."}""",
        $$$"""{"text":"{{{Legend}}}","title":"x"}""",
        $$$"""{"text":"{{{Legend}}}\nAnd more."}""",
    ];

    [Fact]
    public void Relic_with_scripture_and_deities()
    {
        var ideo = new IdeoFacts("Keepers of the Flame", "Corunan", ["Ritualist", "Supremacist"],
            [new DeityFacts("Ashara", "goddess of flame", "female"), new DeityFacts("Vel", null, null)],
            "We keep the first fire lit. Whoever lets it die is cast out until the thaw.");
        var job = new Job.RelicLegend(12, new RelicFacts("Ember of Gallows", "dagger", "gold"), ideo);
        GoldenJobs.AssertRequest("relic", new RelicBuilder().Build(job, GoldenJobs.Context()), RelicSamples);
    }

    [Fact]
    public void Relic_of_a_bare_ideoligion()
    {
        var job = new Job.RelicLegend(13, new RelicFacts("The Quiet Crown", "crown", null), new IdeoFacts("Silent Path", null, [], [], null));
        GoldenJobs.AssertRequest("relic_bare", new RelicBuilder().Build(job, GoldenJobs.Context()), RelicSamples);
    }

    private static string[] OriginSamples(string name) =>
    [
        $$$"""{"text":"{{{name}}} grew up among the reeds, and the reeds taught her to hunt."}""",
        $$$"""{"text":"{{{name}}} växte upp vid sjön. Ça ira."}""",
        """{"text":"Zed grew up."}""",
        $$$"""{"text":"{{{name}}} "}""",
        $$$"""{"text":"{{{name}}} grew up.\nShe hunted."}""",
        $$$"""{"text":"{{{name}}} grew up.","note":"x"}""",
        $$$"""{"text":"{{{name}}} {{{new string('t', 750)}}}"}""",
    ];

    [Fact]
    public void Origin_of_an_adult_first_met()
    {
        var job = new Job.Origin(1, GoldenJobs.Facts, GoldenJobs.Draft, GoldenJobs.Encounter);
        GoldenJobs.AssertRequest("origin", new OriginBuilder().Build(job, GoldenJobs.Context()), OriginSamples("Ana Reed"));
    }

    [Fact]
    public void Origin_of_one_the_colony_made()
    {
        var job = new Job.Origin(1, GoldenJobs.Facts, GoldenJobs.Draft, "Grown in the colony's vat.", MadeInColony: true);
        GoldenJobs.AssertRequest("origin_made", new OriginBuilder().Build(job, GoldenJobs.Context()), OriginSamples("Ana Reed"));
    }

    [Fact]
    public void Origin_of_a_child_never_met()
    {
        var job = new Job.Origin(2, GoldenJobs.Child, "Childhood: Vatgrown. Nothing yet.");
        GoldenJobs.AssertRequest("origin_child", new OriginBuilder().Build(job, GoldenJobs.Context()), OriginSamples("Bo"));
    }

    [Fact]
    public void Split_of_an_adult_with_three_sentences()
    {
        var job = new Job.OriginSplit(1, GoldenJobs.Facts, GoldenJobs.OriginText);
        GoldenJobs.AssertRequest("split", new SplitBuilder().Build(job, GoldenJobs.Context()),
            """{"childhood":"Ana Reed grew up among the reeds.","adulthood":"She hunted for a living.","open":["open","private","close"]}""",
            """{"childhood":"Ana Reed grew up among the reeds.","adulthood":"She hunted for a living.","open":["open","close"]}""",
            """{"childhood":"Ana Reed grew up among the reeds.","adulthood":"She hunted for a living.","open":["open","secret","close"]}""",
            """{"childhood":"Ana Reed grew up among the reeds.","open":["open","private","close"]}""",
            """{"childhood":"Bo grew up.","adulthood":"She hunted.","open":["open","private","close"]}""",
            """{"childhood":"Ana Reed grew up.","adulthood":"","open":["open","private","close"]}""");
    }

    [Fact]
    public void Split_of_a_child_with_two_sentences()
    {
        var job = new Job.OriginSplit(2, GoldenJobs.Child, "Bo was grown in a vat. Bo likes frogs.");
        GoldenJobs.AssertRequest("split_child", new SplitBuilder().Build(job, GoldenJobs.Context()),
            """{"childhood":"Bo was grown in a vat.","open":["open","close"]}""",
            """{"childhood":"Bo was grown in a vat.","adulthood":"None.","open":["open","close"]}""",
            """{"childhood":"Bo was grown in a vat.","open":["open"]}""",
            """{"childhood":"Bo was grown in a vat."}""");
    }

    private const string GoodPersona = """{"temperament":"warm","speech":"flowery","outlook":"serene","wants":[{"text":"a home of her own","open":"open"},{"text":"her sister found","open":"close"}],"fears":[{"text":"fire","open":"open"},{"text":"being left behind","open":"private"}],"habit":{"text":"counts the stars","open":"open"},"secret":"she let the raiders take her sister"}""";

    private static readonly string[] PersonaSamples =
    [
        GoodPersona,
        GoodPersona.Replace("""{"text":"her sister found","open":"close"}""", """{"text":"her sister found","open":"close"},{"text":"a dog","open":"open"}""", StringComparison.Ordinal),
        GoodPersona.Replace("""{"text":"her sister found","open":"close"}""", """{"text":"her sister found","open":"close"},{"text":"a dog","open":"open"},{"text":"a cat","open":"open"}""", StringComparison.Ordinal),
        GoodPersona.Replace(""",{"text":"her sister found","open":"close"}""", "", StringComparison.Ordinal),
        GoodPersona.Replace("\"warm\"", "\"two words\"", StringComparison.Ordinal),
        GoodPersona.Replace("\"warm\"", "\"寡黙\"", StringComparison.Ordinal),
        GoodPersona.Replace("""{"text":"counts the stars","open":"open"}""", "\"counts the stars\"", StringComparison.Ordinal),
        GoodPersona.Replace("\"she let the raiders take her sister\"", """{"text":"she lied","open":"private"}""", StringComparison.Ordinal),
        GoodPersona.Replace("\"open\":\"private\"", "\"open\":\"secret\"", StringComparison.Ordinal),
    ];

    [Fact]
    public void Persona_with_traits()
    {
        var job = new Job.Persona(1, GoldenJobs.Facts, GoldenJobs.OriginText);
        GoldenJobs.AssertRequest("persona", new PersonaBuilder().Build(job, GoldenJobs.Context()), PersonaSamples);
    }

    [Fact]
    public void Persona_without_traits_or_gender()
    {
        var job = new Job.Persona(2, GoldenJobs.Child, "Bo was grown in a vat.");
        GoldenJobs.AssertRequest("persona_untraited", new PersonaBuilder().Build(job, GoldenJobs.Context()), PersonaSamples);
    }

    [Fact]
    public void Translation_of_a_pawn_s_texts_with_markers()
    {
        var job = new Job.Translation(7, "Anabel",
        [
            new TranslationText("origin", "⟦pawn:7|Ana⟧ grew up among the reeds, and ⟦pawn:8|Bo⟧ taught her to hunt. ⟦pawn:7|Ana⟧ stayed.", TranslationKind.Origin, null),
            new TranslationText("temperament", "calm", TranslationKind.PersonaWord, null),
            new TranslationText("wants", "a quiet workshop", TranslationKind.PersonaPhrase, null),
            new TranslationText("saga.0", "⟦pawn:7|Ana⟧ held the gate against the raid.", TranslationKind.Saga, SupportedLanguage.English),
            new TranslationText("acq.8.fact.0", "⟦pawn:8|Bo⟧ once lost a bet to ⟦pawn:7|Ana⟧", TranslationKind.Fact, null),
        ], new Dictionary<string, string>(StringComparer.Ordinal) { ["pawn:7"] = "Anabel" });
        const string good = """{"origin":"⟦1⟧ wuchs im Schilf auf, ⟦2⟧ lehrte sie jagen.","temperament":"ruhig","wants":"eine stille Werkstatt","acq.8.fact.0":"⟦2⟧ verlor eine Wette an ⟦1⟧"}""";
        GoldenJobs.AssertRequest("translation", new TranslationBuilder().Build(job, GoldenJobs.Context()),
            good,
            """{"origin":"⟦1⟧在芦苇丛中长大。","temperament":"ruhig","wants":"eine stille Werkstatt","acq.8.fact.0":"⟦2⟧ verlor"}""",
            good.Replace("\"ruhig\"", "\"sehr ruhig\"", StringComparison.Ordinal),
            good.Replace("\"eine stille Werkstatt\"", "\"ab\"", StringComparison.Ordinal),
            good.Replace("\"temperament\":\"ruhig\",", "", StringComparison.Ordinal),
            good.Replace("}", ",\"note\":\"x\"}", StringComparison.Ordinal),
            """{"temperament":"ruhig","origin":"⟦1⟧ wuchs.","wants":"eine stille Werkstatt","acq.8.fact.0":"⟦2⟧ verlor"}""",
            good.Replace("⟦1⟧ wuchs", "⟦1⟧\nwuchs", StringComparison.Ordinal));
    }

    [Fact]
    public void Every_kind_has_its_builder()
    {
        var table = new Dictionary<Type, IJobBuilder>();
        JobBuilders.Register(table);
        Type[] kinds = [typeof(Job.ArtDescription), typeof(Job.BookDescription), typeof(Job.Epitaph), typeof(Job.RelicLegend), typeof(Job.Origin), typeof(Job.OriginSplit), typeof(Job.Persona), typeof(Job.Saga), typeof(Job.Translation)];
        foreach (var kind in kinds) Assert.Contains(kind, table.Keys);
    }
}

// The kinds that read the ledger: the epitaph's death and the saga's moment, written as the Python fixtures wrote them.
public class JobBuilderLedgerGoldenTests : LedgerTest
{
    private const int Pawn = 7;
    private const int Other = 9;

    [Fact]
    public void Epitaph_with_the_death_the_ledger_records()
    {
        var file = OpenFile();
        using var w = new RawLedger(file);
        w.Timeline("T");
        _ = w.Event("T", 1000, new EventPayload.Death(new PawnRef(Other, "Morg", "female"), "colonist", "a club", new PawnRef(Pawn, "Ana", "male")), [(Pawn, PawnRole.Doer), (Other, PawnRole.Victim)]);
        _ = w.Event("T", 5000, new EventPayload.Death(new PawnRef(Pawn, "Ana", "female"), "colonist", "a gunshot", new PawnRef(Other, "Morg", "male")), [(Pawn, PawnRole.Victim), (Other, PawnRole.Doer)]);
        _ = w.Event("T", 6000, new EventPayload.Downed(new PawnRef(11, "Bo"), "colonist", null, null), [(Pawn, PawnRole.Witness)]);
        using var query = w.Query(("T", long.MaxValue));
        var job = new Job.Epitaph(Pawn, new EpitaphFacts("Ana Reed", "female", 41, "Ana Reed. Wants: a quiet workshop. Fears: fire.", "5th of Jugust, 5502", "sarcophagus"));
        GoldenJobs.AssertRequest("epitaph", new EpitaphBuilder().Build(job, GoldenJobs.Context(query)),
            """{"text":"She mended every roof but her own."}""",
            """{"text":"Too short."}""",
            """{"text":"She kept the gate.\nAnd the fire."}""");
    }

    // Four of the pawn's events, a death she caused and scored as permanent, three more of hers, then a death she was
    // not part of; the moment is at index 4.
    private static long MomentLedger(RawLedger w)
    {
        w.Timeline("T");
        var death = new EventPayload.Death(new PawnRef(Other, "Morg", "male"), "raider", "a club", new PawnRef(Pawn, "Ana", "female"));
        long moment = 0;
        for (var i = 0; i < 7; i++)
        {
            if (i == 4)
            {
                moment = w.Event("T", 4500, death, [(Pawn, PawnRole.Doer), (Other, PawnRole.Victim)], 9);
                _ = w.Salience("T", Pawn, moment, 10, "she killed ⟦pawn:9|Morg⟧ herself", MemoryDecay.Permanent);
            }
            var downed = new EventPayload.Downed(new PawnRef(100 + i, "Raider" + i, "male"), "raider", "a club", null);
            _ = w.Event("T", 1000 * (i + 1), downed, [(Pawn, PawnRole.Witness), (100 + i, PawnRole.Victim)], 3);
        }
        _ = w.Event("T", 9000, death, [(Other, PawnRole.Victim)], 9);
        return moment;
    }

    private static readonly Dictionary<string, string> Names = new(StringComparer.Ordinal) { ["pawn:9"] = "Morgan" };

    private static IReadOnlyList<SagaEntry> Entries(int count) => [.. Enumerable.Range(0, count).Select(i => new SagaEntry(1000 * (i + 1), $"Ana Reed did the {i}th deed."))];

    private Job.Saga SagaJob(long moment, int entries) =>
        new(DbPath(), TimelineChain.Only("T"), Pawn, moment, 20000, GoldenJobs.Facts, GoldenJobs.OriginText, GoldenJobs.Persona, Entries(entries), 6, Names);

    [Fact]
    public void Saga_with_room()
    {
        var file = OpenFile();
        using var w = new RawLedger(file);
        var moment = MomentLedger(w);
        Assert.Equal(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Jobs", "saga", "moment_seq.txt")).Trim(), moment.ToString(System.Globalization.CultureInfo.InvariantCulture));
        using var query = w.Query(("T", long.MaxValue));
        GoldenJobs.AssertRequest("saga", new SagaBuilder().Build(SagaJob(moment, 2), GoldenJobs.Context(query, Names)),
            """{"text":"Ana Reed held the gate alone.","retire":null}""",
            """{"text":"Ana Reed held the gate alone.","retire":0}""",
            """{"text":"Bo held the gate.","retire":null}""",
            """{"text":"Ana Reed held.\nThe gate.","retire":null}""");
    }

    [Fact]
    public void Saga_at_its_cap_names_what_gives_way()
    {
        var file = OpenFile();
        using var w = new RawLedger(file);
        var moment = MomentLedger(w);
        using var query = w.Query(("T", long.MaxValue));
        GoldenJobs.AssertRequest("saga_full", new SagaBuilder().Build(SagaJob(moment, 6), GoldenJobs.Context(query, Names)),
            """{"text":"Ana Reed held the gate alone.","retire":-1}""",
            """{"text":"Ana Reed held the gate alone.","retire":5}""",
            """{"text":"Ana Reed held the gate alone.","retire":6}""",
            """{"text":"Ana Reed held the gate alone.","retire":null}""",
            """{"text":"Ana Reed held the gate alone.","retire":"0"}""");
    }

    [Fact]
    public void A_moment_that_is_not_the_pawn_s_is_refused()
    {
        var file = OpenFile();
        using var w = new RawLedger(file);
        var moment = MomentLedger(w);
        using var query = w.Query(("T", long.MaxValue));
        var stranger = SagaJob(moment, 2) with { EventSeq = w.Seq };
        _ = Assert.Throws<InvalidOperationException>(() => new SagaBuilder().Build(stranger, GoldenJobs.Context(query, Names)));
        _ = Assert.Throws<InvalidOperationException>(() => new SagaBuilder().Build(SagaJob(moment, 2), GoldenJobs.Context()));
    }
}
