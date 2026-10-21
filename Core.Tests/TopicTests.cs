using AICore.Conversations;
using AICore.Ledger;
using AICore.Profiles;

namespace AICore.Tests;

public class TopicPoolTests
{
    private const string Origin = "Odile grew up in a river town. She cooked for a caravan at twelve. Raiders scattered it, and she walked eleven days alone.";

    private static TopicProfile Profile(bool sharedSaga = false) => new(
        Origin,
        [new TopicSagaEntry(5_000, "Odile pulled Bram out of the burning storeroom.", sharedSaga)],
        "a full kitchen and a table where everyone eats",
        "fire",
        "hums while she works");

    private static TopicMemory Memory(long seq, int score, MemoryDecay decay = MemoryDecay.Ordinary, bool shared = false) =>
        new(seq, "Raid", "she held the door", score, decay, score, 2, "2 days ago", shared);

    [Fact]
    public void The_pool_holds_every_kind_with_its_label_and_base()
    {
        var pool = TopicPool.Build([Memory(10, 6, shared: true)], Profile(), [new TopicSituation(TopicKind.Gear, "MeleeWeapon_Knife", "a plasteel knife")]);

        var memory = Assert.Single(pool, i => i.Kind == TopicKind.Memory);
        Assert.Equal(("shared, 2 days ago", "Raid; she held the door", 0.6), (memory.Label, memory.Text, memory.Base));
        Assert.True(memory.Shared);
        // the origin's first sentence is on the voice card; the others are items
        Assert.Equal(["She cooked for a caravan at twelve.", "Raiders scattered it, and she walked eleven days alone."],
            pool.Where(i => i.Kind == TopicKind.Origin).Select(i => i.Text));
        Assert.Equal("to tell, from the past", pool.First(i => i.Kind == TopicKind.Origin).Label);
        Assert.Equal(TopicPool.SagaBase, Assert.Single(pool, i => i.Kind == TopicKind.Saga).Base);
        Assert.Equal("to tell", Assert.Single(pool, i => i.Kind == TopicKind.Saga).Label);
        Assert.Equal(TopicOpenness.Close, Assert.Single(pool, i => i.Kind == TopicKind.Fear).Openness);
        Assert.Equal(TopicOpenness.Open, Assert.Single(pool, i => i.Kind == TopicKind.Want).Openness);
        Assert.Equal(("worn or carried", TopicPool.SituationBase), (Assert.Single(pool, i => i.Kind == TopicKind.Gear).Label, pool.Single(i => i.Kind == TopicKind.Gear).Base));
        Assert.Equal("memory:10", memory.Id);
    }

    [Fact]
    public void A_memory_scored_eight_or_more_is_said_only_to_someone_close()
    {
        var pool = TopicPool.Build([Memory(1, 7), Memory(2, 8)], TopicProfile.Empty, []);

        Assert.Equal([TopicOpenness.Open, TopicOpenness.Close], pool.Select(i => i.Openness));
    }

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
        var pool = TopicPool.Build([], TopicProfile.Empty with { Wants = long_, Fears = han }, []);

        Assert.All(pool, i => Assert.InRange(SituationText.Measure(i.Text), 1, TopicPool.MaxItemChars));
    }

    [Fact]
    public void The_labels_come_from_the_phrases()
    {
        var phrases = TopicPhrases.English with { Shared = "gemeinsam erlebt, {0}", Want = "ein Wunsch" };
        var pool = TopicPool.Build([Memory(1, 5, shared: true)], TopicProfile.Empty with { Wants = "Brot" }, [], phrases);

        Assert.Equal(["gemeinsam erlebt, 2 days ago", "ein Wunsch"], pool.Select(i => i.Label));
    }
}

public class TopicWeightTests
{
    private static TopicItem Item(TopicKind kind, MemoryDecay? decay = null, int? score = null, double age = 0, bool shared = false) =>
        new(kind, "k", 0.5, TopicOpenness.Open, shared, "label", "text", decay, score, age);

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
        Assert.Equal(1.0, TopicWeights.Willing(TopicOpenness.Open, 0));
        Assert.Equal(0.4225, TopicWeights.Willing(TopicOpenness.Close, 0.65), 4);
        Assert.Equal(0.065, TopicWeights.Willing(TopicOpenness.Private, 0.65), 4);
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
        var wander = new TopicItem(TopicKind.Job, "Wait_Wander", TopicPool.SituationBase, TopicOpenness.Open, false, "busy with", "wandering");
        var want = new TopicItem(TopicKind.Want, "want", TopicPool.WantBase, TopicOpenness.Open, false, "a want", "a home of their own");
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
        Assert.Equal(1.5, TopicWeights.Fit("RecruitAttempt", Item(TopicKind.Origin), false));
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

    private static readonly TopicItem Raid = new(TopicKind.Memory, "10", 0.6, TopicOpenness.Open, false, "", "Raid");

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
        Assert.Equal(0.25, ledger.Told(1, 2, new TopicItem(TopicKind.Want, "want", 0.5, TopicOpenness.Open, false, "", "x"), 500), 3);
    }
}

public class TopicSamplerTests
{
    private static (TopicItem, double) Weighted(string key, double weight, TopicKind kind = TopicKind.Origin, MemoryDecay? decay = null) =>
        (new TopicItem(kind, key, weight, TopicOpenness.Open, false, "", key, decay), weight);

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
        var excluded = new HashSet<string>(StringComparer.Ordinal) { "origin:taken" };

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
    public void The_voice_card_is_the_persona_s_words_and_the_origin_s_first_sentence()
    {
        var persona = new Persona("warm", "plain", "hopeful", "a full kitchen", "fire", "hums");
        var origin = new PawnOrigin("⟦pawn:1|Odile⟧ grew up in a river town. She cooked for a caravan.");

        var card = PawnCard.Voice(persona, origin, key => key == "pawn:1" ? "Odile" : null);

        Assert.Equal("warm temperament, plain speech, hopeful outlook.\nOdile grew up in a river town.\n", card);
        Assert.DoesNotContain("kitchen", card, StringComparison.Ordinal);
        Assert.Equal("Odile grew up in a river town.\n", PawnCard.Voice(null, origin));
        Assert.Equal("warm temperament, plain speech, hopeful outlook.\n", PawnCard.Voice(persona, null));
        Assert.Null(PawnCard.Voice(null, null));
        Assert.True(PawnCard.Tokens(card!) < 40);
    }
}
