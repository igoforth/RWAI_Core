using AICore.Conversations;
using AICore.Ledger;
using AICore.Profiles;

namespace AICore.Tests;

public class TopicPoolTests
{
    private static TopicProfile Profile(bool sharedSaga = false) => new(
        [new TopicSagaEntry(5_000, "Odile pulled Bram out of the burning storeroom.", sharedSaga)],
        [new PersonaPhrase("a full kitchen and a table where everyone eats")],
        [new PersonaPhrase("fire")],
        new PersonaPhrase("hums while she works"),
        null);

    private static Persona Persona(string secret = "she left her brother to the raiders") => new("warm", "plain", "hopeful",
        [new PersonaPhrase("a full kitchen", MemoryOpenness.Open), new PersonaPhrase("a child of her own", MemoryOpenness.Close), new PersonaPhrase("her brother found")],
        [new PersonaPhrase("fire", MemoryOpenness.Open), new PersonaPhrase("being left behind")],
        new PersonaPhrase("hums while she works", MemoryOpenness.Close),
        secret);

    private static TopicMemory Memory(long seq, int score, MemoryDecay decay = MemoryDecay.Ordinary, bool shared = false) =>
        new(seq, "Raid", "she held the door", score, decay, score, 2, "2 days ago", shared);

    [Fact]
    public void The_pool_holds_every_kind_with_its_label_and_base()
    {
        var pool = TopicPool.Build([Memory(10, 6, shared: true)], Profile(), [new TopicSituation(TopicKind.Gear, "MeleeWeapon_Knife", "a plasteel knife")]);

        var memory = Assert.Single(pool, i => i.Kind == TopicKind.Memory);
        Assert.Equal(("shared, 2 days ago", "Raid; she held the door", 0.6), (memory.Label, memory.Text, memory.Base));
        Assert.True(memory.Shared);
        Assert.Equal(TopicPool.SagaBase, Assert.Single(pool, i => i.Kind == TopicKind.Saga).Base);
        Assert.Equal("to tell", Assert.Single(pool, i => i.Kind == TopicKind.Saga).Label);
        Assert.Equal(MemoryOpenness.Close, Assert.Single(pool, i => i.Kind == TopicKind.Fear).Openness);
        Assert.Equal(MemoryOpenness.Open, Assert.Single(pool, i => i.Kind == TopicKind.Want).Openness);
        Assert.Equal(("worn or carried", TopicPool.SituationBase), (Assert.Single(pool, i => i.Kind == TopicKind.Gear).Label, pool.Single(i => i.Kind == TopicKind.Gear).Base));
        Assert.Equal("memory:10", memory.Id);
    }

    [Fact]
    public void Each_want_and_fear_is_its_own_item_with_its_judged_openness_and_the_first_keeps_the_old_key()
    {
        var pool = TopicPool.Build([], TopicProfile.For([], Persona(), 0.25), []);

        Assert.Equal([("want", MemoryOpenness.Open), ("want.1", MemoryOpenness.Close), ("want.2", MemoryOpenness.Open)],
            pool.Where(i => i.Kind == TopicKind.Want).Select(i => (i.Key, i.Openness)));
        // an unjudged fear counts as close, a judged one keeps its word
        Assert.Equal([("fear", MemoryOpenness.Open), ("fear.1", MemoryOpenness.Close)], pool.Where(i => i.Kind == TopicKind.Fear).Select(i => (i.Key, i.Openness)));
        Assert.Equal(MemoryOpenness.Close, Assert.Single(pool, i => i.Kind == TopicKind.Habit).Openness);
        Assert.Equal("want:want", pool.First(i => i.Kind == TopicKind.Want).Id);
    }

    [Theory]
    [InlineData(0.65, false)]
    [InlineData(0.9, true)]
    [InlineData(1.0, true)]
    public void The_secret_is_an_item_only_for_a_listener_close_enough_and_always_private(double closeness, bool offered)
    {
        var pool = TopicPool.Build([], TopicProfile.For([], Persona(), closeness), []);

        var secret = pool.Where(i => i.Kind == TopicKind.Secret).ToList();
        Assert.Equal(offered, secret.Count == 1);
        if (offered) Assert.Equal(("secret", MemoryOpenness.Private, "something kept from all but the closest"), (secret[0].Key, secret[0].Openness, secret[0].Label));
        Assert.DoesNotContain(TopicPool.Build([], TopicProfile.For([], Persona(secret: ""), 1.0), []), i => i.Kind == TopicKind.Secret);
    }

    [Fact]
    public void A_memory_scored_eight_or_more_is_said_only_to_someone_close()
    {
        var pool = TopicPool.Build([Memory(1, 7), Memory(2, 8)], TopicProfile.Empty, []);

        Assert.Equal([MemoryOpenness.Open, MemoryOpenness.Close], pool.Select(i => i.Openness));
    }

    [Fact]
    public void A_judged_memory_keeps_the_word_consolidation_gave_it_whatever_its_score()
    {
        var pool = TopicPool.Build(
            [Memory(1, 9) with { Openness = MemoryOpenness.Open }, Memory(2, 3) with { Openness = MemoryOpenness.Private }],
            TopicProfile.Empty with { Saga = [new TopicSagaEntry(5, "She held the gate alone.", false, MemoryOpenness.Close), new TopicSagaEntry(6, "She sang at the wedding.", false)] },
            []);

        Assert.Equal([MemoryOpenness.Open, MemoryOpenness.Private], pool.Where(i => i.Kind == TopicKind.Memory).Select(i => i.Openness));
        // a saga entry is as open as its event was judged; a deed nobody judged is the colony's to sing
        Assert.Equal([MemoryOpenness.Close, MemoryOpenness.Open], pool.Where(i => i.Kind == TopicKind.Saga).Select(i => i.Openness));
    }

    [Fact]
    public void A_private_memory_weighs_a_fifteenth_of_an_open_one_with_a_friend_and_nearly_all_with_a_lover()
    {
        var friend = TopicWeights.Closeness(30, TopicTie.None);
        var lover = TopicWeights.Closeness(30, TopicTie.Partner);

        Assert.Equal(0.065, TopicWeights.Willing(MemoryOpenness.Private, friend) / TopicWeights.Willing(MemoryOpenness.Open, friend), 4);
        Assert.Equal(0.1, TopicWeights.Willing(MemoryOpenness.Private, lover), 4);
        Assert.Equal(1.0, TopicWeights.Willing(MemoryOpenness.Close, lover), 4);
    }

    [Theory]
    [InlineData(null, 7, MemoryOpenness.Open)]
    [InlineData(null, 8, MemoryOpenness.Close)]
    [InlineData(MemoryOpenness.Private, 2, MemoryOpenness.Private)]
    [InlineData(MemoryOpenness.Open, 10, MemoryOpenness.Open)]
    public void An_unjudged_row_reads_by_today_s_rule(MemoryOpenness? judged, int score, MemoryOpenness expected) =>
        Assert.Equal(expected, MemoryOpennessRules.Effective(judged, score));

    [Fact]
    public void A_memory_without_its_reason_is_its_event_alone_and_a_saw_item_is_dated()
    {
        var pool = TopicPool.Build([Memory(1, 5) with { Reason = null }], TopicProfile.Empty, [new TopicSituation(TopicKind.Saw, "44", "Bram went down", "3 hours ago")]);

        Assert.Equal("Raid", pool[0].Text);
        Assert.Equal(("to tell, 3 hours ago", "Bram went down"), (pool[1].Label, pool[1].Text));
    }

    [Fact]
    public void Each_item_is_held_to_its_size_as_measured()
    {
        var long_ = string.Join(' ', Enumerable.Repeat("word", 200)) + ".";
        var han = new string('火', 300) + "。";
        var pool = TopicPool.Build([], TopicProfile.Empty with { Wants = [new PersonaPhrase(long_)], Fears = [new PersonaPhrase(han)] }, []);

        Assert.All(pool, i => Assert.InRange(SituationText.Measure(i.Text), 1, TopicPool.MaxItemChars));
    }

    [Fact]
    public void The_labels_come_from_the_phrases()
    {
        var phrases = TopicPhrases.English with { Shared = "gemeinsam erlebt, {0}", Want = "ein Wunsch" };
        var pool = TopicPool.Build([Memory(1, 5, shared: true)], TopicProfile.Empty with { Wants = [new PersonaPhrase("Brot")] }, [], phrases);

        Assert.Equal(["gemeinsam erlebt, 2 days ago", "ein Wunsch"], pool.Select(i => i.Label));
    }
}

public class TopicWeightTests
{
    private static TopicItem Item(TopicKind kind, MemoryDecay? decay = null, int? score = null, double age = 0, bool shared = false) =>
        new(kind, "k", 0.5, MemoryOpenness.Open, shared, "label", "text", decay, score, age);

    [Theory]
    [InlineData(-80, TopicTie.None, 0.0)]
    [InlineData(0, TopicTie.None, 0.25)]
    [InlineData(38, TopicTie.None, 0.65)]
    [InlineData(70, TopicTie.None, 0.9)]
    [InlineData(-30, TopicTie.Partner, 1.0)]
    [InlineData(0, TopicTie.CloseKin, 0.9)]
    [InlineData(0, TopicTie.Kin, 0.6)]
    [InlineData(70, TopicTie.Kin, 0.9)]
    public void Closeness_is_the_opinion_band_raised_by_a_tie(int opinion, TopicTie tie, double expected) =>
        Assert.Equal(expected, TopicWeights.Closeness(opinion, tie), 3);

    [Fact]
    public void Willingness_falls_with_closeness_for_what_is_said_to_few()
    {
        Assert.Equal(1.0, TopicWeights.Willing(MemoryOpenness.Open, 0));
        Assert.Equal(0.4225, TopicWeights.Willing(MemoryOpenness.Close, 0.65), 4);
        Assert.Equal(0.065, TopicWeights.Willing(MemoryOpenness.Private, 0.65), 4);
    }

    [Fact]
    public void Each_kind_of_talk_has_its_taste()
    {
        // chitchat: recent, light and at hand; never the heavy
        Assert.Equal(2.25, TopicWeights.Fit("Chitchat", Item(TopicKind.Memory, MemoryDecay.Ordinary, 4, age: 1), true), 3);
        Assert.Equal(0.09, TopicWeights.Fit("Chitchat", Item(TopicKind.Memory, MemoryDecay.Permanent, 9, age: 10), true), 3);
        Assert.Equal(1.5, TopicWeights.Fit("Chitchat", Item(TopicKind.Nearby), true));
        Assert.Equal(0.3, TopicWeights.Fit("Chitchat", Item(TopicKind.Fear), true));
        // deep talk: what lasts and what the pawn wants and fears
        Assert.Equal(2.0, TopicWeights.Fit("DeepTalk", Item(TopicKind.Memory, MemoryDecay.Lasting, 6), true));
        Assert.Equal(1.75, TopicWeights.Fit("DeepTalk", Item(TopicKind.Fear), true));
        Assert.Equal(0.3, TopicWeights.Fit("DeepTalk", Item(TopicKind.Job), true));
        // a slight's initiator uses what it has on the listener; the recipient answers from anything
        Assert.Equal(1.0, TopicWeights.Fit("Insult", Item(TopicKind.Memory, MemoryDecay.Ordinary, 5, shared: true), true));
        Assert.Equal(0.2, TopicWeights.Fit("Insult", Item(TopicKind.Want), true));
        Assert.Equal(1.0, TopicWeights.Fit("Insult", Item(TopicKind.Want), false));
        Assert.Equal(2.0, TopicWeights.Fit("KindWords", Item(TopicKind.Saga, shared: true), true));
        // a rolled outcome: what the two share, the one who answers most, and what each wants; never the passing
        Assert.Equal(2.0, TopicWeights.Fit("MarriageProposal", Item(TopicKind.Memory, MemoryDecay.Lasting, 6, shared: true), false));
        Assert.Equal(1.5, TopicWeights.Fit("RomanceAttempt", Item(TopicKind.Want), true));
        Assert.Equal(0.3, TopicWeights.Fit("Breakup", Item(TopicKind.Memory, MemoryDecay.Fleeting, 2, shared: true), false));
    }

    [Theory]
    [InlineData("RomanceAttempt")]
    [InlineData("MarriageProposal")]
    [InlineData("Breakup")]
    public void A_rolled_outcome_never_draws_the_moment_s_situational_items(string def)
    {
        foreach (var kind in new[] { TopicKind.Job, TopicKind.Gear, TopicKind.Nearby, TopicKind.Feeling, TopicKind.Saw })
        {
            Assert.Equal(0, TopicWeights.Fit(def, Item(kind), true));
            Assert.Equal(0, TopicWeights.Fit(def, Item(kind), false));
        }
        Assert.Equal(1.5, TopicWeights.Fit(def, Item(TopicKind.Saga), true));
        Assert.Equal(1.25, TopicWeights.Fit(def, Item(TopicKind.Fear), true));
        Assert.True(TopicWeights.Fit(def, Item(TopicKind.Memory, MemoryDecay.Ordinary, 5, shared: true), true) > TopicWeights.Fit(def, Item(TopicKind.Habit), true));
    }

    [Fact]
    public void An_asker_with_only_its_current_job_and_a_want_brings_up_the_want()
    {
        // the romance that opened on "Wandering again": the asker's pool held its job beside the profile parts
        var wander = new TopicItem(TopicKind.Job, "Wait_Wander", TopicPool.SituationBase, MemoryOpenness.Open, false, "busy with", "wandering");
        var want = new TopicItem(TopicKind.Want, "want", TopicPool.WantBase, MemoryOpenness.Open, false, "a want", "a home of their own");
        for (var seed = 0; seed < 200; seed++)
        {
            var weighted = new[] { wander, want }.Select(i => (i, i.Base * TopicWeights.Fit("RomanceAttempt", i, initiator: true)));
            Assert.Equal([want], TopicSampler.Draw(weighted, 1, seed));
        }
    }

    [Fact]
    public void A_prisoner_answers_from_its_past_and_wants_more_than_from_its_cell()
    {
        Assert.Equal(1.5, TopicWeights.Fit("RecruitAttempt", Item(TopicKind.Want), false));
        Assert.Equal(1.5, TopicWeights.Fit("RecruitAttempt", Item(TopicKind.Secret), false));
        Assert.Equal(1.0, TopicWeights.Fit("RecruitAttempt", Item(TopicKind.Feeling), false));
        Assert.Equal(0.3, TopicWeights.Fit("RecruitAttempt", Item(TopicKind.Job), false));
        Assert.Equal(0.5, TopicWeights.Fit("RecruitAttempt", Item(TopicKind.Memory, MemoryDecay.Fleeting, 3), false));
    }

    [Theory]
    [InlineData("RomanceAttempt", false, 1, 2)]
    [InlineData("MarriageProposal", true, 1, 1)]
    [InlineData("FightAftermath", false, 0, 0)]
    [InlineData("FightAftermathAlone", false, 0, 0)]
    [InlineData("MentalBreak", false, 0, 0)]
    [InlineData("RecruitAttempt", false, 0, 1)]
    public void The_new_kinds_draw_their_counts(string def, bool small, int initiator, int recipient) =>
        Assert.Equal((initiator, recipient), TopicSampler.Counts(def, small, 0));
}

public class TopicLedgerTests
{
    private const long Day = DecayPolicy.TicksPerDay;

    private static EventPayload.Conversation Talk(long tick, string? gist, params TopicRef[] topics) => new(
        "interaction", "Chitchat", 1, tick, new PawnRef(1, "Ada"), [new PawnRef(1, "Ada"), new PawnRef(2, "Bo")], null, "", [new ConversationLine(0, "Hi.")], null, "none",
        gist, topics.Length > 0 ? topics : null);

    private static readonly TopicItem Raid = new(TopicKind.Memory, "10", 0.6, MemoryOpenness.Open, false, "", "Raid");

    [Fact]
    public void An_item_told_to_this_listener_is_cut_and_recovers()
    {
        var ledger = new TopicLedger();
        ledger.Add(Talk(0, "the raid", new TopicRef(0, "memory", "10", Told: true)));

        Assert.Equal(0.25, ledger.Told(1, 2, Raid, 0), 3);
        Assert.Equal(0.475, ledger.Told(1, 2, Raid, 10 * Day), 3);
        Assert.Equal(0.870, ledger.Told(1, 2, Raid, 30 * Day), 3);
        // Bo did not tell it, and the item is not a shared one: Bo's own raid weighs in full
        Assert.Equal(1.0, ledger.Told(2, 1, Raid, Day));
    }

    [Fact]
    public void A_shared_recollection_is_cut_for_the_pair_whoever_raised_it()
    {
        var ledger = new TopicLedger();
        ledger.Add(Talk(0, null, new TopicRef(1, "memory", "10", Told: false)));

        Assert.Equal(0.25, ledger.Told(1, 2, Raid with { Shared = true }, 0), 3);
        Assert.Equal(1.0, ledger.Told(1, 2, Raid, 0));
    }

    [Fact]
    public void Telling_anyone_else_today_cuts_it_lightly()
    {
        var ledger = new TopicLedger();
        var withCy = Talk(0, null, new TopicRef(0, "memory", "10", Told: true)) with { Speakers = [new PawnRef(1, "Ada"), new PawnRef(3, "Cy")] };
        ledger.Add(withCy);

        Assert.Equal(0.7, ledger.Told(1, 2, Raid, Day / 2), 3);
        Assert.Equal(1.0, ledger.Told(1, 2, Raid, 2 * Day));
    }

    [Fact]
    public void The_pair_s_last_talks_come_newest_first_inside_the_window()
    {
        var ledger = TopicLedger.From([]);
        foreach (var (tick, gist) in new[] { (0L, "old"), (20 * Day, "the wood"), (20 * Day + 5_000, null), (21 * Day, "the bread"), (21 * Day + 10, "the clay") })
            ledger.Add(Talk(tick, gist));

        var talks = ledger.Talks(2, 1, 21 * Day + 100);

        Assert.Equal(["the clay", "the bread", null], talks.Select(t => t.Gist));
        Assert.Empty(ledger.Talks(1, 2, 60 * Day));
        Assert.Empty(ledger.Talks(1, 3, 21 * Day));
    }

    [Fact]
    public void A_pawn_s_recent_conversations_come_newest_first_monologues_and_endings_included()
    {
        var ledger = new TopicLedger();
        ledger.Add(Talk(10, "the stew"));
        ledger.Add(Talk(20, null) with { Def = "RomanceAttempt", Ending = "romance_accepted" });
        ledger.Add(Talk(30, null) with { Trigger = "mental_break", Def = null, Speakers = [new PawnRef(2, "Bo")] });
        ledger.Add(Talk(40, "the clay") with { Speakers = [new PawnRef(3, "Cy"), new PawnRef(4, "Di")] });

        var ada = ledger.Recent(1, 8);
        Assert.Equal([20L, 10L], ada.Select(t => t.Tick));
        Assert.Equal("romance_accepted", ada[0].Ending);
        Assert.Equal(["mental_break", "interaction", "interaction"], ledger.Recent(2, 8).Select(t => t.Trigger));
        Assert.Single(ledger.Recent(2, 1));
        // a monologue is nobody's pair talk
        Assert.Equal(2, ledger.Talks(1, 2, 100).Count);
    }

    [Fact]
    public void The_index_reads_the_stored_conversations()
    {
        var stored = new StoredEvent(9, "T", 500, EventKind.Conversation, 1, 1, Talk(500, "the stew", new TopicRef(0, "want", "want", true)).ToJson());

        var ledger = TopicLedger.From([stored]);

        Assert.Equal("the stew", Assert.Single(ledger.Talks(1, 2, 600)).Gist);
        Assert.Equal(0.25, ledger.Told(1, 2, new TopicItem(TopicKind.Want, "want", 0.5, MemoryOpenness.Open, false, "", "x"), 500), 3);
    }
}

public class TopicSamplerTests
{
    private static (TopicItem, double) Weighted(string key, double weight, TopicKind kind = TopicKind.Saga, MemoryDecay? decay = null) =>
        (new TopicItem(kind, key, weight, MemoryOpenness.Open, false, "", key, decay), weight);

    [Fact]
    public void The_same_seed_draws_the_same_items_and_another_seed_others()
    {
        var pool = Enumerable.Range(0, 20).Select(i => Weighted($"i{i}", 0.5)).ToList();

        var first = TopicSampler.Draw(pool, 2, 42).Select(i => i.Key).ToList();

        Assert.Equal(first, TopicSampler.Draw(pool, 2, 42).Select(i => i.Key));
        Assert.Equal(2, first.Count);
        Assert.Contains(Enumerable.Range(1, 10), seed => !TopicSampler.Draw(pool, 2, seed).Select(i => i.Key).SequenceEqual(first, StringComparer.Ordinal));
    }

    [Fact]
    public void A_heavier_item_is_drawn_more_often()
    {
        List<(TopicItem, double)> pool = [Weighted("heavy", 0.9), Weighted("light", 0.1)];

        var heavy = Enumerable.Range(0, 1000).Count(seed => TopicSampler.Draw(pool, 1, seed)[0].Key == "heavy");

        Assert.InRange(heavy, 850, 950);
    }

    [Fact]
    public void Too_light_and_excluded_items_are_never_drawn()
    {
        List<(TopicItem, double)> pool = [Weighted("feather", 0.01), Weighted("taken", 0.8), Weighted("left", 0.3)];
        var excluded = new HashSet<string>(StringComparer.Ordinal) { "saga:taken" };

        Assert.Equal(["left"], TopicSampler.Draw(pool, 3, 7, exclude: excluded).Select(i => i.Key));
        Assert.Empty(TopicSampler.Draw(pool, 0, 7));
    }

    [Fact]
    public void A_deep_talk_opens_on_something_that_lasts()
    {
        List<(TopicItem, double)> pool = [Weighted("habit", 0.9, TopicKind.Habit), Weighted("job", 0.9, TopicKind.Job), Weighted("old wound", 0.05, TopicKind.Memory, MemoryDecay.Permanent)];

        Assert.All(Enumerable.Range(0, 50), seed => Assert.Equal("old wound", TopicSampler.Draw(pool, 2, seed, deepFirst: true)[0].Key));
    }

    [Theory]
    [InlineData("Chitchat", false, 1, 1)]
    [InlineData("DeepTalk", false, 2, 2)]
    [InlineData("DeepTalk", true, 1, 1)]
    public void Each_kind_draws_its_count(string def, bool small, int initiator, int recipient) =>
        Assert.Equal((initiator, recipient), TopicSampler.Counts(def, small, 0));

    [Fact]
    public void A_quarrel_s_recipient_draws_one_half_the_time_and_none_on_the_2b()
    {
        var drew = Enumerable.Range(0, 400).Count(seed => TopicSampler.Counts("Insult", false, TopicSampler.Seed(seed, 1_000, 5)).Recipient == 1);

        Assert.InRange(drew, 150, 250);
        Assert.Equal((1, 0), TopicSampler.Counts("Slight", true, 0));
    }

    [Fact]
    public void Vanilla_s_topic_carries_about_half_the_chitchats_and_the_same_one_on_a_replay()
    {
        var turns = Enumerable.Range(0, 400).Count(logId => TopicSampler.VanillaTopicTurn(logId, 1_000));

        Assert.InRange(turns, 150, 250);
        Assert.Equal(TopicSampler.VanillaTopicTurn(17, 99), TopicSampler.VanillaTopicTurn(17, 99));
        Assert.Equal(TopicSampler.Seed(17, 99, 4), TopicSampler.Seed(17, 99, 4));
        Assert.NotEqual(TopicSampler.Seed(17, 99, 4), TopicSampler.Seed(17, 99, 5));
    }

    [Fact]
    public void The_generator_stays_inside_its_range()
    {
        var random = new TopicRandom(3);
        Assert.All(Enumerable.Range(0, 1000).Select(_ => random.Next()), u => Assert.InRange(u, double.Epsilon, 1.0));
    }
}

public class ChitchatTopicTests
{
    private static readonly IReadOnlyList<string> Deny = ChitchatTopics.Words("roulette|dolphin| space suit |");

    [Theory]
    [InlineData("pets", true)]
    [InlineData("playing roulette", false)]
    [InlineData("Dolphins", false)]
    [InlineData("wearing space suits", false)]
    [InlineData("", false)]
    public void A_topic_on_the_deny_list_is_left_out(string topic, bool allowed) =>
        Assert.Equal(allowed, ChitchatTopics.Allowed(topic, Deny));

    [Fact]
    public void The_list_is_words_between_bars() => Assert.Equal(["roulette", "dolphin", "space suit"], Deny);
}

public class TopicTextTests
{
    [Fact]
    public void Sentences_end_at_their_marks_in_every_script()
    {
        Assert.Equal(["One.", "Two?", "Three…"], TopicText.Sentences("One. Two? Three…"));
        Assert.Equal(["她在河边长大。", "十二岁时为商队做饭。"], TopicText.Sentences("她在河边长大。十二岁时为商队做饭。"));
        Assert.Equal(["No end"], TopicText.Sentences("No end"));
        Assert.Empty(TopicText.Sentences("  "));
    }

    [Fact]
    public void The_voice_card_is_the_persona_s_words_and_the_whole_origin_without_the_secret()
    {
        var persona = new Persona("warm", "plain", "hopeful", [new PersonaPhrase("a full kitchen")], [new PersonaPhrase("fire")], new PersonaPhrase("hums"), "she stole the seed stock");
        var origin = new PawnOrigin("⟦pawn:1|Odile⟧ grew up in a river town. She cooked for a caravan.");

        var card = PawnCard.Voice(persona, origin, 0.25, key => key == "pawn:1" ? "Odile" : null);

        Assert.Equal("warm temperament, plain speech, hopeful outlook.\nOdile grew up in a river town. She cooked for a caravan.\n", card);
        Assert.DoesNotContain("kitchen", card, StringComparison.Ordinal);
        Assert.DoesNotContain("seed", card, StringComparison.Ordinal);
        Assert.Equal("Odile grew up in a river town. She cooked for a caravan.\n", PawnCard.Voice(null, origin, 0));
        Assert.Equal("warm temperament, plain speech, hopeful outlook.\n", PawnCard.Voice(persona, null, 1));
        Assert.Null(PawnCard.Voice(null, null, 1));
    }

    private static readonly PawnOrigin Judged = new("Odile grew up in a river town. She ate from a corpse when the hunger broke her. She loves Bram.",
        Openness: [MemoryOpenness.Open, MemoryOpenness.Private, MemoryOpenness.Close]);

    [Theory]
    [InlineData(0.0, "Odile grew up in a river town.")]
    [InlineData(0.6, "Odile grew up in a river town.")]
    [InlineData(0.65, "Odile grew up in a river town. She loves Bram.")]
    [InlineData(0.9, "Odile grew up in a river town. She ate from a corpse when the hunger broke her. She loves Bram.")]
    public void The_voice_card_tells_each_origin_sentence_only_to_a_listener_close_enough_for_it(double closeness, string told) =>
        Assert.Equal(told + "\n", PawnCard.Voice(null, Judged, closeness));

    // a group's card goes by the least close of everyone present: a partner beside a stranger hears only the open part
    [Theory]
    [InlineData(new[] { 0.95, 0.25 }, "Odile grew up in a river town.")]
    [InlineData(new[] { 0.95, 0.7 }, "Odile grew up in a river town. She loves Bram.")]
    [InlineData(new[] { 0.95, 0.9 }, "Odile grew up in a river town. She ate from a corpse when the hunger broke her. She loves Bram.")]
    [InlineData(new double[0], "Odile grew up in a river town.")]
    public void A_group_card_tells_only_what_the_least_close_of_them_may_hear(double[] audience, string told) =>
        Assert.Equal(told + "\n", PawnCard.Voice(null, Judged, TopicWeights.LeastClose(audience)));

    [Fact]
    public void A_group_holds_its_origins_to_a_share_that_keeps_five_inside_the_local_context()
    {
        Assert.Equal(ProfileLimits.MaxOrigin, GroupRules.OriginChars(3));
        Assert.Equal(600, GroupRules.OriginChars(4));
        Assert.Equal(480, GroupRules.OriginChars(5));
        Assert.All(Enumerable.Range(GroupRules.MinSpeakers, GroupRules.MaxSpeakers - GroupRules.MinSpeakers + 1),
            n => Assert.True(n * GroupRules.OriginChars(n) <= GroupRules.GroupOriginChars || GroupRules.OriginChars(n) == ProfileLimits.MaxOrigin));

        // five speakers whose whole origins are at the cap: each card's origin within its share, the five within the
        // group's characters, about 140 tokens a card
        var sentence = "She walked the salt road for a year and sold what the dead left behind. ";
        var full = new PawnOrigin(string.Concat(Enumerable.Repeat(sentence, 20))[..ProfileLimits.MaxOrigin].TrimEnd());
        var cards = Enumerable.Range(0, 5).Select(_ => PawnCard.Voice(null, full, 1, maxOrigin: GroupRules.OriginChars(5))!).ToList();
        Assert.All(cards, card => Assert.InRange(card.TrimEnd('\n').Length, 1, GroupRules.OriginChars(5)));
        Assert.True(cards.Sum(card => card.Length) <= GroupRules.GroupOriginChars + 5);
        Assert.All(cards, card => Assert.EndsWith(".\n", card, StringComparison.Ordinal));
        Assert.InRange(cards.Sum(PawnCard.Tokens), 1, 700);
    }

    // over its share, a card gives up its private sentences first, then its close ones, then the last of the rest
    [Fact]
    public void A_group_card_over_its_share_drops_private_then_close_then_the_last_sentences()
    {
        static OriginSentence S(int i, string text, MemoryOpenness openness) => new(i, text, openness);
        List<OriginSentence> told =
        [
            S(0, "Odile grew up in a river town.", MemoryOpenness.Open),
            S(1, "She ate from a corpse once.", MemoryOpenness.Private),
            S(2, "She loves Bram.", MemoryOpenness.Close),
            S(3, "She cooks well.", MemoryOpenness.Open),
        ];

        Assert.Equal("Odile grew up in a river town. She ate from a corpse once. She loves Bram. She cooks well.", PawnCard.OriginTold(told, 750));
        Assert.Equal("Odile grew up in a river town. She loves Bram. She cooks well.", PawnCard.OriginTold(told, 70));
        Assert.Equal("Odile grew up in a river town. She cooks well.", PawnCard.OriginTold(told, 50));
        Assert.Equal("Odile grew up in a river town.", PawnCard.OriginTold(told, 40));
        Assert.Equal("Odile grew up in a river town.", PawnCard.OriginTold(told, 12));
    }

    [Theory]
    [InlineData(MemoryOpenness.Open, 0.0, true)]
    [InlineData(MemoryOpenness.Close, 0.6, false)]
    [InlineData(MemoryOpenness.Close, ProfileOpenness.CloseFrom, true)]
    [InlineData(MemoryOpenness.Private, 0.65, false)]
    [InlineData(MemoryOpenness.Private, ProfileOpenness.PrivateFrom, true)]
    public void A_part_is_told_from_its_threshold(MemoryOpenness openness, double closeness, bool told) =>
        Assert.Equal(told, ProfileOpenness.Tells(openness, closeness));

    [Fact]
    public void A_friend_hears_close_parts_and_a_partner_or_close_kin_private_ones()
    {
        Assert.True(ProfileOpenness.Tells(MemoryOpenness.Close, TopicWeights.Closeness(20, TopicTie.None)));
        Assert.False(ProfileOpenness.Tells(MemoryOpenness.Close, TopicWeights.Closeness(0, TopicTie.Kin)));
        Assert.True(ProfileOpenness.Tells(MemoryOpenness.Private, TopicWeights.Closeness(-30, TopicTie.Partner)));
        Assert.True(ProfileOpenness.Tells(MemoryOpenness.Private, TopicWeights.Closeness(0, TopicTie.CloseKin)));
        Assert.False(ProfileOpenness.Tells(MemoryOpenness.Private, TopicWeights.Closeness(59, TopicTie.None)));
    }

    [Fact]
    public void An_origin_never_judged_is_told_whole()
    {
        var unjudged = Judged with { Openness = null };

        Assert.Equal(Judged.Text + "\n", PawnCard.Voice(null, unjudged, 0));
        Assert.All(unjudged.Sentences(), sentence => Assert.Equal(ProfileOpenness.OriginSentence, sentence.Openness));
    }

    // a translation that merged or split sentences, or a rendered name holding a full stop: the words no longer line up,
    // so every sentence takes the most guarded one until the split judges the text again
    [Fact]
    public void An_origin_whose_judged_count_no_longer_matches_is_as_guarded_as_its_most_private_sentence()
    {
        var stale = Judged with { Openness = [MemoryOpenness.Open, MemoryOpenness.Private] };
        var open = Judged with { Openness = [MemoryOpenness.Open] };

        Assert.All(stale.Sentences(), sentence => Assert.Equal(MemoryOpenness.Private, sentence.Openness));
        Assert.Empty(stale.Told(0.65));
        Assert.Equal(stale.Sentences().Count, stale.Told(0.9).Count);
        Assert.All(open.Sentences(), sentence => Assert.Equal(MemoryOpenness.Open, sentence.Openness));
    }

    [Fact]
    public void A_translation_that_changes_the_sentence_count_sends_the_origin_back_to_the_split()
    {
        var german = Judged with { Language = SupportedLanguage.German };
        List<TranslationText> sent = [new(PawnTranslation.OriginKey, german.Text, TranslationKind.Origin, SupportedLanguage.German)];
        static string Same(string text) => text;

        var merged = PawnTranslation.Apply(new PawnRecords(german, null, null, null), sent,
            new Dictionary<string, string>(StringComparer.Ordinal) { [PawnTranslation.OriginKey] = "Odile grew up in a river town and loves Bram." }, SupportedLanguage.English, Same);
        var kept = PawnTranslation.Apply(new PawnRecords(german, null, null, null), sent,
            new Dictionary<string, string>(StringComparer.Ordinal) { [PawnTranslation.OriginKey] = "Odile grew up by a river. Hunger broke her once. She loves Bram." }, SupportedLanguage.English, Same);

        Assert.True(merged.Origin!.PartsStale);
        Assert.Equal(german.Openness, merged.Origin.Openness);
        Assert.False(kept.Origin!.PartsStale);
    }

    [Fact]
    public void An_edited_origin_drops_its_judgements()
    {
        var edited = Judged.Edited("Odile grew up in a river town. She loves Bram.", 9, SupportedLanguage.English);

        Assert.Null(edited.Openness);
    }
}

public class UrgentTopicTests
{
    private static TopicMemory Memory(long seq, int score) => new(seq, "Raid " + seq, "she held the door", score, MemoryDecay.Ordinary, score, 1, "a day ago", false);

    private static readonly TopicProfile Profile = new(
        [new TopicSagaEntry(5_000, "Odile pulled Bram out of the burning storeroom.", false)],
        [new PersonaPhrase("a full kitchen"), new PersonaPhrase("her brother found")],
        [new PersonaPhrase("fire")],
        new PersonaPhrase("hums while she works"),
        null);

    [Fact]
    public void An_urgent_moment_is_an_open_item_with_its_label_and_a_base_above_all_else()
    {
        var pool = TopicPool.Build([Memory(1, 6)], Profile, [new TopicSituation(TopicKind.Urgent, "downed:7", "Watkins lies downed nearby."), new TopicSituation(TopicKind.Gear, "Gun", "a rifle")]);
        var urgent = Assert.Single(pool, i => i.Kind == TopicKind.Urgent);
        Assert.Equal(("urgent:downed:7", "happening now", MemoryOpenness.Open, TopicPool.UrgentBase), (urgent.Id, urgent.Label, urgent.Openness, urgent.Base));
        Assert.All(pool.Where(i => i.Kind != TopicKind.Urgent), i => Assert.True(i.Base < urgent.Base / 10));
    }

    [Theory]
    [InlineData("Chitchat")]
    [InlineData("GroupChat")]
    [InlineData("DeepTalk")]
    [InlineData("KindWords")]
    [InlineData("Insult")]
    [InlineData("RomanceAttempt")]
    [InlineData("RecruitAttempt")]
    public void Every_drawing_kind_of_talk_fits_what_cannot_wait(string def)
    {
        var urgent = TopicPool.Build([], TopicProfile.Empty, [new TopicSituation(TopicKind.Urgent, "threat:1", "Enemies are near.")])[0];
        Assert.Equal(TopicWeights.UrgentFit, TopicWeights.Fit(def, urgent, initiator: true));
    }

    // A mature pool (24 memories, the profile, the moment's things) still draws the urgent item first most of the time,
    // for chitchat and for a deep talk, whose first pick otherwise goes to what lasts; once told it gives way more often.
    [Theory]
    [InlineData("Chitchat", 1)]
    [InlineData("DeepTalk", 1)]
    [InlineData("DeepTalk", 2)]
    public void The_urgent_item_usually_wins_the_draw_and_the_told_cut_lets_it_give_way(string def, int count)
    {
        var memories = Enumerable.Range(1, 24).Select(i => Memory(i, 3 + (i % 6))).ToList();
        IReadOnlyList<TopicSituation> moment = [new(TopicKind.Urgent, "threat:1", "Enemies are near."), new(TopicKind.Gear, "Gun", "a rifle"), new(TopicKind.Job, "Haul", "hauling wood")];
        var pool = TopicPool.Build(memories, Profile, moment);
        var told = new TopicLedger();
        int Wins(double cut) => Enumerable.Range(0, 400).Count(seed =>
            TopicSampler.Draw(pool.Select(i => (i, i.Base * TopicWeights.Fit(def, i, true) * (i.Kind == TopicKind.Urgent ? cut : 1))), count, seed, def == "DeepTalk")
                .Any(i => i.Kind == TopicKind.Urgent));
        var fresh = Wins(told.Told(1, 2, pool[0], 0));
        var once = Wins(0.25);
        Assert.True(fresh >= 300, $"{def}: drawn {fresh} of 400");
        Assert.True(once < fresh, $"{def}: told {once}, fresh {fresh}");
    }

    [Fact]
    public void An_urgent_item_overrides_the_vanilla_topic_turn()
    {
        var turns = Enumerable.Range(0, 200).Count(logId => TopicSampler.VanillaTopicTurn(logId, 1_000));
        Assert.InRange(turns, 60, 140);
        Assert.Equal(0, Enumerable.Range(0, 200).Count(logId => TopicSampler.VanillaTopicTurn(logId, 1_000, urgent: true)));
    }

    [Fact]
    public void Moments_order_the_bleeding_first_then_the_downed_the_newest_deaths_and_a_threat()
    {
        UrgentMoment[] moments =
        [
            new(UrgentKind.Threat, 1),
            new(UrgentKind.Died, 9, Ago: 2_000),
            new(UrgentKind.Died, 8, Ago: UrgentTopics.DeathWindowTicks + 1),
            new(UrgentKind.Downed, 4),
            new(UrgentKind.Downed, 5, TicksLeft: 3_000),
            new(UrgentKind.Died, 9, Ago: 2_000),
        ];

        Assert.Equal(["downed:5", "downed:4", "died:9"], UrgentTopics.Pick(moments).Select(UrgentTopics.Key));
        Assert.Equal(["died:9", "threat:1"], UrgentTopics.Pick(moments.Where(m => m.Kind != UrgentKind.Downed)).Select(UrgentTopics.Key));
    }

    [Theory]
    [InlineData(0.6, true)]
    [InlineData(0.65, true)]
    [InlineData(0.4, false)]
    public void Only_someone_the_speaker_cares_for_counts_when_downed(double closeness, bool cares)
    {
        Assert.Equal(cares, UrgentTopics.Cares(closeness));
        Assert.True(UrgentTopics.Cares(TopicWeights.Closeness(-30, TopicTie.Partner)));
        Assert.True(UrgentTopics.Cares(TopicWeights.Closeness(0, TopicTie.Kin)));
    }

    [Fact]
    public void Bleeding_is_said_only_when_it_runs_out_within_a_day()
    {
        Assert.Equal(2_500, UrgentTopics.Bleeding(2_500));
        Assert.Null(UrgentTopics.Bleeding(UrgentTopics.BleedingOutTicks));
        Assert.Null(UrgentTopics.Bleeding(int.MaxValue));
    }

    [Fact]
    public void Recent_deaths_are_kept_per_map_inside_the_window()
    {
        var deaths = new RecentDeaths();
        deaths.Died(1, 7, 1_000);
        deaths.Died(1, 8, 2_000);
        deaths.Died(2, 9, 2_000);

        Assert.Equal([(8, 2_000L), (7, 1_000L)], deaths.On(1, 3_000));
        Assert.Equal([(8, 2_000L)], deaths.On(1, 1_000 + UrgentTopics.DeathWindowTicks + 1));
        // a newer death prunes the ones past the window
        deaths.Died(1, 10, 50_000);
        Assert.Equal(1, deaths.Count);
        deaths.Clear();
        Assert.Empty(deaths.On(2, 2_000));
    }
}
