using AICore.Jobs;
using AICore.Ledger;
using AICore.Profiles;
using AICore.Providers;

namespace AICore.Tests;

// The replies read back into results, as the Python parsers read them: caps, whole sentences, the title renamed in the
// lore, the persona's casing, the saga's retire.
public class JobBuilderParseTests
{
    private const string Lore = "Vas Jicuvith was found by the fire on the 15th of Septober, 5500. The colony carved the night in jade so no one would forget the cold.";
    private const string Blurb = "A soldier's handbook on the rifle and the blade, written for colonists who would rather not learn by bleeding. Read it before the raiders come.";
    private const string Legend = "The faithful say Ashara struck the dagger from the first fire's coals and gave it to the keeper of the hearth. Whoever carries it may not let the flame die, and the blade grows cold in the hand of a keeper who fails.";

    private static readonly BuildContext English = new(null, null, SupportedLanguage.English);

    private static string Json(string title, string description) => System.Text.Json.JsonSerializer.Serialize(new { title, description });

    private static readonly Job.ArtDescription ArtJob = new(7, new ArtPiece("large sculpture", "jade", "good", null), "Rock", "An illustration.");

    [Fact]
    public void A_description_the_cap_cut_keeps_its_whole_sentences()
    {
        var whole = Lore + " " + Lore;
        var (title, text) = ArtBuilder.ParseReply(Json(" The Cold Night ", whole + " " + string.Concat(Enumerable.Repeat("And then the wind ", 40))));
        Assert.Equal("The Cold Night", title);
        Assert.Equal(whole, text);
        // too little would survive the cut: the text stands as written
        Assert.Equal(Lore + " And then the wind", ArtBuilder.ParseReply(Json("T", Lore + " And then the wind")).Description);
    }

    [Fact]
    public void The_lore_names_the_new_title_where_it_named_the_game_s()
    {
        var result = (JobResult.ArtDescription)new ArtBuilder().Parse(Json("The Cold Night", "Rock is what the colony called it. " + Lore + " Rocky ground lay beyond."), ArtJob, English);
        Assert.Equal(7, result.ThingHash);
        Assert.Equal("The Cold Night", result.Title);
        Assert.StartsWith("The Cold Night is what", result.Description, StringComparison.Ordinal);
        Assert.Contains("Rocky ground", result.Description, StringComparison.Ordinal);
    }

    [Fact]
    public void A_kept_title_comes_back_as_given_and_stays_in_the_lore()
    {
        var named = ArtJob with { Title = "Ember of Gallows", KeepTitle = true };
        var result = (JobResult.ArtDescription)new ArtBuilder().Parse(Json("The Cold Night", "Ember of Gallows is what the colony called it. " + Lore), named, English);
        Assert.Equal("Ember of Gallows", result.Title);
        Assert.StartsWith("Ember of Gallows is what", result.Description, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("""{"title":" ","description":"A long enough blurb."}""")]
    [InlineData("""{"title":"T","description":"  "}""")]
    [InlineData("""{"title":"T"}""")]
    [InlineData("not json")]
    public void A_reply_without_its_parts_is_refused(string reply)
    {
        _ = Assert.Throws<StructuredReplyException>(() => ArtBuilder.ParseReply(reply));
        _ = Assert.Throws<StructuredReplyException>(() => BookBuilder.ParseReply(reply));
    }

    [Fact]
    public void A_blurb_the_cap_cut_keeps_its_whole_sentences_and_renames_the_book()
    {
        var whole = Blurb + " " + Blurb;
        var (title, text) = BookBuilder.ParseReply(Json(" Steel and Breath ", whole + " " + string.Concat(Enumerable.Repeat("And then the wind ", 40))));
        Assert.Equal("Steel and Breath", title);
        Assert.Equal(whole, text);
        Assert.Equal("Short. And then the wind", BookBuilder.ParseReply(Json("T", "Short. And then the wind")).Description);

        var job = new Job.BookDescription(7, new BookFacts("textbook", "good", ["Shooting"], [], [], null, null, false), "Shooting for Fools", "A dry handbook.");
        var result = (JobResult.BookDescription)new BookBuilder().Parse(Json("Steel and Breath", "Shooting for Fools was its old name. " + Blurb), job, English);
        Assert.Equal(7, result.ThingHash);
        Assert.Equal("Steel and Breath", result.Title);
        Assert.StartsWith("Steel and Breath was its old name.", result.Description, StringComparison.Ordinal);
    }

    [Fact]
    public void An_epitaph_is_one_line_held_to_the_cap()
    {
        Assert.Equal("She kept the gate.", EpitaphBuilder.ParseReply("""{"text":"  She kept\tthe   gate.  "}"""));
        Assert.True(EpitaphBuilder.ParseReply(System.Text.Json.JsonSerializer.Serialize(new { text = string.Concat(Enumerable.Repeat("word ", 60)) })).Length <= FixedShapes.MaxEpitaphChars);
        var result = (JobResult.Epitaph)new EpitaphBuilder().Parse("""{"text":"She kept the gate."}""", new Job.Epitaph(7, new EpitaphFacts("Ana", null, null, null, null, "grave")), English);
        Assert.Equal(7, result.Pawn);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("""{"text":"  "}""")]
    [InlineData("{}")]
    [InlineData("""{"text":3}""")]
    public void A_reply_without_its_text_is_refused(string reply)
    {
        _ = Assert.Throws<StructuredReplyException>(() => EpitaphBuilder.ParseReply(reply));
        _ = Assert.Throws<StructuredReplyException>(() => RelicBuilder.ParseReply(reply));
        _ = Assert.Throws<StructuredReplyException>(() => OriginBuilder.ParseReply(reply));
    }

    [Fact]
    public void A_legend_the_cap_cut_keeps_its_whole_sentences()
    {
        Assert.Equal(Legend, RelicBuilder.ParseReply(System.Text.Json.JsonSerializer.Serialize(new { text = " " + Legend + " " + string.Concat(Enumerable.Repeat("And then the ash ", 40)) })));
        Assert.Equal("Short. And then the ash", RelicBuilder.ParseReply("""{"text":"Short. And then the ash"}"""));
        var result = (JobResult.RelicLegend)new RelicBuilder().Parse(System.Text.Json.JsonSerializer.Serialize(new { text = Legend }), new Job.RelicLegend(12, new RelicFacts("x", "dagger", null), new IdeoFacts("y", null, [], [], null)), English);
        Assert.Equal(12, result.Precept);
        Assert.Equal(Legend, result.Text);
    }

    // --- profiles ----------------------------------------------------------------------------------

    private static readonly ProfileFacts Facts = new("Ana", 31, "female", ["Kind", "Tough"], true, false);

    [Fact]
    public void The_origin_keeps_whole_sentences()
    {
        var first = string.Concat(Enumerable.Repeat("Ana grew up by the river. ", 10));
        Assert.Equal(first.Trim(), OriginBuilder.ParseReply(System.Text.Json.JsonSerializer.Serialize(new { text = first + "Then came the long" })));
        Assert.Equal("Ana grew up and then", OriginBuilder.ParseReply("""{"text":"Ana grew up and then"}"""));
        var error = Assert.Throws<StructuredReplyException>(() => OriginBuilder.ParseReply("""{"childhood":"Ana grew up."}"""));
        Assert.Contains("text", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_split_keeps_whole_sentences_and_leaves_a_child_without_an_adulthood()
    {
        var first = string.Concat(Enumerable.Repeat("Ana grew up by the river. ", 6));
        var parts = SplitBuilder.ParseReply(System.Text.Json.JsonSerializer.Serialize(new { childhood = first + "Then came the long", adulthood = "She hunted." }), adult: true, sentences: 0);
        Assert.Equal((first.Trim(), "She hunted.", null), parts);
        Assert.Null(SplitBuilder.ParseReply("""{"childhood":"Ana grew up.","adulthood":"ignored"}""", adult: false, sentences: 0).Adulthood);
        var error = Assert.Throws<StructuredReplyException>(() => SplitBuilder.ParseReply("""{"childhood":"Ana grew up."}""", adult: true, sentences: 0));
        Assert.Contains("adulthood", error.Message, StringComparison.Ordinal);
    }

    private const string JudgedSplit = """{"childhood":"Ana grew up among the reeds.","adulthood":"She hunted for a living.","open":["open","private","close"]}""";

    [Fact]
    public void The_split_reads_one_openness_word_a_sentence_or_none()
    {
        Assert.Equal([MemoryOpenness.Open, MemoryOpenness.Private, MemoryOpenness.Close], SplitBuilder.ParseReply(JudgedSplit, adult: true, sentences: 3).Openness);
        Assert.Null(SplitBuilder.ParseReply(JudgedSplit, adult: true, sentences: 2).Openness);
        Assert.Null(SplitBuilder.ParseReply(JudgedSplit.Replace("private", "x", StringComparison.Ordinal), adult: true, sentences: 3).Openness);
        Assert.Null(SplitBuilder.ParseReply(JudgedSplit, adult: true, sentences: 0).Openness);
    }

    [Fact]
    public void The_split_counts_the_origin_s_sentences_from_the_job()
    {
        var job = new Job.OriginSplit(1, Facts, "Ana grew up among the reeds. She hunted for a living. Then came the raid.");
        var result = (JobResult.OriginSplit)new SplitBuilder().Parse(JudgedSplit, job, English);
        Assert.Equal([MemoryOpenness.Open, MemoryOpenness.Private, MemoryOpenness.Close], result.Openness);
        Assert.Equal("Ana grew up among the reeds.", result.Childhood);
        var many = job with { Text = string.Concat(Enumerable.Repeat("Ana walked. ", 31)) };
        Assert.Empty(SplitBuilder.Sentences(many));
        Assert.Null(((JobResult.OriginSplit)new SplitBuilder().Parse(JudgedSplit, many, English)).Openness);
    }

    private static string Item(string text, string openness = "open") => System.Text.Json.JsonSerializer.Serialize(new { text, open = openness });

    private static string PersonaJson(string temperament = "warm", string speech = "flowery", string outlook = "serene", string? wants = null, string? fears = null, string? habit = null, string secret = "\"she let the raiders take her sister\"") =>
        $$"""{"temperament":"{{temperament}}","speech":"{{speech}}","outlook":"{{outlook}}","wants":{{wants ?? "[" + Item("a home of her own") + "," + Item("her sister found", "close") + "]"}},"fears":{{fears ?? "[" + Item("fire") + "," + Item("being left behind", "private") + "]"}},"habit":{{habit ?? Item("counts the stars")}},"secret":{{secret}}}""";

    private static readonly IReadOnlySet<string> NoNames = new HashSet<string>(StringComparer.Ordinal);

    [Fact]
    public void The_persona_is_read_and_its_words_checked()
    {
        var persona = PersonaBuilder.ParseReply(PersonaJson(wants: "[" + Item("  a home  ") + "," + Item("A dog", "close") + "]"), NoNames, SupportedLanguage.English);
        Assert.Equal(new EquatableList<PersonaPhrase>([new("a home", MemoryOpenness.Open), new("a dog", MemoryOpenness.Close)]), persona.Wants);
        Assert.Equal(new PersonaPhrase("being left behind", MemoryOpenness.Private), persona.Fears[1]);
        Assert.Equal(new PersonaPhrase("counts the stars", MemoryOpenness.Open), persona.Habit);
        Assert.Equal("she let the raiders take her sister", persona.Secret);
        Assert.Contains("temperament", Assert.Throws<StructuredReplyException>(() => PersonaBuilder.ParseReply(PersonaJson(temperament: "two words"), NoNames, SupportedLanguage.English)).Message, StringComparison.Ordinal);
        Assert.Contains("wants", Assert.Throws<StructuredReplyException>(() => PersonaBuilder.ParseReply(PersonaJson(wants: "[]"), NoNames, SupportedLanguage.English)).Message, StringComparison.Ordinal);
        Assert.Contains("habit", Assert.Throws<StructuredReplyException>(() => PersonaBuilder.ParseReply(PersonaJson(habit: "\"counts the stars\""), NoNames, SupportedLanguage.English)).Message, StringComparison.Ordinal);
        Assert.Contains("secret", Assert.Throws<StructuredReplyException>(() => PersonaBuilder.ParseReply(PersonaJson(secret: "\" \""), NoNames, SupportedLanguage.English)).Message, StringComparison.Ordinal);
        // a word the reply should not hold reads as not judged
        Assert.Equal(new PersonaPhrase("hums", null), PersonaBuilder.ParseReply(PersonaJson(habit: Item("hums", "maybe")), NoNames, SupportedLanguage.English).Habit);
        // a fourth phrase is left out
        Assert.Equal(3, PersonaBuilder.ParseReply(PersonaJson(fears: "[" + string.Join(',', Enumerable.Repeat(Item("fire"), 4)) + "]"), NoNames, SupportedLanguage.English).Fears.Count);
    }

    [Fact]
    public void The_persona_s_words_lower_as_the_language_does()
    {
        var persona = PersonaBuilder.ParseReply(PersonaJson(temperament: "Isıl", speech: "İnce", secret: "\"İntikam için yaptı.\""), NoNames, SupportedLanguage.Turkish);
        Assert.Equal(("ısıl", "ince", "intikam için yaptı"), (persona.Temperament, persona.Speech, persona.Secret));
        Assert.Equal("isil", PersonaBuilder.ParseReply(PersonaJson(temperament: "Isil"), NoNames, SupportedLanguage.English).Temperament);
    }

    [Fact]
    public void A_persona_word_is_lowercased_where_its_script_has_case()
    {
        var persona = PersonaBuilder.ParseReply(PersonaJson(temperament: "Sardonic", speech: "寡黙", outlook: "Mélancolique"), NoNames, SupportedLanguage.English);
        Assert.Equal(("sardonic", "寡黙", "mélancolique"), (persona.Temperament, persona.Speech, persona.Outlook));
    }

    [Fact]
    public void A_persona_word_that_is_not_one_word_is_refused() =>
        Assert.Throws<StructuredReplyException>(() => PersonaBuilder.ParseReply(PersonaJson(speech: "dry and clipped"), NoNames, SupportedLanguage.English));

    [Fact]
    public void The_persona_s_phrases_keep_the_names_the_origin_knows()
    {
        var job = new Job.Persona(1, Facts, "Ana grew up on a farm world. She became a hunter under Old Tamsin.");
        var reply = PersonaJson(wants: "[" + Item("Tamsin's approval") + "," + Item("A herd of loyal beasts.") + "]", habit: Item("Ana's old bow"));
        var result = (JobResult.Persona)new PersonaBuilder().Parse(reply, job, English);
        Assert.Equal(1, result.Pawn);
        Assert.Equal(["Tamsin's approval", "a herd of loyal beasts"], result.Value.Wants.Select(w => w.Text));
        Assert.Equal("Ana's old bow", result.Value.Habit.Text);
    }

    private const string Entry = "Ana held the gate alone.";

    [Fact]
    public void The_saga_reply_names_a_listed_entry_or_none()
    {
        Assert.Equal((Entry, null), SagaBuilder.ParseReply($$$"""{"text":"{{{Entry}}}","retire":3}""", null));
        Assert.Equal((Entry, 1), SagaBuilder.ParseReply($$$"""{"text":"{{{Entry}}}","retire":1}""", [-1, 0, 1]));
        Assert.Equal((Entry, -1), SagaBuilder.ParseReply($$$"""{"text":"{{{Entry}}}","retire":-1}""", [-1, 0, 1]));
        foreach (var wrong in new[] { "2", "null", "true", "\"0\"" })
        {
            var error = Assert.Throws<StructuredReplyException>(() => SagaBuilder.ParseReply($$$"""{"text":"{{{Entry}}}","retire":{{{wrong}}}}""", [-1, 0, 1]));
            Assert.Contains("retire", error.Message, StringComparison.Ordinal);
        }
        var first = string.Concat(Enumerable.Repeat("Ana held the gate. ", 5));
        Assert.Equal(first.Trim(), SagaBuilder.ParseReply(System.Text.Json.JsonSerializer.Serialize(new { text = first + "Then the long", retire = (int?)null }), null).Text);
    }

    [Fact]
    public void The_saga_s_retire_choices_follow_the_cap()
    {
        var persona = new Persona("calm", "terse", "wary", new([new("x")]), new([new("y")]), new("z"));
        var room = new Job.Saga("w.db", TimelineChain.Only("T"), 7, 5, 1, Facts, "origin", persona, [new SagaEntry(1, "a"), new SagaEntry(2, "b")], 6);
        Assert.Null(SagaBuilder.Retire(room));
        var full = room with { Entries = [.. Enumerable.Range(0, 6).Select(i => new SagaEntry(i, "e"))] };
        Assert.Equal([-1, 0, 1, 2, 3, 4, 5], SagaBuilder.Retire(full));
        var result = (JobResult.Saga)new SagaBuilder().Parse("""{"text":"Ana held the gate.","retire":4}""", full, English);
        Assert.Equal((7, 5L, "Ana held the gate.", 4), (result.Pawn, result.EventSeq, result.Text, result.Retire));
    }

    [Fact]
    public void The_named_shape_opens_with_the_name_within_the_cap()
    {
        var shape = ReplyShape.Obj(("text", ReplyShape.Named("Ana (the Red)", 20)));
        var schema = shape.ToSchema();
        Assert.Equal(@"^Ana \(the Red\) [^""\\\x00-\x1f]{1,6}$", schema["properties"]!["text"]!["pattern"]!.GetValue<string>());
        var grammar = new GbnfGrammar(shape.ToGrammar());
        Assert.True(grammar.Accepts("""{"text":"Ana (the Red) ran"}"""));
        Assert.False(grammar.Accepts("""{"text":"Ana (the Red) ran far"}"""));
        Assert.False(grammar.Accepts("""{"text":"Bo ran"}"""));
        Assert.Null(SchemaCheck.Error(schema, """{"text":"Ana (the Red) ran"}"""));
        Assert.NotNull(SchemaCheck.Error(schema, """{"text":"Bo ran"}"""));
        var choice = ReplyShape.Obj(("retire", ReplyShape.Choice([-1, 0])), ("none", ReplyShape.Null));
        Assert.True(new GbnfGrammar(choice.ToGrammar()).Accepts("""{"retire":-1,"none":null}"""));
        Assert.False(new GbnfGrammar(choice.ToGrammar()).Accepts("""{"retire":1,"none":null}"""));
        Assert.Null(SchemaCheck.Error(choice.ToSchema(), """{"retire":0,"none":null}"""));
        Assert.NotNull(SchemaCheck.Error(choice.ToSchema(), """{"retire":0,"none":0}"""));
    }
}
