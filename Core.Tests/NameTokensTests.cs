using AICore.Ledger;
using AICore.Perception;
using AICore.Profiles;

namespace AICore.Tests;

public class NameTokensTests
{
    private const int Black = 419;
    private const int Whale = 233;

    private static readonly NamedText[] Names =
    [
        new(NameKeys.Pawn(Black), "Black"),
        new(NameKeys.PawnFull(Black), "Kaiden 'Black' Harlow"),
        new(NameKeys.Pawn(Whale), "Whale"),
        new(NameKeys.PawnFull(Whale), "Borcoton 'Whale' Marbitasem"),
        new(NameKeys.Colony, "New Tribe"),
        new(NameKeys.Settlement(12), "Riverhold"),
    ];

    private static string Tokenize(string text) => NameTokens.Tokenize(text, Names);

    private static string Pawn(int id, string name) => NameTokens.Token(NameKeys.Pawn(id), name);

    private static string Full(int id, string name) => NameTokens.Token(NameKeys.PawnFull(id), name);

    [Fact]
    public void A_latin_name_between_han_characters_is_a_whole_word()
    {
        Assert.Equal($"她还与{Pawn(Whale, "Whale")}开了句玩笑。", Tokenize("她还与Whale开了句玩笑。"));
    }

    [Fact]
    public void A_placeholder_carries_the_key_and_the_name_it_replaced()
    {
        Assert.Equal("⟦pawn:419|Black⟧ hunted.", Tokenize("Black hunted."));
        Assert.Equal("⟦colony|New Tribe⟧ grew; ⟦settlement:12|Riverhold⟧ held.", Tokenize("New Tribe grew; Riverhold held."));
    }

    [Fact]
    public void The_longest_name_wins_so_a_nickname_inside_a_full_name_is_not_replaced_twice()
    {
        var text = "Borcoton 'Whale' Marbitasem met Whale's brother, Kaiden 'Black' Harlow, and Black.";
        Assert.Equal(
            $"{Full(Whale, "Borcoton 'Whale' Marbitasem")} met {Pawn(Whale, "Whale")}'s brother, {Full(Black, "Kaiden 'Black' Harlow")}, and {Pawn(Black, "Black")}.",
            Tokenize(text));
    }

    [Fact]
    public void Only_whole_words_are_replaced_and_case_matters()
    {
        Assert.Equal("Blackwood and blackened Whales; the whale sang.", Tokenize("Blackwood and blackened Whales; the whale sang."));
        Assert.Equal($"Unblack {Pawn(Black, "Black")}-born ({Pawn(Black, "Black")}).", Tokenize("Unblack Black-born (Black)."));
    }

    [Fact]
    public void A_possessive_keeps_its_suffix_outside_the_placeholder()
    {
        Assert.Equal($"{Pawn(Black, "Black")}'s spear and {Pawn(Black, "Black")}’s bow", Tokenize("Black's spear and Black’s bow"));
    }

    [Fact]
    public void A_name_that_is_a_common_word_is_replaced_only_where_capitalised_as_the_name()
    {
        NamedText[] hope = [new(NameKeys.Pawn(5), "Hope")];
        Assert.Equal($"{NameTokens.Token(NameKeys.Pawn(5), "Hope")} lost hope.", NameTokens.Tokenize("Hope lost hope.", hope));
        Assert.Equal("Without hope, hopeful.", NameTokens.Tokenize("Without hope, hopeful.", hope));
    }

    [Fact]
    public void A_name_absent_from_the_text_changes_nothing()
    {
        const string text = "Nobody here is named.";
        Assert.Same(text, Tokenize(text));
        Assert.Equal("", Tokenize(""));
        Assert.Equal("Black hunted.", NameTokens.Tokenize("Black hunted.", []));
    }

    [Fact]
    public void Scripts_without_spaces_match_the_bare_name()
    {
        NamedText[] names = [new(NameKeys.Pawn(3), "黒田"), new(NameKeys.Colony, "新しい部族"), new(NameKeys.Pawn(4), "철수")];
        Assert.Equal(
            $"{NameTokens.Token(NameKeys.Pawn(3), "黒田")}は{NameTokens.Token(NameKeys.Colony, "新しい部族")}で育った。{NameTokens.Token(NameKeys.Pawn(4), "철수")}가 왔다.",
            NameTokens.Tokenize("黒田は新しい部族で育った。철수가 왔다.", names));
        // a Latin name beside unspaced text still matches; inside a Latin word it does not
        Assert.Equal($"{Pawn(Black, "Black")}は来た。Blackwoodは", Tokenize("Blackは来た。Blackwoodは"));
    }

    [Fact]
    public void Tokenizing_twice_changes_nothing_and_rendering_gives_the_text_back()
    {
        const string text = "Kaiden 'Black' Harlow and Black left New Tribe for Riverhold; Whale stayed.";
        var once = Tokenize(text);
        Assert.Equal(once, NameTokens.Tokenize(once, Names));
        Assert.Equal(text, NameTokens.RenderStored(once));
        Assert.Equal(5, NameTokens.Placeholders(once).Count);
    }

    [Fact]
    public void Rendering_uses_the_current_name_and_falls_back_to_the_stored_one()
    {
        var stored = Tokenize("Black left New Tribe.");
        var current = new Dictionary<string, string>(StringComparer.Ordinal) { [NameKeys.Colony] = "The Kinship of the Stream", [NameKeys.Pawn(Black)] = "" };
        Assert.Equal("Black left The Kinship of the Stream.", NameTokens.Render(stored, k => current.GetValueOrDefault(k)));
        var directory = new NameDirectory(new Dictionary<string, string>(StringComparer.Ordinal) { [NameKeys.Pawn(Black)] = "Ash" });
        Assert.Equal("Ash left New Tribe.", directory.Render(stored));
        Assert.Equal(new Dictionary<string, string>(StringComparer.Ordinal) { [NameKeys.Pawn(Black)] = "Ash" }, directory.Subset([NameKeys.Pawn(Black), NameKeys.Colony]));
    }

    [Fact]
    public void A_broken_placeholder_is_left_as_it_stands()
    {
        foreach (var text in new[] { "⟦pawn:1 Black⟧", "⟦pawn:1|Black", "⟦|Black⟧", "⟦has space|Black⟧" })
            Assert.Equal(text, NameTokens.Render(text, _ => "Ash"));
        Assert.Equal("⟦ Ash⟧", NameTokens.Render("⟦ ⟦pawn:1|Black⟧⟧", _ => "Ash"));
    }

    [Fact]
    public void Names_that_cannot_stand_in_a_placeholder_are_skipped()
    {
        NamedText[] names = [new(NameKeys.Pawn(1), "A"), new(NameKeys.Pawn(2), "Bo|b"), new("bad key", "Cara"), new(NameKeys.Pawn(4), "  Dee  ")];
        Assert.Equal($"A, Bo|b, Cara and {NameTokens.Token(NameKeys.Pawn(4), "Dee")}", NameTokens.Tokenize("A, Bo|b, Cara and Dee", names));
    }

    [Fact]
    public void The_earlier_entry_wins_between_two_keys_with_the_same_name()
    {
        NamedText[] names = [new(NameKeys.Pawn(1), "Black"), new(NameKeys.Pawn(2), "Black")];
        Assert.Equal(NameTokens.Token(NameKeys.Pawn(1), "Black"), NameTokens.Tokenize("Black", names));
    }

    [Fact]
    public void Keys_name_the_pawn_they_stand_for()
    {
        Assert.Equal(Black, NameKeys.PawnOf(NameKeys.Pawn(Black)));
        Assert.Equal(Black, NameKeys.PawnOf(NameKeys.PawnFull(Black)));
        Assert.Null(NameKeys.PawnOf(NameKeys.Colony));
        Assert.Equal([new NamedText(NameKeys.Pawn(1), "Bo")], NameKeys.ForPawn(1, "Bo", "Bo"));
    }

    [Fact]
    public void A_clip_never_cuts_inside_a_placeholder()
    {
        var text = "Ana walked far " + NameTokens.Token(NameKeys.Colony, "New Tribe");
        Assert.Equal("Ana walked far", ProfileText.Clip(text, 20));
    }

    [Fact]
    public void The_stored_parts_map_every_free_text()
    {
        var names = new NameSet(Names);
        var origin = StoredNames.Map(new PawnOrigin("Black grew up.", "Black was a child.", null), names.Tokenize);
        Assert.Equal([Pawn(Black, "Black") + " grew up.", Pawn(Black, "Black") + " was a child.", null], StoredNames.Texts(origin));
        var persona = StoredNames.Map(PersonaOf.Plain("Black", "terse", "wary", "a home for Black", "Whale", "sings to New Tribe", secret: "Black lied to Whale"), names.Tokenize);
        Assert.Equal("Black", persona.Temperament);
        Assert.Equal([$"a home for {Pawn(Black, "Black")}", Pawn(Whale, "Whale"), $"sings to {NameTokens.Token(NameKeys.Colony, "New Tribe")}", $"{Pawn(Black, "Black")} lied to {Pawn(Whale, "Whale")}"],
            StoredNames.Texts(persona));
    }

    [Fact]
    public void A_pawn_card_never_carries_a_placeholder()
    {
        var names = new NameSet(Names);
        var origin = StoredNames.Map(new PawnOrigin("Black grew up in New Tribe."), names.Tokenize);
        var saga = StoredNames.Map(new PawnSaga([new SagaEntry(10, "Black slew Whale.")]), names.Tokenize);
        var card = PawnCard.Render("Ash", null, origin, saga, names.Tokenize("Black misses Whale."), names: k => k == NameKeys.Pawn(Black) ? "Ash" : null);
        Assert.DoesNotContain(NameTokens.Open, card);
        Assert.Contains("Origin: Ash grew up in New Tribe.", card, StringComparison.Ordinal);
        Assert.Contains("- Ash slew Whale.", card, StringComparison.Ordinal);
        Assert.Contains("Memory: Ash misses Whale.", card, StringComparison.Ordinal);
        Assert.DoesNotContain(NameTokens.Open, PawnCard.Render("Ash", null, origin, saga, null));
    }

    [Fact]
    public void A_card_keeps_a_whole_origin_when_a_rename_makes_it_longer_than_its_cap()
    {
        var names = new NameSet(Names);
        var body = new string('x', ProfileLimits.MaxOrigin - 60) + ". Black went to New Tribe, where Whale waited.";
        var stored = StoredNames.Map(new PawnOrigin(ProfileText.Clip(body, ProfileLimits.MaxOrigin)), names.Tokenize);
        var card = PawnCard.Render("Black", null, stored, null, null, names: k => k == NameKeys.Colony ? "The Kinship of the Lake" : null);
        Assert.Contains("Black went to The Kinship of the Lake, where Whale waited.", card, StringComparison.Ordinal);
    }

    [Fact]
    public void A_rendered_part_far_over_its_cap_is_cut_at_its_last_sentence()
    {
        var text = new string('a', ProfileLimits.MaxOrigin / 2 + 25) + ". " + new string('b', ProfileLimits.MaxOrigin) + ".";
        Assert.Equal(new string('a', ProfileLimits.MaxOrigin / 2 + 25) + ".", ProfileText.Fit(text, ProfileLimits.MaxOrigin));
        Assert.Equal("short.", ProfileText.Fit("short.", ProfileLimits.MaxOrigin));
    }

    [Fact]
    public void A_merged_saga_entry_is_clipped_then_stored_with_placeholders()
    {
        var names = new NameSet(Names);
        var merged = SagaRules.Merge(null, [], new SagaEntry(5, "Black slew Whale. " + new string('x', 400), 9), null, 6, store: names.Tokenize)!;
        var text = merged.Entries.Single().Text;
        Assert.StartsWith($"{Pawn(Black, "Black")} slew {Pawn(Whale, "Whale")}.", text, StringComparison.Ordinal);
        Assert.True(NameTokens.RenderStored(text).Length <= ProfileLimits.MaxSagaEntry);
    }

    [Fact]
    public void The_migration_rewrites_only_rows_whose_text_changes()
    {
        var names = new NameSet(Names);
        var key = ProfileText.Key(Black);
        StateRow Row(long seq, string kind, string json) => new(seq, "T", kind, key, json);
        var rows = new[]
        {
            Row(1, PawnOrigin.Kind, new PawnOrigin("Black grew up in New Tribe.", "Black was small.", null).ToJson()),
            Row(2, Persona.Kind, PersonaOf.Plain("calm", "terse", "wary", "a quiet life", "fire", "hums").ToJson()),
            Row(3, PawnSaga.Kind, new PawnSaga([new SagaEntry(10, "Black slew Whale.", 4)]).ToJson()),
            Row(4, PawnMemoryState.Kind, new PawnMemoryState("Black misses Whale.", 9, 10, 2).ToJson()),
            Row(5, PawnMemoryState.Kind, new PawnMemoryState("Black misses Whale.", 9, 10, 2).ToJson()) with { Key = "colony" },
        };
        var plan = NameMigration.Plan(rows, pawn => pawn == Black ? names : NameSet.Empty);
        Assert.Equal([(PawnOrigin.Kind, 1L), (PawnSaga.Kind, 3L), (PawnMemoryState.Kind, 4L)], plan.Select(r => (r.Kind, r.ReadSeq)));
        var origin = PawnOrigin.FromJson(plan[0].PayloadJson)!;
        Assert.Equal($"{Pawn(Black, "Black")} grew up in {NameTokens.Token(NameKeys.Colony, "New Tribe")}.", origin.Text);
        Assert.Equal($"{Pawn(Black, "Black")} was small.", origin.Childhood);
        Assert.Equal(4, PawnSaga.FromJson(plan[1].PayloadJson)!.Entries.Single().EventSeq);
        Assert.Equal(new PawnMemoryState($"{Pawn(Black, "Black")} misses {Pawn(Whale, "Whale")}.", 9, 10, 2), PawnMemoryState.FromJson(plan[2].PayloadJson));
        // a second pass finds nothing left to do
        var again = plan.Select(r => new StateRow(r.ReadSeq + 10, "T", r.Kind, r.Key, r.PayloadJson));
        Assert.Empty(NameMigration.Plan(again, _ => names));
    }

    [Fact]
    public void A_payload_names_its_people_as_it_recorded_them()
    {
        var death = new EventPayload.Death(new PawnRef(Whale, "Whale"), "raider", "a club", new PawnRef(Black, "Black"));
        Assert.Equal([new PawnRef(Whale, "Whale"), new PawnRef(Black, "Black")], PayloadPeople.Of(death));
        Assert.Empty(PayloadPeople.Of(new EventPayload.Note("x")));
    }

    [Fact]
    public void An_unnamed_pawn_is_no_name()
    {
        const int GuineaPig = 31;
        var thought = new EventPayload.Thought(new PawnRef(Black, "Black"), "BondedAnimalDied", "bonded animal died", -10, new PawnRef(GuineaPig, "guinea pig", Unnamed: true));
        var stored = new StoredEvent(1, "T", 0, EventKind.Thought, 5, 1, thought.ToJson());
        Assert.Equal([new NamedText(NameKeys.Pawn(Black), "Black")], PayloadPeople.Names([stored]));
        // the flag travels in the payload and is left out for a named pawn
        Assert.Contains("\"unnamed\":true", thought.ToJson(), StringComparison.Ordinal);
        Assert.DoesNotContain("unnamed", new EventPayload.Note("x").ToJson(), StringComparison.Ordinal);
    }

    [Fact]
    public void A_label_renders_in_the_current_language_and_is_never_a_name()
    {
        const int GuineaPig = 31;
        var directory = new NameDirectory(
            new Dictionary<string, string>(StringComparer.Ordinal) { [NameKeys.Pawn(Black)] = "Ash" },
            new Dictionary<string, string>(StringComparer.Ordinal) { [NameKeys.Pawn(GuineaPig)] = "豚鼠" });
        var text = $"{Pawn(Black, "Black")} misses the {Pawn(GuineaPig, "guinea pig")}.";
        Assert.Equal("Ash misses the 豚鼠.", directory.Render(text));
        Assert.Equal($"{Pawn(Black, "Black")} misses the 豚鼠.", directory.RenderLabels(text));
        Assert.True(directory.IsLabel(NameKeys.Pawn(GuineaPig)));
        Assert.Null(directory.Resolve(NameKeys.Pawn(GuineaPig)));
        // a job's names hold Black under both names and nothing of the guinea pig
        Assert.Equal([new NamedText(NameKeys.Pawn(Black), "Ash"), new NamedText(NameKeys.Pawn(Black), "Black")], directory.Known(NameTokens.Placeholders(text)));
        Assert.Equal("豚鼠", directory.Subset([NameKeys.Pawn(GuineaPig)])[NameKeys.Pawn(GuineaPig)]);
    }

    [Fact]
    public void A_conversation_names_its_speakers_its_subject_and_the_placeholders_of_its_lines()
    {
        const int GuineaPig = 31;
        const int Drifter = 50;
        var black = new PawnRef(Black, "Black");
        var whale = new PawnRef(Whale, "Whale");
        var chat = new EventPayload.Conversation("interaction", "Chitchat", 7, 100, black, [black, whale], new PawnRef(GuineaPig, "guinea pig", Unnamed: true), "the kitchen",
            [
                new ConversationLine(0, $"{Pawn(Whale, "Whale")}, have you seen {Pawn(Drifter, "Okamoto")}?"),
                new ConversationLine(1, $"Only the {Pawn(GuineaPig, "guinea pig")}."),
            ],
            null, "none");
        Assert.Equal([black, whale, new PawnRef(GuineaPig, "guinea pig", Unnamed: true)], PayloadPeople.Of(chat));
        Assert.Equal(3, PayloadPeople.Placeholders(chat).Count());
        // the speakers under the names they recorded, then the lines' placeholders under their stored names, the
        // unnamed subject in neither
        var stored = new StoredEvent(1, "T", 0, EventKind.Conversation, 3, 1, chat.ToJson());
        Assert.Equal(
            [new NamedText(NameKeys.Pawn(Black), "Black"), new NamedText(NameKeys.Pawn(Whale), "Whale"), new NamedText(NameKeys.Pawn(Whale), "Whale"), new NamedText(NameKeys.Pawn(Drifter), "Okamoto")],
            PayloadPeople.Names([stored]));
        // a conversation about nobody with no lines names its speakers alone
        var quiet = chat with { About = null, Lines = [] };
        Assert.Equal([black, whale], PayloadPeople.Of(quiet));
        Assert.Empty(PayloadPeople.Placeholders(quiet));
    }

    [Fact]
    public void A_discarded_unnamed_pawn_goes_as_a_word_and_a_discarded_named_one_as_a_name()
    {
        const int GuineaPig = 36639;
        const int Drifter = 50;
        var directory = new NameDirectory(new Dictionary<string, string>(StringComparer.Ordinal) { [NameKeys.Pawn(Black)] = "Ash" });
        var text = $"{Pawn(Black, "Black")} misses the {Pawn(GuineaPig, "guinea pig")} and {Pawn(Drifter, "Okamoto")}.";
        var placeholders = NameTokens.Placeholders(text);
        Assert.Equal([Drifter, GuineaPig], directory.Unresolved(placeholders).Order());
        var gone = directory.Gone(placeholders, new HashSet<int> { GuineaPig });
        Assert.Equal(new Dictionary<string, string>(StringComparer.Ordinal) { [NameKeys.Pawn(GuineaPig)] = "guinea pig" }, gone);
        var run = directory.WithLabels(gone);
        Assert.Equal($"{Pawn(Black, "Black")} misses the guinea pig and {Pawn(Drifter, "Okamoto")}.", run.RenderLabels(text));
        // the run's names keep the drifter under his stored name and nothing of the guinea pig
        Assert.Equal(
            [new NamedText(NameKeys.Pawn(Black), "Ash"), new NamedText(NameKeys.Pawn(Black), "Black"), new NamedText(NameKeys.Pawn(Drifter), "Okamoto")],
            run.Known(placeholders));
        // no history of the pawn being unnamed leaves every placeholder as it is
        Assert.Empty(directory.Gone(placeholders, new HashSet<int>()));
    }
}

public class StoredNamesLedgerTests : LedgerTest
{
    private const int Pawn = 7;
    private const int Other = 8;

    [Fact]
    public async Task Apply_stores_reasons_and_memory_with_the_jobs_names()
    {
        await using var session = OpenSession(OpenFile());
        var a = session.Append(new EventEnvelope(10, 5,
            new EventPayload.Death(new PawnRef(Other, "Bo"), "colonist", null, new PawnRef(Pawn, "Ana")),
            [new EventPawn(Pawn, PawnRole.Doer), new EventPawn(Other, PawnRole.Victim)]));
        await session.FlushAsync();
        var people = StoredNameInputs.WindowPeople(session, Pawn, 0, a);
        Assert.Equal([new NamedText(NameKeys.Pawn(Other), "Bo"), new NamedText(NameKeys.Pawn(Pawn), "Ana")], people);
        var names = new NameSet([new NamedText(NameKeys.Pawn(Pawn), "Ana"), .. people]);
        var request = new ConsolidationRequest(Pawn, 0, a, 1, null);
        _ = ConsolidationLedger.Apply(session, request, new JobResult.Consolidation(Pawn, a, [new ScoredEvent(a, 9, "permanent", "Ana killed Bo")], "Ana cannot forget Bo."), 20, names);
        await session.FlushAsync();

        var ana = NameTokens.Token(NameKeys.Pawn(Pawn), "Ana");
        var bo = NameTokens.Token(NameKeys.Pawn(Other), "Bo");
        Assert.Equal($"{ana} killed {bo}", session.Query.SalienceForPawn(Pawn).Single().Reason);
        Assert.Equal($"{ana} cannot forget {bo}.", PawnMemoryState.FromJson(session.LatestState(PawnMemoryState.Kind, "7")!.PayloadJson)!.Text);
        Assert.Equal([NameKeys.Pawn(Pawn), NameKeys.Pawn(Other)], StoredNameInputs.PawnPlaceholders(session, Pawn).Select(p => p.Key).Distinct(StringComparer.Ordinal));
        // the event keeps the names it recorded
        Assert.DoesNotContain(NameTokens.Open, session.Query.EventsBySeq([a]).Single().PayloadJson);
    }

    [Fact]
    public async Task A_window_names_the_speakers_of_its_conversations()
    {
        await using var session = OpenSession(OpenFile());
        var ana = new PawnRef(Pawn, "Ana");
        var bo = new PawnRef(Other, "Bo");
        var chat = session.Append(new EventEnvelope(10, 3,
            new EventPayload.Conversation("interaction", "Chitchat", null, 10, bo, [bo, ana], null, "the kitchen", [new ConversationLine(0, $"{NameTokens.Token(NameKeys.Settlement(4), "Riverhold")} is cold.")], null, "none"),
            [new EventPawn(Other, PawnRole.Doer), new EventPawn(Pawn, PawnRole.Subject)]));
        await session.FlushAsync();
        Assert.Equal(
            [new NamedText(NameKeys.Pawn(Other), "Bo"), new NamedText(NameKeys.Pawn(Pawn), "Ana"), new NamedText(NameKeys.Settlement(4), "Riverhold")],
            StoredNameInputs.WindowPeople(session, Pawn, 0, chat));
    }

    [Fact]
    public async Task The_anchors_name_the_people_of_the_top_memories_a_rebuild_window_has_reached()
    {
        const int Third = 9;
        await using var session = OpenSession(OpenFile());
        var early = session.Append(new EventEnvelope(10, 5,
            new EventPayload.Death(new PawnRef(Other, "Bo"), "colonist", null, new PawnRef(Pawn, "Ana")),
            [new EventPawn(Pawn, PawnRole.Doer), new EventPawn(Other, PawnRole.Victim)]));
        var late = session.Append(new EventEnvelope(20, 5,
            new EventPayload.Downed(new PawnRef(Third, "Cy"), "colonist", "a bite", new PawnRef(Pawn, "Ana")),
            [new EventPawn(Pawn, PawnRole.Doer), new EventPawn(Third, PawnRole.Victim)]));
        _ = session.SetSalience(Pawn, early, 9, MemoryDecay.Permanent, "Ana killed Bo");
        _ = session.SetSalience(Pawn, late, 6, MemoryDecay.Lasting, "Ana downed Cy");
        await session.FlushAsync();

        Assert.Equal(
            [NameKeys.Pawn(Other), NameKeys.Pawn(Pawn), NameKeys.Pawn(Third)],
            StoredNameInputs.AnchorPeople(session, Pawn, 30).Select(p => p.Key).Distinct(StringComparer.Ordinal));
        // a rebuild window anchors only on what it has reached, and its first window on nothing
        Assert.Equal([NameKeys.Pawn(Other), NameKeys.Pawn(Pawn)], StoredNameInputs.AnchorPeople(session, Pawn, 30, early).Select(p => p.Key));
        Assert.Empty(StoredNameInputs.AnchorPeople(session, Pawn, 30, 0));
    }

    [Fact]
    public async Task History_tells_a_discarded_unnamed_pawn_from_a_named_one()
    {
        const int GuineaPig = 36639;
        const int Drifter = 50;
        await using var session = OpenSession(OpenFile());
        // the guinea pig is only the thought's other pawn, never among the event's pawns
        _ = session.Append(new EventEnvelope(10, 5,
            new EventPayload.Thought(new PawnRef(Pawn, "Ana"), "BondedAnimalDied", "bonded animal died", -10, new PawnRef(GuineaPig, "guinea pig", Unnamed: true)),
            [new EventPawn(Pawn, PawnRole.Subject)]));
        _ = session.Append(new EventEnvelope(20, 5,
            new EventPayload.Death(new PawnRef(Drifter, "Okamoto"), "drifter", null, null),
            [new EventPawn(Drifter, PawnRole.Subject)]));
        await session.FlushAsync();
        Assert.Equal([GuineaPig], StoredNameInputs.Unnamed(session, Pawn, new HashSet<int> { GuineaPig, Drifter }));
        Assert.Empty(StoredNameInputs.Unnamed(session, Pawn, new HashSet<int>()));
    }
}
