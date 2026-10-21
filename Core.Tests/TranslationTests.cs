using AICore.Ledger;
using AICore.Perception;
using AICore.Profiles;

namespace AICore.Tests;

public class TranslationTests
{
    private const SupportedLanguage En = SupportedLanguage.English;
    private const SupportedLanguage Zh = SupportedLanguage.ChineseSimplified;
    private const SupportedLanguage De = SupportedLanguage.German;
    private const string Ana = "⟦pawn:7|Ana⟧";

    private static readonly PawnOrigin EnglishOrigin = new($"{Ana} grew up among the reeds.", $"{Ana} was a reed child.", "She hunted.", ProfileSource.Player, 5, Language: En, PartsLanguage: En);
    private static readonly Persona EnglishPersona = PersonaOf.Plain("calm", "terse", "wary", "a quiet workshop", "the sea", "hums", ProfileSource.Model, 6, En);
    private static readonly PawnSaga EnglishSaga = new([new SagaEntry(100, $"{Ana} held the gate.", 3, En), new SagaEntry(200, "She found water.", 4, Zh)], ProfileSource.Model, 7);
    private static readonly PawnMemoryState EnglishMemory = new($"{Ana} still grieves.", 40, 50, 2, En);
    private static readonly PawnRecords Records = new(EnglishOrigin, EnglishPersona, EnglishSaga, EnglishMemory);

    private static SalienceRow Reason(long eventSeq, string reason) => new(eventSeq + 1000, "t", 7, eventSeq, 8, MemoryDecay.Lasting, reason);

    [Fact]
    public void A_row_without_a_language_counts_as_english()
    {
        Assert.Equal(En, TextLanguage.Of(null));
        Assert.False(TextLanguage.Differs(null, En));
        Assert.True(TextLanguage.Differs(null, Zh));
        Assert.True(TextLanguage.Differs(De, Zh));
        Assert.False(TextLanguage.Differs(Zh, Zh));
    }

    [Fact]
    public void Rows_written_before_languages_read_as_unrecorded_and_new_rows_name_theirs()
    {
        Assert.Null(PawnOrigin.FromJson("""{"text":"Ana grew up.","source":"Model","tick":3}""")!.Language);
        Assert.Null(Persona.FromJson("""{"temperament":"calm","speech":"terse","outlook":"wary","wants":"a","fears":"b","habit":"c"}""")!.Language);
        Assert.Null(PawnSaga.FromJson("""{"entries":[{"tick":1,"text":"x"}]}""")!.Entries[0].Language);
        Assert.Null(PawnMemoryState.FromJson("""{"text":"x","consolidated_through_seq":1,"consolidated_tick":2,"scored":0}""")!.Language);

        Assert.Contains("\"language\":\"English\"", EnglishPersona.ToJson(), StringComparison.Ordinal);
        Assert.Contains("\"parts_language\":\"English\"", EnglishOrigin.ToJson(), StringComparison.Ordinal);
        Assert.Contains("\"language\":\"ChineseSimplified\"", EnglishMemory with { Language = Zh } is var m ? m.ToJson() : "", StringComparison.Ordinal);
        Assert.Equal(EnglishMemory, PawnMemoryState.FromJson(EnglishMemory.ToJson()));
        Assert.Equal(EnglishOrigin, PawnOrigin.FromJson(EnglishOrigin.ToJson()));
        Assert.Equal(EnglishSaga.Entries, PawnSaga.FromJson(EnglishSaga.ToJson())!.Entries);
        Assert.DoesNotContain("language", PersonaOf.Plain("calm", "terse", "wary", "a", "b", "c").ToJson(), StringComparison.Ordinal);
    }

    [Fact]
    public void Mismatches_are_counted_per_row()
    {
        Assert.Equal(1, Records.Mismatched(En));
        Assert.Equal(4, Records.Mismatched(Zh));
        Assert.False(Records.InLanguage(En));
        var allEnglish = Records with { Saga = new PawnSaga([new SagaEntry(100, "x", 3, En)]) };
        Assert.True(allEnglish.InLanguage(En));
        Assert.True(new PawnRecords(null, null, null, null).InLanguage(Zh));
        // parts in another language than the paragraph count against the origin row
        var parts = Records with { Origin = EnglishOrigin with { PartsLanguage = Zh } };
        Assert.Equal(2, parts.Mismatched(En));
        // an empty memory has no language to disagree with
        Assert.Equal(3, (Records with { Memory = EnglishMemory with { Text = "" } }).Mismatched(Zh));
    }

    [Fact]
    public void A_card_reads_only_the_parts_in_the_current_language()
    {
        var card = Records.ForPrompt(En);
        Assert.Equal(EnglishOrigin, card.Origin);
        Assert.Equal(EnglishPersona, card.Persona);
        Assert.Equal([EnglishSaga.Entries[0]], card.Saga!.Entries);
        Assert.Equal(EnglishMemory, card.Memory);

        var chinese = Records.ForPrompt(Zh);
        Assert.Null(chinese.Origin);
        Assert.Null(chinese.Persona);
        Assert.Equal([EnglishSaga.Entries[1]], chinese.Saga!.Entries);
        Assert.Null(chinese.Memory);
        Assert.True(chinese.InLanguage(Zh));
    }

    [Fact]
    public void Nothing_is_planned_when_everything_is_in_the_language()
    {
        var english = Records with { Saga = new PawnSaga([new SagaEntry(100, "x", 3, En)]) };
        Assert.Empty(PawnTranslation.Plan(english, [Reason(9, "she nearly died")], En));
    }

    [Fact]
    public void The_plan_sends_the_parts_in_another_language_with_the_reasons_going_with_the_memory()
    {
        var batches = PawnTranslation.Plan(Records, [Reason(9, "she nearly died"), Reason(9, "repeat"), Reason(10, " "), Reason(11, $"{Ana} won")], Zh);
        var texts = batches.SelectMany(b => b).ToList();
        Assert.Equal(["origin", "childhood", "adulthood", "temperament", "speech", "outlook", "wants.0", "fears.0", "habit", "saga.0", "memory", "reason.9", "reason.11"], texts.Select(t => t.Key));
        Assert.Equal([TranslationKind.Origin, TranslationKind.Bio, TranslationKind.Bio], texts.Take(3).Select(t => t.Kind));
        Assert.Equal(TranslationKind.PersonaWord, texts.Single(t => t.Key == "speech").Kind);
        Assert.Equal(TranslationKind.PersonaPhrase, texts.Single(t => t.Key == "habit").Kind);
        Assert.Equal(En, texts.Single(t => t.Key == "saga.0").Source);
        Assert.Equal(EnglishOrigin.Text, texts[0].Text);
        Assert.Contains("⟦pawn:7|Ana⟧", texts.Single(t => t.Key == "reason.11").Text, StringComparison.Ordinal);

        // without a memory in another language the reasons stay
        var memoryCurrent = Records with { Memory = EnglishMemory with { Language = Zh } };
        Assert.DoesNotContain(PawnTranslation.Plan(memoryCurrent, [Reason(9, "she nearly died")], Zh).SelectMany(b => b), t => t.Kind == TranslationKind.Reason);
    }

    [Fact]
    public void Reasons_are_capped_to_what_the_anchors_read()
    {
        var many = Enumerable.Range(1, 20).Select(i => Reason(i, $"reason {i}")).ToList();
        var reasons = PawnTranslation.Plan(new PawnRecords(null, null, null, EnglishMemory), many, Zh).SelectMany(b => b).Count(t => t.Kind == TranslationKind.Reason);
        Assert.Equal(PawnTranslation.Reasons, reasons);
    }

    [Fact]
    public void Batches_keep_each_part_whole_and_stay_under_the_cap()
    {
        var saga = new PawnSaga([.. Enumerable.Range(0, 6).Select(i => new SagaEntry(i, new string('s', 240), i))]);
        var origin = new PawnOrigin(new string('o', 600), new string('c', 350), new string('a', 350));
        var records = new PawnRecords(origin, EnglishPersona with { Language = null }, saga, new PawnMemoryState(new string('m', 600), 1, 1, 1));
        var batches = PawnTranslation.Plan(records, [.. Enumerable.Range(1, 8).Select(i => Reason(i, new string('r', 160)))], Zh, batchChars: 1000);
        // only the memory with its reasons runs past the cap, alone
        Assert.All(batches, b => Assert.True(b.Sum(t => t.Text.Length) <= 1000 || b.All(t => t.Kind is TranslationKind.Memory or TranslationKind.Reason)));
        // the Bio parts travel together, as do the persona's slots and the memory with its reasons
        var withChildhood = Assert.Single(batches, b => b.Any(t => t.Key == "childhood"));
        Assert.Contains(withChildhood, t => t.Key == "adulthood");
        var withPersona = Assert.Single(batches, b => b.Any(t => t.Key == "temperament"));
        Assert.Equal(6, withPersona.Count(t => t.Kind is TranslationKind.PersonaWord or TranslationKind.PersonaPhrase));
        var withMemory = Assert.Single(batches, b => b.Any(t => t.Key == "memory"));
        Assert.Equal(8, withMemory.Count(t => t.Kind == TranslationKind.Reason));
        Assert.Equal(1 + 2 + 6 + 6 + 1 + 8, batches.Sum(b => b.Count));
        Assert.Equal(5, batches.Count);
    }

    private static Dictionary<string, string> Answer(params (string Key, string Text)[] texts) =>
        texts.ToDictionary(t => t.Key, t => t.Text, StringComparer.Ordinal);

    [Fact]
    public void An_answer_becomes_new_versions_in_the_language_with_source_and_tick_kept()
    {
        var sent = PawnTranslation.Plan(Records, [Reason(9, "she nearly died")], Zh).SelectMany(b => b).ToList();
        var answer = Answer(
            ("origin", "Ana在芦苇丛中长大。"), ("childhood", "Ana是芦苇的孩子。"), ("adulthood", "她以狩猎为生。"),
            ("temperament", "冷静"), ("speech", "简洁 寡言"), ("outlook", "警惕"), ("wants.0", "一间安静的工坊"), ("fears.0", "大海"), ("habit", "哼歌"),
            ("saga.0", "Ana守住了大门。"), ("memory", "Ana仍在哀悼。"), ("reason.9", "她差点死了"));
        static string Store(string text) => text.Replace("Ana", Ana, StringComparison.Ordinal);

        var translated = PawnTranslation.Apply(Records, sent, answer, Zh, Store);

        Assert.Equal(EnglishOrigin with { Text = $"{Ana}在芦苇丛中长大。", Childhood = $"{Ana}是芦苇的孩子。", Adulthood = "她以狩猎为生。", Language = Zh, PartsLanguage = Zh }, translated.Origin);
        Assert.Equal(PersonaOf.Plain("冷静", "简洁", "警惕", "一间安静的工坊", "大海", "哼歌", ProfileSource.Model, 6, Zh), translated.Persona);
        Assert.Equal([new SagaEntry(100, $"{Ana}守住了大门。", 3, Zh), EnglishSaga.Entries[1]], translated.Saga!.Entries);
        Assert.Equal(EnglishSaga.Tick, translated.Saga.Tick);
        Assert.Equal(EnglishMemory with { Text = $"{Ana}仍在哀悼。", Language = Zh }, translated.Memory);
        Assert.Equal([new TranslatedReason(9, "she nearly died", "她差点死了")], translated.Reasons);
        Assert.True(new PawnRecords(translated.Origin, translated.Persona, translated.Saga, translated.Memory).InLanguage(Zh));
    }

    [Fact]
    public void A_text_changed_since_it_was_sent_or_answered_empty_keeps_its_row()
    {
        var sent = PawnTranslation.Plan(Records, [], Zh).SelectMany(b => b).ToList();
        var edited = Records with { Origin = EnglishOrigin with { Text = "The player rewrote it." }, Memory = EnglishMemory with { Text = "A newer memory." } };
        var answer = Answer(("origin", "x"), ("childhood", "c"), ("adulthood", " "), ("temperament", "冷静"), ("saga.0", "s"), ("memory", "m"));

        var translated = PawnTranslation.Apply(edited, sent, answer, Zh, t => t);

        Assert.Null(translated.Origin); // the text changed, and one of the parts came back empty
        Assert.Null(translated.Persona); // only one of six slots came back
        Assert.Null(translated.Memory);
        Assert.Equal("s", translated.Saga!.Entries[0].Text);
        Assert.True(PawnTranslation.Apply(new PawnRecords(null, null, null, null), sent, answer, Zh, t => t).IsEmpty);
    }

    [Fact]
    public void Translated_texts_are_held_to_the_stored_caps()
    {
        var origin = new PawnOrigin("Ana grew up.", Language: En);
        var sent = PawnTranslation.Plan(new PawnRecords(origin, null, null, null), [], De).SelectMany(b => b).ToList();
        var translated = PawnTranslation.Apply(new PawnRecords(origin, null, null, null), sent, Answer(("origin", string.Join(' ', Enumerable.Repeat("Wort", 200)))), De, t => t);
        Assert.True(translated.Origin!.Text.Length <= ProfileLimits.MaxOrigin);
        Assert.Equal(ProfileLimits.MaxOriginPart, TranslationKinds.Cap(TranslationKind.Bio));
        Assert.Equal(ConsolidationLimits.MaxReasonLength, TranslationKinds.Cap(TranslationKind.Reason));
        Assert.Equal("persona_phrase", TranslationKinds.WireName(TranslationKind.PersonaPhrase));
    }

    [Fact]
    public void A_players_saga_edit_records_the_language_it_was_typed_in()
    {
        var edited = SagaRules.Edit(EnglishSaga, 0, "Ana hielt das Tor.", 300, De)!;
        Assert.Equal(De, edited.Entries[0].Language);
        Assert.Equal(Zh, SagaRules.Edit(EnglishSaga, 1, "x", 300)!.Entries[1].Language);
        Assert.Equal(De, SagaRules.Add(EnglishSaga, "Neu.", 300, language: De)!.Entries[^1].Language);
    }
}
