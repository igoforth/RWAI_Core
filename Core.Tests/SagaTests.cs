using AICore.Perception;
using AICore.Profiles;
using Xunit.Abstractions;

namespace AICore.Tests;

public class SagaRulesTests
{
    private const int Pawn = 7;

    private static JobResult.Consolidation Result(params ScoredEvent[] events) => new(Pawn, 100, events, "memory");

    [Fact]
    public void The_candidate_is_the_highest_permanent_score_of_nine_or_more_inside_the_window()
    {
        var request = new ConsolidationRequest(Pawn, 10, 100, 5, null);
        Assert.Null(SagaRules.Candidate(request, Result(new ScoredEvent(20, 10, "Lasting", "a"), new ScoredEvent(21, 8, "Permanent", "b"))));
        Assert.Null(SagaRules.Candidate(request, Result(new ScoredEvent(5, 10, "Permanent", "before the window"), new ScoredEvent(101, 10, "Permanent", "after it"))));
        Assert.Null(SagaRules.Candidate(request, Result(new ScoredEvent(30, 11, "Permanent", "out of range"), new ScoredEvent(31, 9, "3", "a number is no class"))));
        Assert.Equal(40, SagaRules.Candidate(request, Result(new ScoredEvent(30, 9, "permanent", "a"), new ScoredEvent(40, 10, "Permanent", "b"), new ScoredEvent(50, 9, "Permanent", "c"))));
        Assert.Equal(60, SagaRules.Candidate(request, Result(new ScoredEvent(30, 10, "Permanent", "a"), new ScoredEvent(60, 10, "Permanent", "b"))));
    }

    private static PawnSaga Full() => new([.. Enumerable.Range(1, SagaLimits.MaxEntries).Select(i => new SagaEntry(i * 100, $"Deed {i}.", i))]);

    [Fact]
    public void A_saga_with_room_takes_the_entry_in_tick_order_and_ignores_retire()
    {
        var current = new PawnSaga([new SagaEntry(100, "First.", 1), new SagaEntry(300, "Third.", 3)]);
        var merged = SagaRules.Merge(current, current.Entries, new SagaEntry(200, "Second.", 2), retire: 0, tick: 400)!;
        Assert.Equal(["First.", "Second.", "Third."], merged.Entries.Select(e => e.Text));
        Assert.Equal(ProfileSource.Model, merged.Source);
        Assert.Equal(400, merged.Tick);
        Assert.Equal("Alone.", SagaRules.Merge(null, [], new SagaEntry(5, "Alone.", 9), null, 6)!.Entries.Single().Text);
    }

    [Fact]
    public void A_full_saga_swaps_the_named_entry_or_drops_the_candidate()
    {
        var full = Full();
        var candidate = new SagaEntry(250, "A new deed.", 99);
        var swapped = SagaRules.Merge(full, full.Entries, candidate, retire: 0, tick: 700)!;
        Assert.Equal(SagaLimits.MaxEntries, swapped.Entries.Count);
        Assert.DoesNotContain(swapped.Entries, e => e.Text == "Deed 1.");
        Assert.Equal("A new deed.", swapped.Entries[1].Text);
        Assert.Null(SagaRules.Merge(full, full.Entries, candidate, retire: -1, tick: 700));
        Assert.Null(SagaRules.Merge(full, full.Entries, candidate, retire: null, tick: 700));
        Assert.Null(SagaRules.Merge(full, full.Entries, candidate, retire: SagaLimits.MaxEntries, tick: 700));
        Assert.Null(SagaRules.Merge(full, full.Entries, candidate, retire: -2, tick: 700));
    }

    [Fact]
    public void A_retire_of_an_entry_the_player_changed_meanwhile_keeps_the_saga()
    {
        var sent = Full();
        var edited = SagaRules.Edit(sent, 2, "Told differently.", 650)!;
        var refilled = new PawnSaga([.. edited.Entries]);
        Assert.Null(SagaRules.Merge(refilled, sent.Entries, new SagaEntry(650, "New.", 98), retire: 2, tick: 700));
        Assert.NotNull(SagaRules.Merge(refilled, sent.Entries, new SagaEntry(650, "New.", 98), retire: 3, tick: 700));
    }

    [Fact]
    public void An_event_already_sung_or_an_empty_text_changes_nothing()
    {
        var current = new PawnSaga([new SagaEntry(100, "First.", 1)]);
        Assert.Null(SagaRules.Merge(current, current.Entries, new SagaEntry(200, "Again.", 1), null, 300));
        Assert.Null(SagaRules.Merge(current, current.Entries, new SagaEntry(200, "   ", 2), null, 300));
        var clipped = SagaRules.Merge(current, current.Entries, new SagaEntry(200, new string('x', 400), 2), null, 300)!;
        Assert.Equal(ProfileLimits.MaxSagaEntry, clipped.Entries[1].Text.Length);
    }

    [Fact]
    public void The_player_edits_removes_and_adds_entries_within_the_cap()
    {
        var current = new PawnSaga([new SagaEntry(100, "First.", 1), new SagaEntry(200, "Second.", 2)]);
        var edited = SagaRules.Edit(current, 1, "Second, retold.", 300)!;
        Assert.Equal("Second, retold.", edited.Entries[1].Text);
        Assert.Equal(200, edited.Entries[1].Tick);
        Assert.Equal(ProfileSource.Player, edited.Source);
        Assert.Single(SagaRules.Edit(current, 0, " ", 300)!.Entries);
        Assert.Null(SagaRules.Edit(current, 2, "nothing there", 300));
        var added = SagaRules.Add(current, "Third.", 300)!;
        Assert.Equal(["First.", "Second.", "Third."], added.Entries.Select(e => e.Text));
        Assert.Null(added.Entries[2].EventSeq);
        Assert.Null(SagaRules.Add(Full(), "One too many.", 900));
    }
}

public class PawnCardTests(ITestOutputHelper output)
{
    private static string Text(int length, string word = "word")
    {
        var text = string.Join(' ', Enumerable.Repeat(word, (length / (word.Length + 1)) + 2));
        return text[..length];
    }

    [Fact]
    public void The_card_reads_persona_origin_saga_oldest_first_memory_then_situation()
    {
        var card = PawnCard.Render(
            "Cheda",
            PersonaOf.Plain("warm", "plain", "hopeful", "a kitchen of his own", "drowning", "hums when he cooks"),
            new PawnOrigin("Cheda grew up scavenging, then cooked for a caravan.", "He grew up scavenging.", "He cooked for a caravan."),
            new PawnSaga([new SagaEntry(200, "He held the gate."), new SagaEntry(100, "He found the colony.")]),
            "Cheda remembers the raid.",
            "Now: cooking.");
        Assert.Equal("""
            Cheda: warm temperament, plain speech, hopeful outlook. Wants: a kitchen of his own. Fears: drowning. Habit: hums when he cooks.
            Origin: Cheda grew up scavenging, then cooked for a caravan.
            Saga:
            - He found the colony.
            - He held the gate.
            Memory: Cheda remembers the raid.
            Now: cooking.

            """, card);
        Assert.Equal("Ana\n", PawnCard.Render("Ana", null, null, null, null));
    }

    [Fact]
    public void A_full_card_at_every_cap_stays_within_the_budget()
    {
        var phrase = Text(ProfileLimits.MaxPersonaPhrase);
        var word = new string('w', ProfileLimits.MaxPersonaWord);
        EquatableList<PersonaPhrase> three = [new(phrase), new(phrase), new(phrase)];
        var persona = new Persona(word, word, word, three, three, new PersonaPhrase(phrase), phrase);
        var origin = new PawnOrigin(Text(ProfileLimits.MaxOrigin), Text(ProfileLimits.MaxOriginPart), Text(ProfileLimits.MaxOriginPart));
        var saga = new PawnSaga([.. Enumerable.Range(0, SagaLimits.MaxEntries).Select(i => new SagaEntry(i, Text(ProfileLimits.MaxSagaEntry)))]);
        var situation = new string('s', (int)(PawnCard.SituationTokens * PawnCard.CharsPerToken));
        var card = PawnCard.Render("Treseapeco Lavexaga", persona, origin, saga, Text(ConsolidationLimits.MaxMemoryLength), situation);
        output.WriteLine($"{card.Length} characters, {PawnCard.Tokens(card)} tokens");
        Assert.True(PawnCard.Tokens(card) <= PawnCard.BudgetTokens, $"{PawnCard.Tokens(card)} tokens");

        // over-long rows are held to the caps too, so the bound holds whatever the ledger holds
        var bloated = PawnCard.Render("Treseapeco Lavexaga", persona with { Wants = [.. Enumerable.Repeat(new PersonaPhrase(Text(500)), 6)] }, origin with { Text = Text(2000) },
            new PawnSaga([.. Enumerable.Range(0, 20).Select(i => new SagaEntry(i, Text(1000)))]), Text(5000), situation);
        Assert.True(PawnCard.Tokens(bloated) <= PawnCard.BudgetTokens, $"{PawnCard.Tokens(bloated)} tokens");
    }
}

public class ProfileTextTests
{
    [Fact]
    public void Clip_joins_lines_and_cuts_at_a_word()
    {
        Assert.Equal("", ProfileText.Clip(null, 10));
        Assert.Equal("a b", ProfileText.Clip(" a\n  b ", 10));
        Assert.Equal("alpha beta", ProfileText.Clip("alpha beta gamma", 12));
        Assert.Equal("abcdefghij", ProfileText.Clip("abcdefghijklmnop", 10));
    }
}
