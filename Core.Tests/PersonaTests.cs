using AICore.Ledger;
using AICore.Profiles;

namespace AICore.Tests;

// A persona of one want, one fear and the habit, none judged: the shape most tests need.
internal static class PersonaOf
{
    public static Persona Plain(string temperament, string speech, string outlook, string wants, string fears, string habit,
        ProfileSource source = ProfileSource.Model, long tick = 0, SupportedLanguage? language = null, string secret = "") =>
        new(temperament, speech, outlook, [new PersonaPhrase(wants)], [new PersonaPhrase(fears)], new PersonaPhrase(habit), secret, source, tick, language);
}

public class PersonaTests
{
    [Fact]
    public void A_persona_stored_before_several_phrases_reads_as_one_unjudged_phrase_each_and_no_secret()
    {
        const string old = """{"temperament":"calm","speech":"terse","outlook":"wary","wants":"a quiet room","fears":"fire","habit":"counts the doors","source":"Player","tick":9,"language":"German"}""";

        var persona = Persona.FromJson(old);

        Assert.Equal(PersonaOf.Plain("calm", "terse", "wary", "a quiet room", "fire", "counts the doors", ProfileSource.Player, 9, SupportedLanguage.German), persona);
        Assert.Equal("", persona!.Secret);
        Assert.Null(persona.Wants[0].Openness);
    }

    [Fact]
    public void An_old_persona_with_an_empty_slot_reads_without_that_phrase()
    {
        var persona = Persona.FromJson("""{"temperament":"calm","speech":"terse","outlook":"wary","wants":"","fears":"fire","habit":""}""");

        Assert.Empty(persona!.Wants);
        Assert.Equal("", persona.Habit.Text);
    }

    [Fact]
    public void A_persona_round_trips_its_phrases_openness_and_secret_and_compares_by_value()
    {
        var persona = new Persona("calm", "terse", "wary",
            [new PersonaPhrase("a quiet room", MemoryOpenness.Open), new PersonaPhrase("her sister back")],
            [new PersonaPhrase("fire", MemoryOpenness.Close), new PersonaPhrase("the dark", MemoryOpenness.Private)],
            new PersonaPhrase("counts the doors", MemoryOpenness.Open),
            "she poisoned the well at Varn", ProfileSource.Model, 4, SupportedLanguage.English);

        var json = persona.ToJson();

        Assert.Equal(persona, Persona.FromJson(json));
        Assert.Contains("\"openness\":\"private\"", json, StringComparison.Ordinal);
        Assert.Contains("{\"text\":\"her sister back\"}", json, StringComparison.Ordinal);
        Assert.NotEqual(persona, persona with { Wants = [new PersonaPhrase("a quiet room", MemoryOpenness.Close), new PersonaPhrase("her sister back")] });
    }

    [Fact]
    public void A_phrase_with_an_unknown_openness_word_reads_unjudged()
    {
        var persona = Persona.FromJson("""{"temperament":"calm","speech":"terse","outlook":"wary","wants":[{"text":"a home","openness":"secretive"}],"fears":[],"habit":{"text":"hums"}}""");

        Assert.Equal(new PersonaPhrase("a home"), Assert.Single(persona!.Wants));
    }

    [Fact]
    public void Clipping_keeps_at_most_three_phrases_each_of_its_cap_and_drops_the_empty_ones()
    {
        var long_ = string.Join(' ', Enumerable.Repeat("word", 40));
        var persona = new Persona("calm", "terse", "wary",
            [new PersonaPhrase(" "), new PersonaPhrase("a"), new PersonaPhrase("b"), new PersonaPhrase("c"), new PersonaPhrase("d")],
            [new PersonaPhrase(long_, MemoryOpenness.Close)],
            new PersonaPhrase("hums"), long_).Clipped();

        Assert.Equal(["a", "b", "c"], persona.Wants.Select(w => w.Text));
        Assert.InRange(persona.Fears[0].Text.Length, 1, ProfileLimits.MaxPersonaPhrase);
        Assert.Equal(MemoryOpenness.Close, persona.Fears[0].Openness);
        Assert.InRange(persona.Secret.Length, 1, ProfileLimits.MaxPersonaPhrase);
    }

    [Fact]
    public void A_player_s_edit_keeps_the_openness_of_an_unchanged_phrase_and_leaves_a_new_one_to_its_kind()
    {
        var before = new Persona("calm", "terse", "wary",
            [new PersonaPhrase("a quiet room", MemoryOpenness.Private), new PersonaPhrase("a dog", MemoryOpenness.Close)],
            [new PersonaPhrase("fire", MemoryOpenness.Open)],
            new PersonaPhrase("hums", MemoryOpenness.Close), "a secret");

        var edited = Persona.Edited(before, "calm", "terse", "wary", ["a dog", "a quiet garden", ""], ["fire", "the sea"], "hums", "another secret");

        Assert.Equal([new PersonaPhrase("a dog", MemoryOpenness.Close), new PersonaPhrase("a quiet garden")], edited.Wants);
        Assert.Equal([new PersonaPhrase("fire", MemoryOpenness.Open), new PersonaPhrase("the sea")], edited.Fears);
        Assert.Equal(new PersonaPhrase("hums", MemoryOpenness.Close), edited.Habit);
        Assert.Equal("another secret", edited.Secret);
        Assert.Equal(new PersonaPhrase("a home"), Assert.Single(Persona.Edited(null, "a", "b", "c", ["a home"], [], "", "").Wants));
    }

    [Fact]
    public void An_origin_stored_before_openness_reads_without_it_and_a_judged_one_round_trips()
    {
        Assert.Null(PawnOrigin.FromJson("""{"text":"Ana grew up. She hunted.","source":"Model","tick":0}""")!.Openness);

        var judged = new PawnOrigin("Ana grew up. She hunted.", Openness: [MemoryOpenness.Open, MemoryOpenness.Private]);
        var json = judged.ToJson();

        Assert.Contains("\"openness\":[\"open\",\"private\"]", json, StringComparison.Ordinal);
        Assert.Equal(judged, PawnOrigin.FromJson(json));
        Assert.Null(PawnOrigin.FromJson(json.Replace("\"private\"", "\"hidden\"", StringComparison.Ordinal))!.Openness);
    }

    [Fact]
    public void The_split_s_words_count_only_when_there_is_one_known_word_per_sentence()
    {
        Assert.Equal([MemoryOpenness.Open, MemoryOpenness.Private], JsonRpcTransport.SentenceOpenness(["open", "private"], 2));
        Assert.Null(JsonRpcTransport.SentenceOpenness(["open"], 2));
        Assert.Null(JsonRpcTransport.SentenceOpenness(["open", "hidden"], 2));
        Assert.Null(JsonRpcTransport.SentenceOpenness(null, 1));
    }

    [Fact]
    public void A_translated_persona_keeps_whom_each_phrase_is_told_and_translates_the_secret()
    {
        var persona = new Persona("calm", "terse", "wary", [new PersonaPhrase("a home", MemoryOpenness.Close)], [new PersonaPhrase("fire", MemoryOpenness.Private)],
            new PersonaPhrase("hums", MemoryOpenness.Open), "she lied", Language: SupportedLanguage.English);
        var records = new PawnRecords(null, persona, null, null);
        var sent = PawnTranslation.Plan(records, [], SupportedLanguage.German).SelectMany(b => b).ToList();
        var answer = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["temperament"] = "ruhig", ["speech"] = "knapp", ["outlook"] = "wachsam", ["wants.0"] = "ein Zuhause", ["fears.0"] = "Feuer", ["habit"] = "summt", ["secret"] = "sie log",
        };

        var translated = PawnTranslation.Apply(records, sent, answer, SupportedLanguage.German, text => text).Persona;

        Assert.Contains(sent, t => t.Key == "secret");
        Assert.Equal(new Persona("ruhig", "knapp", "wachsam", [new PersonaPhrase("ein Zuhause", MemoryOpenness.Close)], [new PersonaPhrase("Feuer", MemoryOpenness.Private)],
            new PersonaPhrase("summt", MemoryOpenness.Open), "sie log", Language: SupportedLanguage.German), translated);
    }

    [Fact]
    public void The_full_card_carries_every_want_and_fear_but_never_the_secret()
    {
        var persona = new Persona("calm", "terse", "wary", [new PersonaPhrase("a home"), new PersonaPhrase("a dog")], [new PersonaPhrase("fire")], new PersonaPhrase("hums"), "she lied to Bram");

        var card = PawnCard.Render("Ana", persona, null, null, null);

        Assert.Contains("Wants: a home; a dog.", card, StringComparison.Ordinal);
        Assert.DoesNotContain("lied", card, StringComparison.Ordinal);
    }
}
