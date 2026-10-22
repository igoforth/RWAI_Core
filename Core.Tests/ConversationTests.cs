using System.Text.Json;
using System.Text.Json.Nodes;
using AICore.Conversations;
using AICore.Ledger;
using AICore.Profiles;

namespace AICore.Tests;

public class ConversationSchedulerTests
{
    private static ConversationScheduler Local(ModelSize size = ModelSize.SMALL) => new(BudgetPolicy.For(ModelProvider.Local, size));

    private static ConversationCandidate Talk(string key, ConversationTier tier = ConversationTier.B, int severity = 3, bool intercepted = true, params int[] speakers) =>
        new(key, tier, severity, speakers.Length == 0 ? [1, 2] : speakers, intercepted);

    [Fact]
    public void A_closed_gate_declines_with_its_reason()
    {
        var scheduler = Local();

        Assert.Equal("offline", scheduler.Offer(Talk("a"), SchedulerGate.Open with { Online = false }, 0, 0).Reason);
        Assert.Equal("provider limit", scheduler.Offer(Talk("b"), SchedulerGate.Open with { LimitOk = false }, 0, 0).Reason);
        Assert.Equal("recording off", scheduler.Offer(Talk("c"), SchedulerGate.Open with { Recording = false }, 0, 0).Reason);
        Assert.Equal("feature off", scheduler.Offer(Talk("d"), SchedulerGate.Open with { Enabled = false }, 0, 0).Reason);
        Assert.Equal(4, scheduler.Snapshot(0).Declined);
    }

    [Fact]
    public void A_pawn_is_in_one_conversation_at_a_time_and_free_once_it_finishes()
    {
        var scheduler = new ConversationScheduler(BudgetPolicy.For(ModelProvider.ChatGpt, ModelSize.SMALL));

        Assert.True(scheduler.Offer(Talk("a", speakers: [1, 2]), SchedulerGate.Open, 0, 0).Admitted);
        Assert.Equal("speaker busy", scheduler.Offer(Talk("b", ConversationTier.A, speakers: [2, 3]), SchedulerGate.Open, 1, 10).Reason);
        scheduler.Finished("a");
        Assert.True(scheduler.Offer(Talk("c", ConversationTier.A, speakers: [2, 3]), SchedulerGate.Open, 2, 20).Admitted);
    }

    [Fact]
    public void Tier_b_and_c_cannot_spend_the_last_token_but_tier_a_can()
    {
        // Claude Code: 2 a minute, a bucket of 2, two lanes
        var scheduler = new ConversationScheduler(BudgetPolicy.For(ModelProvider.ClaudeCode, ModelSize.SMALL));

        Assert.True(scheduler.Offer(Talk("a", speakers: [1, 2]), SchedulerGate.Open, 0, 0).Admitted);
        Assert.Equal("budget", scheduler.Offer(Talk("b", speakers: [3, 4]), SchedulerGate.Open, 0, 0).Reason);
        Assert.True(scheduler.Offer(Talk("c", ConversationTier.A, speakers: [5, 6]), SchedulerGate.Open, 0, 0).Admitted);
    }

    [Fact]
    public void The_bucket_refills_at_the_rate_per_real_minute()
    {
        var scheduler = new ConversationScheduler(BudgetPolicy.For(ModelProvider.ChatGpt, ModelSize.SMALL));
        var gate = SchedulerGate.Open;
        for (var i = 0; i < 3; i++)
        {
            Assert.True(scheduler.Offer(Talk($"a{i}", speakers: [10 + (2 * i), 11 + (2 * i)]), gate, 0, 0).Admitted);
            scheduler.Finished($"a{i}");
        }
        Assert.Equal("budget", scheduler.Offer(Talk("b", speakers: [1, 2]), gate, 0, 0).Reason);

        // 4 a minute: one token every 15 s, and B needs two in the bucket
        Assert.Equal("budget", scheduler.Offer(Talk("c", speakers: [3, 4]), gate, 10, 0).Reason);
        Assert.True(scheduler.Offer(Talk("d", speakers: [5, 6]), gate, 16, 0).Admitted);
    }

    [Fact]
    public void A_local_slot_admits_only_when_the_client_is_idle_or_running_conversations()
    {
        var scheduler = Local();

        Assert.Equal("lane", scheduler.Offer(Talk("a"), SchedulerGate.Open with { ClientQueued = 1 }, 0, 0).Reason);
        Assert.Equal("lane", scheduler.Offer(Talk("b"), SchedulerGate.Open with { OtherInFlight = 1 }, 0, 0).Reason);
        Assert.True(scheduler.Offer(Talk("c", speakers: [1, 2]), SchedulerGate.Open, 0, 0).Admitted);
        // one lane: a second conversation waits for the first
        Assert.Equal("lane", scheduler.Offer(Talk("d", speakers: [3, 4]), SchedulerGate.Open, 0, 0).Reason);
    }

    [Fact]
    public void A_hosted_plan_runs_two_conversations_beside_other_jobs()
    {
        var scheduler = new ConversationScheduler(BudgetPolicy.For(ModelProvider.ChatGpt, ModelSize.SMALL));
        var busy = SchedulerGate.Open with { ClientQueued = 3, OtherInFlight = 1 };

        Assert.True(scheduler.Offer(Talk("a", ConversationTier.A, speakers: [1, 2]), busy, 0, 0).Admitted);
        Assert.True(scheduler.Offer(Talk("b", ConversationTier.A, speakers: [3, 4]), busy, 0, 0).Admitted);
        Assert.Equal("lane", scheduler.Offer(Talk("c", ConversationTier.A, speakers: [5, 6]), busy, 0, 0).Reason);
    }

    [Fact]
    public void An_intercepted_trigger_is_declined_when_it_cannot_go_now_and_a_situational_one_queues()
    {
        var scheduler = Local();
        Assert.True(scheduler.Offer(Talk("a", speakers: [1, 2]), SchedulerGate.Open, 0, 0).Admitted);

        Assert.Equal(Admission.Decline, scheduler.Offer(Talk("b", speakers: [3, 4]), SchedulerGate.Open, 1, 10).Admission);
        Assert.Equal(Admission.Queue, scheduler.Offer(Talk("c", intercepted: false, speakers: [5, 6]), SchedulerGate.Open, 1, 10).Admission);
        Assert.Equal(1, scheduler.QueuedCount);

        scheduler.Finished("a");
        var next = scheduler.TakeQueued(SchedulerGate.Open, 2, 20);
        Assert.Equal("c", next?.Key);
        Assert.Equal(0, scheduler.QueuedCount);
    }

    [Fact]
    public void The_queue_serves_priority_first_and_sheds_the_newest_of_the_lowest()
    {
        var scheduler = Local();
        Assert.True(scheduler.Offer(Talk("busy", speakers: [100, 101]), SchedulerGate.Open, 0, 0).Admitted);
        for (var i = 0; i < ConversationScheduler.QueueCapacity; i++)
            _ = scheduler.Offer(Talk($"low{i}", intercepted: false, speakers: [i * 2, (i * 2) + 1]), SchedulerGate.Open, 0, 0);
        var urgent = new ConversationCandidate("urgent", ConversationTier.A, 6, [50, 51], Intercepted: false, Selected: true);
        _ = scheduler.Offer(urgent, SchedulerGate.Open, 0, 0);

        Assert.Equal(ConversationScheduler.QueueCapacity, scheduler.QueuedCount);
        scheduler.Finished("busy");
        Assert.Equal("urgent", scheduler.TakeQueued(SchedulerGate.Open, 1, 1)?.Key);
        scheduler.Finished("urgent");
        Assert.Equal("low0", scheduler.TakeQueued(SchedulerGate.Open, 1, 1)?.Key);
        // low5, the newest of the equals, was shed when urgent arrived
        Assert.Equal(1, scheduler.Snapshot(1).Expired);
    }

    [Fact]
    public void A_queued_trigger_expires_after_twenty_real_seconds_or_an_hour_of_game_time()
    {
        var scheduler = Local();
        Assert.True(scheduler.Offer(Talk("busy", speakers: [100, 101]), SchedulerGate.Open, 0, 0).Admitted);
        _ = scheduler.Offer(Talk("seconds", intercepted: false, speakers: [1, 2]), SchedulerGate.Open, 0, 0);
        _ = scheduler.Offer(Talk("ticks", intercepted: false, speakers: [3, 4]), SchedulerGate.Open, 15, 0);
        scheduler.Finished("busy");

        Assert.Null(scheduler.TakeQueued(SchedulerGate.Open with { OtherInFlight = 1 }, 21, 100));
        Assert.Equal(1, scheduler.QueuedCount);
        Assert.Null(scheduler.TakeQueued(SchedulerGate.Open with { OtherInFlight = 1 }, 22, 2_600));
        Assert.Equal(0, scheduler.QueuedCount);
        Assert.Equal(2, scheduler.Snapshot(22).Expired);
    }

    [Fact]
    public void Chitchat_needs_a_pawn_on_screen_and_a_bucket_over_half_full_and_never_queues()
    {
        var scheduler = new ConversationScheduler(BudgetPolicy.For(ModelProvider.ChatGpt, ModelSize.SMALL));
        var offScreen = new ConversationCandidate("off", ConversationTier.C, 1, [1, 2], Intercepted: false, Chitchat: true);
        Assert.Equal("chitchat off screen", scheduler.Offer(offScreen, SchedulerGate.Open, 0, 0).Reason);

        var onScreen = offScreen with { Key = "on", OnScreen = true };
        Assert.True(scheduler.Offer(onScreen, SchedulerGate.Open, 0, 0).Admitted);
        scheduler.Finished("on");
        Assert.True(scheduler.Offer(onScreen with { Key = "on2", Speakers = [3, 4] }, SchedulerGate.Open, 0, 0).Admitted);
        scheduler.Finished("on2");
        // two of four spent: no longer over half full
        var verdict = scheduler.Offer(onScreen with { Key = "on3", Speakers = [5, 6] }, SchedulerGate.Open, 0, 0);
        Assert.Equal(("chitchat budget", Admission.Decline), (verdict.Reason, verdict.Admission));
    }

    [Fact]
    public void A_speaker_waits_out_its_cooldown_except_for_tier_a()
    {
        var scheduler = new ConversationScheduler(BudgetPolicy.For(ModelProvider.ChatGpt, ModelSize.SMALL));
        var chat = new ConversationCandidate("c", ConversationTier.C, 1, [1, 2], Intercepted: true, OnScreen: true);
        Assert.True(scheduler.Offer(chat, SchedulerGate.Open, 0, 0).Admitted);
        scheduler.Finished("c");

        Assert.Equal("speaker cooldown", scheduler.Offer(Talk("b", speakers: [1, 3]), SchedulerGate.Open, 60, 0).Reason);
        Assert.True(scheduler.Offer(Talk("a", ConversationTier.A, speakers: [1, 3]), SchedulerGate.Open, 60, 0).Admitted);
        scheduler.Finished("a");
        Assert.True(scheduler.Offer(Talk("b2", speakers: [1, 4]), SchedulerGate.Open, 91, 0).Admitted);
    }

    [Fact]
    public void A_remark_passes_over_a_chitchat_in_flight_and_its_cooldown_but_not_a_talk_that_matters()
    {
        var scheduler = new ConversationScheduler(BudgetPolicy.For(ModelProvider.ChatGpt, ModelSize.SMALL));
        var chat = new ConversationCandidate("c", ConversationTier.C, 1, [1, 2], Intercepted: true, Chitchat: true, OnScreen: true, Yields: true);
        Assert.True(scheduler.Offer(chat, SchedulerGate.Open, 0, 0).Admitted);
        var remark = new ConversationCandidate("r", ConversationTier.B, 3, [1], Intercepted: false, OnScreen: true, Ambient: true, Interrupts: true);
        var other = new ConversationCandidate("o", ConversationTier.B, 3, [2], Intercepted: false, OnScreen: true, Ambient: true);

        // anything else waits for the chitchat; the remark is admitted and names what it cuts short
        Assert.Equal("speaker busy", scheduler.Offer(other, SchedulerGate.Open, 1, 0).Reason);
        Assert.Equal(["c"], scheduler.Yielding(remark));
        Assert.True(scheduler.Offer(remark, SchedulerGate.Open, 1, 0).Admitted);
        scheduler.Finished("c");
        scheduler.Finished("r");

        // the chitchat's cooldown holds the others back, not a remark; the remark's own cooldown holds the next remark
        Assert.Equal("speaker cooldown", scheduler.Offer(other with { Key = "o2" }, SchedulerGate.Open, 30, 0).Reason);
        Assert.True(scheduler.Offer(remark with { Key = "r2", Speakers = [2] }, SchedulerGate.Open, 30, 0).Admitted);
        scheduler.Finished("r2");
        Assert.Equal("speaker cooldown", scheduler.Offer(remark with { Key = "r3", Speakers = [2] }, SchedulerGate.Open, 31, 0).Reason);
    }

    [Fact]
    public void A_talk_that_matters_blocks_a_remark_and_a_rolled_fight_makes_a_chitchat_one()
    {
        var scheduler = new ConversationScheduler(BudgetPolicy.For(ModelProvider.ChatGpt, ModelSize.SMALL));
        Assert.True(scheduler.Offer(Talk("deep", speakers: [1, 2]), SchedulerGate.Open, 0, 0).Admitted);
        var remark = new ConversationCandidate("r", ConversationTier.B, 3, [1], Intercepted: false, OnScreen: true, Ambient: true, Interrupts: true);
        Assert.Equal(Admission.Decline, scheduler.Offer(remark, SchedulerGate.Open, 0, 0).Admission);
        Assert.True(scheduler.SpeakingFirmly(1));

        var chat = new ConversationCandidate("c", ConversationTier.C, 1, [3, 4], Intercepted: true, Chitchat: true, OnScreen: true, Yields: true);
        Assert.True(scheduler.Offer(chat, SchedulerGate.Open, 0, 0).Admitted);
        Assert.False(scheduler.SpeakingFirmly(3));
        scheduler.Firm("c", 0);
        Assert.True(scheduler.SpeakingFirmly(3));
        Assert.Empty(scheduler.Yielding(remark with { Key = "r2", Speakers = [3] }));
        Assert.Equal("speaker busy", scheduler.Offer(remark with { Key = "r2", Speakers = [3] }, SchedulerGate.Open, 0, 0).Reason);
        scheduler.Finished("c");
        Assert.Equal("speaker cooldown", scheduler.Offer(remark with { Key = "r3", Speakers = [3] }, SchedulerGate.Open, 10, 0).Reason);
    }

    [Fact]
    public void A_remark_takes_the_lane_slot_of_the_talk_it_cuts_short()
    {
        // the local provider runs one conversation at a time
        var scheduler = Local();
        var chat = new ConversationCandidate("c", ConversationTier.C, 1, [1, 2], Intercepted: true, Chitchat: true, OnScreen: true, Yields: true);
        Assert.True(scheduler.Offer(chat, SchedulerGate.Open, 0, 0).Admitted);
        var remark = new ConversationCandidate("r", ConversationTier.B, 3, [1], Intercepted: false, OnScreen: true, Ambient: true, Interrupts: true);
        Assert.True(scheduler.Offer(remark, SchedulerGate.Open, 0, 0).Admitted);
        // a remark by someone else waits for the lane
        var verdict = scheduler.Offer(remark with { Key = "r2", Speakers = [5], Forced = true }, SchedulerGate.Open, 0, 0);
        Assert.Equal((Admission.Queue, "lane"), (verdict.Admission, verdict.Reason));
        Assert.True(scheduler.Unqueue("r2"));
        Assert.False(scheduler.Unqueue("r2"));
    }

    [Fact]
    public void Chitchat_and_group_talk_yield_and_nothing_else_does()
    {
        Assert.True(ConversationCatalog.ChitchatSpec.Yields);
        Assert.True(ConversationCatalog.GroupChat.Yields);
        TriggerSpec[] firm = [ConversationCatalog.DeepTalk, ConversationCatalog.KindWords, ConversationCatalog.Slight, ConversationCatalog.Insult,
            .. ConversationCatalog.Consequential, ConversationCatalog.FightAftermath, ConversationCatalog.FightAftermathAlone, ConversationCatalog.MentalBreak,
            ConversationCatalog.RecruitAttempt, ConversationCatalog.EventRemark, ConversationCatalog.EventRemarkPair,
        ];
        Assert.All(firm, spec => Assert.False(spec.Yields, spec.Def));
    }

    [Fact]
    public void A_situation_that_follows_an_event_is_not_held_back_by_the_talk_that_led_to_it()
    {
        var scheduler = new ConversationScheduler(BudgetPolicy.For(ModelProvider.ChatGpt, ModelSize.SMALL));
        var chat = new ConversationCandidate("c", ConversationTier.C, 1, [1, 2], Intercepted: true, OnScreen: true);
        Assert.True(scheduler.Offer(chat, SchedulerGate.Open, 0, 0).Admitted);
        scheduler.Finished("c");

        // the chitchat ended in a fight; its aftermath comes inside the chitchat's cooldown
        var key = ConversationKeys.Pair("FightAftermath", 1, 2);
        var aftermath = new ConversationCandidate("f", ConversationTier.B, 4, [1, 2], Intercepted: false, PairKey: key, PairThrottleTicks: 2_500, FollowsEvent: true);
        Assert.True(scheduler.Offer(aftermath, SchedulerGate.Open, 30, 600).Admitted);
        scheduler.Finished("f");
        // still one per pair inside the throttle, and a busy speaker still waits
        Assert.Equal("pair throttle", scheduler.Offer(aftermath with { Key = "g" }, SchedulerGate.Open, 40, 1_200).Reason);
        Assert.True(scheduler.Offer(Talk("busy", ConversationTier.A, speakers: [3, 4]), SchedulerGate.Open, 40, 1_200).Admitted);
        Assert.Equal("speaker busy", scheduler.Offer(aftermath with { Key = "h", Speakers = [3, 5], PairKey = null }, SchedulerGate.Open, 40, 1_200).Reason);
        // the chat loop's own talk still waits out the cooldown
        Assert.Equal("speaker cooldown", scheduler.Offer(Talk("b", speakers: [1, 6]), SchedulerGate.Open, 45, 1_200).Reason);
    }

    [Fact]
    public void A_pawn_voices_at_most_twelve_b_and_c_conversations_a_day()
    {
        var scheduler = new ConversationScheduler(BudgetPolicy.For(ModelProvider.ChatGpt, ModelSize.SMALL), ConversationRate.High);
        var now = 0.0;
        for (var i = 0; i < ConversationScheduler.DailyCap; i++)
        {
            now += 60;
            Assert.True(scheduler.Offer(Talk($"t{i}", speakers: [1, 100 + i]), SchedulerGate.Open, now, i * 1_000).Admitted);
            scheduler.Finished($"t{i}");
        }
        now += 60;
        Assert.Equal("daily cap", scheduler.Offer(Talk("over", speakers: [1, 200]), SchedulerGate.Open, now, 12_000).Reason);
        Assert.True(scheduler.Offer(Talk("next day", speakers: [1, 201]), SchedulerGate.Open, now + 60, 60_000).Admitted);
    }

    [Fact]
    public void A_pair_waits_out_its_throttle_window()
    {
        var scheduler = new ConversationScheduler(BudgetPolicy.For(ModelProvider.ChatGpt, ModelSize.SMALL), ConversationRate.High);
        var key = ConversationKeys.Pair("DeepTalk", 2, 1);
        var talk = Talk("a", speakers: [1, 2]) with { PairKey = key, PairThrottleTicks = 6_000 };
        Assert.True(scheduler.Offer(talk, SchedulerGate.Open, 0, 0).Admitted);
        scheduler.Finished("a");

        Assert.Equal("pair throttle", scheduler.Offer(talk with { Key = "b", Speakers = [2, 1] }, SchedulerGate.Open, 100, 5_999).Reason);
        Assert.True(scheduler.Offer(talk with { Key = "c" }, SchedulerGate.Open, 200, 6_000).Admitted);
    }

    [Fact]
    public void A_withdrawn_admission_refunds_its_token_and_frees_the_pair()
    {
        var scheduler = new ConversationScheduler(BudgetPolicy.For(ModelProvider.ClaudeCode, ModelSize.SMALL));
        var talk = Talk("a", speakers: [1, 2]) with { PairKey = "p", PairThrottleTicks = 6_000 };
        Assert.True(scheduler.Offer(talk, SchedulerGate.Open, 0, 0).Admitted);

        scheduler.Withdraw("a", 0);

        Assert.False(scheduler.IsInFlight("a"));
        Assert.True(scheduler.Offer(talk with { Key = "b" }, SchedulerGate.Open, 0, 0).Admitted);
    }

    [Fact]
    public void Claude_code_takes_tiers_a_and_b_only()
    {
        var scheduler = new ConversationScheduler(BudgetPolicy.For(ModelProvider.ClaudeCode, ModelSize.SMALL));
        var chat = new ConversationCandidate("c", ConversationTier.C, 1, [1, 2], Intercepted: true, OnScreen: true);

        Assert.Equal("tier C off on this provider", scheduler.Offer(chat, SchedulerGate.Open, 0, 0).Reason);
    }

    [Fact]
    public void A_forced_trigger_skips_the_budget_and_caps_but_not_a_busy_speaker()
    {
        var scheduler = new ConversationScheduler(BudgetPolicy.For(ModelProvider.ClaudeCode, ModelSize.SMALL));
        Assert.True(scheduler.Offer(Talk("a", speakers: [1, 2]), SchedulerGate.Open, 0, 0).Admitted);
        var forced = Talk("f", speakers: [3, 4]) with { Forced = true };

        Assert.True(scheduler.Offer(forced, SchedulerGate.Open, 0, 0).Admitted);
        Assert.Equal("speaker busy", scheduler.Offer(forced with { Key = "g", Speakers = [1, 5] }, SchedulerGate.Open, 0, 0).Reason);
    }

    [Fact]
    public void The_plan_cap_stops_every_conversation_until_the_limit_is_ok()
    {
        var scheduler = new ConversationScheduler(BudgetPolicy.For(ModelProvider.ChatGpt, ModelSize.SMALL));
        scheduler.Limit("plan_cap");
        Assert.Equal("budget", scheduler.Offer(Talk("a", ConversationTier.A), SchedulerGate.Open, 0, 0).Reason);

        scheduler.Limit("ok");
        Assert.True(scheduler.Offer(Talk("b", ConversationTier.A), SchedulerGate.Open, 60, 0).Admitted);
    }
}

public class ConversationBudgetTests
{
    [Theory]
    [InlineData(ModelSize.MINI, 7)]
    [InlineData(ModelSize.SMALL, 4)]
    [InlineData(ModelSize.MEDIUM, 2)]
    [InlineData(ModelSize.LARGE, 3)]
    public void The_local_rate_starts_from_the_tier_seed(ModelSize size, double seed) =>
        Assert.Equal(seed, new ConversationBudget(BudgetPolicy.For(ModelProvider.Local, size)).BaseRate);

    [Fact]
    public void The_local_rate_follows_the_median_duration()
    {
        var budget = new ConversationBudget(BudgetPolicy.For(ModelProvider.Local, ModelSize.SMALL));
        foreach (var seconds in new[] { 3.0, 3.0, 100.0 }) budget.Measured(TimeSpan.FromSeconds(seconds));

        // median 3 s: floor(0.35 * 60 / 3) = 7
        Assert.Equal(3, budget.Median());
        Assert.Equal(7, budget.BaseRate);

        for (var i = 0; i < 10; i++) budget.Measured(TimeSpan.FromSeconds(60));
        Assert.Equal(1, budget.BaseRate);
    }

    [Fact]
    public void A_server_the_player_runs_gets_half_the_local_share()
    {
        var budget = new ConversationBudget(BudgetPolicy.For(ModelProvider.CustomServer, ModelSize.CUSTOM));
        Assert.Equal(3, budget.BaseRate);

        budget.Measured(TimeSpan.FromSeconds(2));
        // floor(0.175 * 60 / 2) = 5
        Assert.Equal(5, budget.BaseRate);
    }

    [Fact]
    public void A_throttle_halves_the_rate_for_ten_minutes()
    {
        var budget = new ConversationBudget(BudgetPolicy.For(ModelProvider.ChatGpt, ModelSize.SMALL));
        budget.Throttled(100);

        Assert.Equal(2, budget.RatePerMinute(200));
        Assert.Equal(4, budget.RatePerMinute(100 + ConversationBudget.ThrottleSeconds));
    }

    [Theory]
    [InlineData(ConversationRate.Low, 2)]
    [InlineData(ConversationRate.Normal, 4)]
    [InlineData(ConversationRate.High, 8)]
    public void The_rate_setting_multiplies_the_providers_rate(ConversationRate rate, double expected) =>
        Assert.Equal(expected, new ConversationBudget(BudgetPolicy.For(ModelProvider.ChatGpt, ModelSize.SMALL), rate).BaseRate);

    [Fact]
    public void A_slow_rate_still_holds_room_for_the_reserved_token()
    {
        var budget = new ConversationBudget(BudgetPolicy.For(ModelProvider.Local, ModelSize.MEDIUM), ConversationRate.Low);

        Assert.Equal(1, budget.RatePerMinute(0));
        Assert.Equal(ConversationBudget.MinCapacity, budget.Capacity(0));
        Assert.True(budget.CanSpend(1, ConversationTier.B));
    }
}

public class ConversationEffectsTests
{
    private static readonly SideOptions DeepTalkRecipient = ConversationCatalog.DeepTalk.DyadSides()[1];
    private static readonly SideOptions InsultRecipient = ConversationCatalog.Insult.DyadSides()[1];

    [Fact]
    public void A_dyad_offers_the_initiator_side_then_the_recipient_side()
    {
        var sides = ConversationCatalog.Insult.DyadSides();

        Assert.Equal([(0, 1), (1, 0)], sides.Select(s => (s.From, s.To)));
        Assert.Equal([ConversationThought.Insulted, ConversationThought.Slighted], sides[1].Thoughts.Select(t => t.Thought));
    }

    [Fact]
    public void A_value_inside_the_range_stands()
    {
        var side = ConversationEffects.Clamp(DeepTalkRecipient, new ConversationSide(1, 0, "deep_talk", 9));
        Assert.Equal(new ConversationSide(1, 0, "deep_talk", 9), side);
    }

    [Fact]
    public void A_value_outside_the_range_is_clamped()
    {
        Assert.Equal(15, ConversationEffects.Clamp(DeepTalkRecipient, new ConversationSide(1, 0, "deep_talk", 40)).Opinion);
        Assert.Equal(-15, ConversationEffects.Clamp(InsultRecipient, new ConversationSide(1, 0, "insulted", -80)).Opinion);
        Assert.Equal(-5, ConversationEffects.Clamp(InsultRecipient, new ConversationSide(1, 0, "insulted", -2)).Opinion);
    }

    [Fact]
    public void A_sign_that_disagrees_with_the_thought_takes_the_vanilla_value()
    {
        Assert.Equal(15, ConversationEffects.Clamp(DeepTalkRecipient, new ConversationSide(1, 0, "deep_talk", -7)).Opinion);
        Assert.Equal(-15, ConversationEffects.Clamp(InsultRecipient, new ConversationSide(1, 0, "insulted", 12)).Opinion);
        // slighted on the initiator's side is -1 to -3: vanilla's -5, then clamped
        var initiator = ConversationCatalog.Slight.DyadSides()[0];
        Assert.Equal(-3, ConversationEffects.Clamp(initiator, new ConversationSide(0, 1, "slighted", 0)).Opinion);
    }

    [Fact]
    public void A_thought_not_offered_for_the_side_is_none()
    {
        var side = ConversationEffects.Clamp(ConversationCatalog.Slight.DyadSides()[1], new ConversationSide(1, 0, "insulted", -10));
        Assert.Equal(("none", 0), (side.Thought, side.Opinion));
    }

    [Fact]
    public void No_side_offers_chitchat_as_a_word()
    {
        var words = ConversationCatalog.Held.Append(ConversationCatalog.FightAftermath)
            .SelectMany(spec => spec.DyadSides()).SelectMany(side => side.Thoughts).Select(t => ConversationWords.Of(t.Thought));
        Assert.DoesNotContain("chitchat", words);
    }

    [Fact]
    public void None_on_a_chitchat_applies_vanilla_s_chitchat_to_both()
    {
        var sides = ConversationCatalog.ChitchatSpec.DyadSides();
        // the initiator has none alone, the recipient none or slighted, as the reply's schema offers them
        Assert.Equal(["none"], sides[0].Thoughts.Select(t => ConversationWords.Of(t.Thought)));
        Assert.Equal(["none", "slighted"], sides[1].Thoughts.Select(t => ConversationWords.Of(t.Thought)));
        Assert.Equal(new ConversationSide(0, 1, "chitchat", 0), ConversationEffects.Clamp(sides[0], new ConversationSide(0, 1, "none", 0)));
        Assert.Equal(new ConversationSide(1, 0, "chitchat", 0), ConversationEffects.Clamp(sides[1], new ConversationSide(1, 0, "none", 0)));
        Assert.Equal(new ConversationSide(1, 0, "slighted", -2), ConversationEffects.Clamp(sides[1], new ConversationSide(1, 0, "slighted", -2)));
        // a missing side or a word not offered falls to the same ordinary effect
        Assert.Equal("chitchat", ConversationEffects.Clamp(sides[0], null).Thought);
        Assert.Equal("chitchat", ConversationEffects.Clamp(sides[1], new ConversationSide(1, 0, "insulted", -9)).Thought);
    }

    [Fact]
    public void None_on_a_deep_talk_or_kind_words_falls_to_chitchat_and_elsewhere_stays_nothing()
    {
        Assert.Equal("chitchat", ConversationEffects.Clamp(DeepTalkRecipient, new ConversationSide(1, 0, "none", 0)).Thought);
        Assert.Equal("chitchat", ConversationEffects.Clamp(DeepTalkRecipient, new ConversationSide(1, 0, "insulted", -10)).Thought);
        var kind = ConversationCatalog.KindWords.DyadSides();
        // vanilla gives the one who says kind words nothing, and the one who hears them at least small talk
        Assert.Equal("none", ConversationEffects.Clamp(kind[0], new ConversationSide(0, 1, "none", 0)).Thought);
        Assert.Equal("chitchat", ConversationEffects.Clamp(kind[1], new ConversationSide(1, 0, "none", 0)).Thought);
        Assert.Equal("none", ConversationEffects.Clamp(ConversationCatalog.Slight.DyadSides()[1], new ConversationSide(1, 0, "none", 0)).Thought);
        Assert.Equal("none", ConversationEffects.Clamp(ConversationCatalog.FightAftermath.DyadSides()[0], new ConversationSide(0, 1, "none", 0)).Thought);
    }

    [Fact]
    public void The_wire_offers_none_where_it_means_chitchat()
    {
        var wire = ConverseWire.Params(new Job.Conversation("c",
            new ConversationTrigger("interaction", "Chitchat", "chitchat", ConversationTier.C, 1, "Ada makes small talk with Bo.", null,
                ConversationCatalog.ChitchatSpec.DyadSides(), [ConversationEscalation.None]),
            [new ConversationSpeaker(1, "Ada", null, 30, "", ""), new ConversationSpeaker(2, "Bo", null, 30, "", "")], [], "", "",
            LineBounds.Dyad(300), []), SupportedLanguage.English);
        Assert.Equal([["none"], ["none", "slighted"]], wire.Trigger.Sides.Select(s => s.Thoughts.Select(t => t.Tag).ToArray()));
    }

    [Fact]
    public void A_fixed_thought_carries_no_opinion_of_the_models_choosing()
    {
        var side = ConversationEffects.Clamp(DeepTalkRecipient, new ConversationSide(1, 0, "chitchat", 12));
        Assert.Equal(("chitchat", 0), (side.Thought, side.Opinion));
    }

    [Fact]
    public void Every_offered_side_is_filled_once_and_unoffered_sides_are_dropped()
    {
        var offered = ConversationCatalog.KindWords.DyadSides();
        IReadOnlyList<ConversationSide> reply = [new(1, 0, "kind_words", 11), new(2, 0, "deep_talk", 15)];

        var sides = ConversationEffects.ClampAll(offered, reply);

        Assert.Equal([new ConversationSide(0, 1, "none", 0), new ConversationSide(1, 0, "kind_words", 11)], sides);
    }

    [Fact]
    public void An_escalation_not_offered_is_none()
    {
        var calm = ConversationCatalog.Offered(ConversationCatalog.DeepTalk, -60, fightRolled: false);
        Assert.Equal(ConversationEscalation.None, ConversationEffects.Escalation(calm, "social_fight"));

        var heated = ConversationCatalog.Offered(ConversationCatalog.Insult, -40, fightRolled: false);
        Assert.DoesNotContain(ConversationEscalation.SocialFight, heated);
        Assert.Equal(ConversationEscalation.ColdShoulder, ConversationEffects.Escalation(heated, "cold_shoulder"));

        Assert.Equal(ConversationEscalation.None, ConversationEffects.AtApply(ConversationEscalation.ColdShoulder, bothAlive: false, fightPossibleNow: true, fightingNow: false));
        Assert.Equal(ConversationEscalation.ColdShoulder, ConversationEffects.AtApply(ConversationEscalation.ColdShoulder, bothAlive: true, fightPossibleNow: false, fightingNow: false));
    }

    [Fact]
    public void A_rolled_fight_never_cools_to_a_cold_shoulder()
    {
        var offered = ConversationCatalog.Offered(ConversationCatalog.ChitchatSpec, -80, fightRolled: true);
        // the reply cannot trade the fight for a cold shoulder
        var chosen = ConversationEffects.Escalation(offered, "cold_shoulder", fightRolled: true);
        Assert.Equal(ConversationEscalation.SocialFight, chosen);

        Assert.Equal(ConversationEscalation.SocialFight, ConversationEffects.AtApply(chosen, bothAlive: true, fightPossibleNow: true, fightingNow: false));
        // drafted, downed, out of reach: nothing comes of it
        Assert.Equal(ConversationEscalation.None, ConversationEffects.AtApply(chosen, bothAlive: true, fightPossibleNow: false, fightingNow: false));
        // the game set them fighting meanwhile (always social fight, another interaction's roll): the fight stands
        Assert.Equal(ConversationEscalation.SocialFight, ConversationEffects.AtApply(chosen, bothAlive: true, fightPossibleNow: false, fightingNow: true));
        Assert.Equal(ConversationEscalation.None, ConversationEffects.AtApply(chosen, bothAlive: false, fightPossibleNow: false, fightingNow: true));
    }

    [Theory]
    [InlineData("Chitchat")]
    [InlineData("Slight")]
    [InlineData("Insult")]
    public void A_cold_shoulder_is_offered_only_at_minus_twenty_or_below(string def)
    {
        var spec = ConversationCatalog.For(def)!;
        Assert.Equal([ConversationEscalation.None], ConversationCatalog.Offered(spec, ConversationCatalog.ColdShoulderOpinion + 1, fightRolled: false));
        Assert.Equal([ConversationEscalation.None, ConversationEscalation.ColdShoulder], ConversationCatalog.Offered(spec, ConversationCatalog.ColdShoulderOpinion, fightRolled: false));
        Assert.Equal([ConversationEscalation.None], ConversationCatalog.Offered(ConversationCatalog.KindWords, -80, fightRolled: false));
    }

    [Fact]
    public void A_rolled_fight_is_the_only_ending_and_gets_the_fight_budget()
    {
        Assert.Equal([ConversationEscalation.SocialFight], ConversationCatalog.Offered(ConversationCatalog.Insult, -80, fightRolled: true));
        Assert.Equal([ConversationEscalation.SocialFight], ConversationCatalog.Offered(ConversationCatalog.Slight, 40, fightRolled: true));
        Assert.Equal(ConversationEnding.SocialFight, ConversationCatalog.Ending(fightRolled: true));
        Assert.Null(ConversationCatalog.Ending(fightRolled: false));
        Assert.Equal(new LineBounds(1, 8, 540), ConversationCatalog.Lines(ConversationCatalog.Slight, fightRolled: true));
        Assert.Equal(new LineBounds(1, 8, 300), ConversationCatalog.Lines(ConversationCatalog.Slight, fightRolled: false));
    }

    [Theory]
    [InlineData("RomanceAttempt", 0.12, 0.11, ConversationEnding.RomanceAccepted)]
    [InlineData("RomanceAttempt", 0.12, 0.12, ConversationEnding.RomanceRebuffed)]
    [InlineData("MarriageProposal", 0.9, 0.5, ConversationEnding.ProposalAccepted)]
    [InlineData("MarriageProposal", 0.0, 0.0, ConversationEnding.ProposalRejected)]
    [InlineData("Breakup", 0.5, 0.49, ConversationEnding.BrokeUp)]
    [InlineData("Breakup", 0.5, 0.5, ConversationEnding.TalkedOut)]
    public void A_consequential_outcome_is_the_roll_against_vanilla_s_chance(string def, double chance, double value, ConversationEnding expected) =>
        Assert.Equal(expected, ConversationOdds.Roll(def, chance, value));

    [Fact]
    public void Only_romances_proposals_and_breakups_are_rolled() => Assert.Null(ConversationOdds.Roll("DeepTalk", 1, 0));

    [Theory]
    [InlineData(50, 0.5)]
    [InlineData(0, 0.5)]
    [InlineData(-50, 0.75)]
    [InlineData(-100, 1.0)]
    [InlineData(-200, 1.0)]
    public void A_breakup_goes_ahead_more_surely_the_less_the_initiator_likes_the_partner(int opinion, double expected) =>
        Assert.Equal(expected, ConversationOdds.BreakupGoesAhead(opinion), 6);

    [Theory]
    [InlineData(true, 2.0, 2.0, ConversationEnding.Recruited)]
    [InlineData(false, 0.8, 0.0, ConversationEnding.ResistanceBroken)]
    [InlineData(false, 5.0, 4.2, ConversationEnding.ResistanceWorn)]
    public void A_recruit_attempt_states_what_vanilla_s_worker_settled(bool joined, double before, double after, ConversationEnding expected) =>
        Assert.Equal(expected, ConversationOdds.Recruit(joined, before, after));

    [Fact]
    public void A_recruit_attempt_that_moved_nothing_is_not_voiced() => Assert.Null(ConversationOdds.Recruit(false, 0, 0));

    [Fact]
    public void Consequential_kinds_are_held_without_sides_and_with_the_calm_word_only()
    {
        foreach (var spec in ConversationCatalog.Consequential)
        {
            Assert.True(spec.Consequential);
            Assert.Same(spec, ConversationCatalog.For(spec.Def));
            Assert.Empty(spec.DyadSides());
            Assert.Equal(ConversationTier.A, spec.Tier);
            Assert.Equal([ConversationEscalation.None], ConversationCatalog.Offered(spec, -80, fightRolled: false));
        }
        Assert.Null(ConversationCatalog.For(ConversationCatalog.RecruitAttempt.Def));
        Assert.Null(ConversationCatalog.For(ConversationCatalog.FightAftermath.Def));
    }

    [Fact]
    public void A_yes_raises_the_severity_where_the_kind_has_one()
    {
        Assert.Equal(7, ConversationSeverity.Base(ConversationCatalog.RomanceAttempt, ConversationEnding.RomanceAccepted));
        Assert.Equal(6, ConversationSeverity.Base(ConversationCatalog.RomanceAttempt, ConversationEnding.RomanceRebuffed));
        Assert.Equal(6, ConversationSeverity.Base(ConversationCatalog.RecruitAttempt, ConversationEnding.Recruited));
        Assert.Equal(3, ConversationSeverity.Base(ConversationCatalog.RecruitAttempt, ConversationEnding.ResistanceWorn));
        Assert.Equal(8, ConversationSeverity.Base(ConversationCatalog.MarriageProposal, ConversationEnding.ProposalAccepted));
        Assert.Equal(4, ConversationSeverity.Base(ConversationCatalog.FightAftermath, null));
    }

    [Fact]
    public void A_monologue_says_a_line_or_two_with_no_sides()
    {
        var spec = ConversationCatalog.MentalBreak;
        Assert.True(spec.Monologue);
        Assert.Equal("mental_break", spec.Trigger);
        Assert.Equal(new LineBounds(1, 2, spec.Budget), ConversationCatalog.Lines(spec, fightRolled: false));
        Assert.Empty(spec.DyadSides());
    }

    [Fact]
    public void A_fight_s_aftermath_offers_a_little_either_way_on_both_sides()
    {
        var sides = ConversationCatalog.FightAftermath.DyadSides();
        Assert.Equal(2, sides.Count);
        Assert.All(sides, side => Assert.Equal([ConversationThought.DeepTalk, ConversationThought.Slighted, ConversationThought.None], side.Thoughts.Select(t => t.Thought)));
        Assert.Equal("fight_aftermath", ConversationCatalog.FightAftermath.Trigger);
    }

    [Theory]
    [InlineData(ConversationEnding.SocialFight, "social_fight")]
    [InlineData(ConversationEnding.RomanceAccepted, "romance_accepted")]
    [InlineData(ConversationEnding.RomanceRebuffed, "romance_rebuffed")]
    [InlineData(ConversationEnding.ProposalAccepted, "proposal_accepted")]
    [InlineData(ConversationEnding.ProposalRejected, "proposal_rejected")]
    [InlineData(ConversationEnding.BrokeUp, "broke_up")]
    [InlineData(ConversationEnding.TalkedOut, "talked_out")]
    [InlineData(ConversationEnding.Recruited, "recruited")]
    [InlineData(ConversationEnding.ResistanceBroken, "resistance_broken")]
    [InlineData(ConversationEnding.ResistanceWorn, "resistance_worn")]
    public void Every_ending_has_the_wire_word_the_server_knows(ConversationEnding ending, string word) => Assert.Equal(word, ConversationWords.Of(ending));

    [Fact]
    public void A_rolled_fight_stands_whatever_the_reply_says()
    {
        IReadOnlyList<ConversationEscalation> rolled = [ConversationEscalation.SocialFight];
        Assert.Equal(ConversationEscalation.SocialFight, ConversationEffects.Escalation(rolled, "none", fightRolled: true));
        Assert.Equal(ConversationEscalation.SocialFight, ConversationEffects.Escalation(rolled, null, fightRolled: true));
        var passed = ConversationCatalog.Offered(ConversationCatalog.Insult, -40, fightRolled: false);
        Assert.Equal(ConversationEscalation.None, ConversationEffects.Escalation(passed, "social_fight", fightRolled: false));
        Assert.Equal(ConversationEscalation.ColdShoulder, ConversationEffects.Escalation(passed, "cold_shoulder", fightRolled: false));
    }

    [Theory]
    [InlineData(true, true, true, true)]
    [InlineData(true, true, false, false)]
    [InlineData(true, false, true, false)]
    [InlineData(false, true, true, false)]
    [InlineData(null, true, true, false)]
    public void The_fallback_starts_the_fight_vanilla_rolled_while_it_can_still_start(bool? roll, bool bothAlive, bool possible, bool starts)
    {
        Assert.Equal(starts, ConversationEffects.FightOnFallback(roll, bothAlive, possible));
    }

    [Fact]
    public void The_mood_side_effect_comes_with_ten_or_more()
    {
        Assert.True(ConversationWords.KeepsMoodSideEffect(ConversationThought.KindWords, 10));
        Assert.False(ConversationWords.KeepsMoodSideEffect(ConversationThought.KindWords, 9));
        Assert.True(ConversationWords.KeepsMoodSideEffect(ConversationThought.Insulted, -12));
        Assert.False(ConversationWords.KeepsMoodSideEffect(ConversationThought.DeepTalk, 15));
    }

    [Fact]
    public void The_event_severity_rises_for_a_fight_and_a_strong_opinion_and_stops_at_nine()
    {
        Assert.Equal(3, ConversationSeverity.Of(3, ConversationEscalation.None, [new(0, 1, "deep_talk", 9)]));
        Assert.Equal(4, ConversationSeverity.Of(3, ConversationEscalation.None, [new(0, 1, "deep_talk", 10)]));
        Assert.Equal(7, ConversationSeverity.Of(5, ConversationEscalation.SocialFight, [new(1, 0, "insulted", -15)]));
        Assert.Equal(9, ConversationSeverity.Of(8, ConversationEscalation.SocialFight, [new(1, 0, "deep_talk", 15)]));
    }

    [Fact]
    public void Each_kind_runs_to_its_own_length()
    {
        Assert.Equal(
            [("Chitchat", 300), ("DeepTalk", 420), ("Slight", 300), ("Insult", 360), ("KindWords", 360)],
            ConversationCatalog.PhaseOne.Select(s => (s.Def, ConversationCatalog.Lines(s, fightRolled: false).Budget)));
    }

    [Fact]
    public void Lines_are_held_to_the_speakers_and_the_bounds_and_keep_the_last()
    {
        IReadOnlyList<ConversationLine> reply =
        [
            new(0, "  Hello   there. "),
            new(2, "Nobody is speaker two."),
            new(1, ""),
            new(1, new string('a', 200) + "."),
            new(0, "Three."),
            new(1, "Four."),
            new(0, "Five."),
            new(1, "Six."),
            new(0, "Seven."),
            new(1, "Eight."),
            new(0, "Nine, the close."),
        ];

        var lines = ConversationLines.Clean(reply, 2, new LineBounds(2, 8, 100));

        Assert.Equal("Hello there.", lines[0].Text);
        Assert.Equal("Nine, the close.", lines[^1].Text);
        Assert.InRange(lines.Count, 2, 8);
        Assert.True(lines.Sum(l => SituationText.Measure(l.Text)) <= 100);
        Assert.DoesNotContain(lines, l => l.Text.StartsWith('a'));
    }

    [Fact]
    public void Stored_lines_carry_name_placeholders()
    {
        var names = new NameSet([new NamedText(NameKeys.Pawn(412), "Ada"), new NamedText(NameKeys.Pawn(977), "Bo")]);

        var stored = ConversationLines.Tokenize([new ConversationLine(0, "Bo, you saw what Ada did?")], names);

        Assert.Equal("⟦pawn:977|Bo⟧, you saw what ⟦pawn:412|Ada⟧ did?", stored[0].Text);
        Assert.Equal("Bo, you saw what Ada did?", NameTokens.RenderStored(stored[0].Text));
    }
}

// The situation renderer against a fixed colony moment: Ada and Bo in the dining room on a rainy evening.
public class SituationTextTests
{
    private static readonly SceneFacts DiningRoom = new(19, "Rain", "spring", "dining room", Outdoors: false, "The Kinship of the Stream", ["Dorn's body lies by the freezer, unburied"]);

    private static readonly SpeakerFacts Ada = new(
        "Ada",
        "Eating simple meal.",
        Drafted: false,
        MentalState: null,
        new MoodFacts(0.3f, 0.35f, 0.2f, 0.05f),
        ["grieving Dorn", "slept in the cold", "ate without a table"],
        ["hungry", "in pain"],
        ["Bandaged cut (left arm)"],
        [new StanceFacts("Bo", 34, "lover", 1.2f, "kind words", 1)]);

    [Fact]
    public void The_scene_names_the_hour_season_weather_room_and_what_lies_near()
    {
        Assert.Equal(
            "Evening in spring, rain. The dining room of The Kinship of the Stream. Dorn's body lies by the freezer, unburied.",
            SituationText.Scene(DiningRoom));
        Assert.Equal("Night. Outdoors.", SituationText.Scene(new SceneFacts(23, null, null, null, Outdoors: true, null)));
    }

    [Fact]
    public void A_speakers_situation_reads_activity_mood_needs_health_and_stances()
    {
        Assert.Equal(
            "Ada is eating simple meal. Ada is on edge: grieving Dorn, slept in the cold. Hungry, in pain. Ada has bandaged cut (left arm).\n" +
            "Ada about Bo: friend (34), lover; gets on easily; fond memory: kind words.",
            SituationText.Speaker(Ada));
    }

    [Fact]
    public void A_mental_state_or_the_draft_stands_in_for_the_activity()
    {
        var broken = Ada with { MentalState = "sad wander", Mood = null, Thoughts = [], Needs = [], Health = [], Stances = [] };
        Assert.Equal("Ada is in a sad wander.", SituationText.Speaker(broken));
        Assert.Equal("Ada is drafted.", SituationText.Speaker(broken with { MentalState = null, Drafted = true }));
    }

    [Theory]
    [InlineData(-60, "hates")]
    [InlineData(-59, "dislikes")]
    [InlineData(-20, "dislikes")]
    [InlineData(-19, "cool")]
    [InlineData(-5, "cool")]
    [InlineData(-4, "neutral")]
    [InlineData(4, "neutral")]
    [InlineData(5, "warm")]
    [InlineData(20, "friend")]
    [InlineData(60, "close")]
    public void Opinions_fall_in_the_documented_buckets(int opinion, string word) => Assert.Equal(word, SituationText.OpinionWord(opinion));

    [Theory]
    [InlineData(0.04f, "close to breaking")]
    [InlineData(0.1f, "stressed")]
    [InlineData(0.3f, "on edge")]
    [InlineData(0.5f, "steady")]
    [InlineData(0.7f, "content")]
    [InlineData(0.95f, "happy")]
    public void Mood_reads_against_the_pawns_own_thresholds(float level, string word) =>
        Assert.Equal(word, SituationText.MoodWord(new MoodFacts(level, 0.35f, 0.2f, 0.05f)));

    [Fact]
    public void A_stance_says_when_two_pawns_grate_and_what_still_stings()
    {
        Assert.Equal("Bo about Ada: dislikes (-30); grates on Bo; sore memory: insulted.",
            SituationText.Stance("Bo", new StanceFacts("Ada", -30, null, -1.5f, "insulted", -1)));
    }

    [Fact]
    public void Each_part_is_held_to_its_budget()
    {
        var crowded = Ada with { Stances = [.. Enumerable.Repeat(new StanceFacts("Bo", 34, "lover", 1.2f, "a long memory of an old quarrel that still aches in the cold", 1), 30)] };
        Assert.True(SituationText.Speaker(crowded).Length <= SituationText.SpeakerChars);

        var events = SituationText.Events(Enumerable.Repeat("Yesterday Ada and Bo fought off the raid together", 10));
        Assert.Equal(SituationText.MaxSharedEvents, events.Split('\n').Length);
        Assert.StartsWith("- Yesterday Ada and Bo fought off the raid together.", events, StringComparison.Ordinal);
        Assert.Equal("", SituationText.Events([]));
    }
}

// The situation block in another language: the frames and words come from the phrase table the mod fills from its
// keyed strings, and a frame whose placeholders do not match the English one is not trusted.
public class SituationPhrasesTests
{
    private static readonly SituationPhrases Chinese = new()
    {
        LowerLabels = false,
        Evening = "傍晚",
        WhenSeasonWeather = "{1}的{0}，{2}。",
        RoomOf = "{1}的{0}。",
        Doing = "{0}正在{1}。",
        MoodThoughts = "{0}{1}：{2}。",
        MoodOnEdge = "心神不宁",
        Conditions = "{0}有{1}。",
        Stance = "{0}对{1}：{2}（好感{3}）",
        OpinionFriend = "朋友",
        GetsOn = "相处融洽",
        FondMemory = "美好回忆：{0}",
        ListSeparator = "，",
        ClauseSeparator = "；",
        FullStop = "。",
    };

    [Fact]
    public void English_is_the_default_table()
    {
        var scene = new SceneFacts(19, "rain", "spring", "dining room", Outdoors: false, "Blue Ocean");
        Assert.Equal(SituationText.Scene(scene), SituationText.Scene(scene, SituationPhrases.English));
        Assert.Equal("Evening in spring, rain. The dining room of Blue Ocean.", SituationText.Scene(scene));
    }

    [Fact]
    public void A_substituted_table_writes_the_whole_block_in_its_language()
    {
        Assert.Equal("春季的傍晚，雨。蓝海的餐厅。", SituationText.Scene(new SceneFacts(19, "雨", "春季", "餐厅", Outdoors: false, "蓝海"), Chinese));
        var ada = new SpeakerFacts("艾达", "吃简单的饭。", Drafted: false, MentalState: null, new MoodFacts(0.3f, 0.35f, 0.2f, 0.05f),
            ["悲伤", "睡在寒冷中"], ["饥饿", "中等疼痛"], ["割伤（左臂）"], [new StanceFacts("博", 34, "恋人", 1.2f, "亲切的话", 1)]);
        Assert.Equal(
            "艾达正在吃简单的饭。艾达心神不宁：悲伤，睡在寒冷中。饥饿，中等疼痛。艾达有割伤（左臂）。\n" +
            "艾达对博：朋友（好感34），恋人；相处融洽；美好回忆：亲切的话。",
            SituationText.Speaker(ada, Chinese));
    }

    [Theory]
    [InlineData("{0}正在{1}。", "{0}正在{1}。")]
    [InlineData("{1}，{0}在做。", "{1}，{0}在做。")]
    [InlineData("{0}正在。", "{0} is {1}.")]
    [InlineData("{0}正在{1}{2}。", "{0} is {1}.")]
    [InlineData("{0正在{1}。", "{0} is {1}.")]
    [InlineData("", "{0} is {1}.")]
    [InlineData(null, "{0} is {1}.")]
    public void A_translated_frame_is_kept_only_with_the_english_placeholders(string? translated, string expected) =>
        Assert.Equal(expected, TextFrame.Checked("{0} is {1}.", translated));

    [Theory]
    [InlineData(",", ", ")]
    [InlineData("，", "，")]
    [InlineData("、", "、")]
    [InlineData(" ; ", "; ")]
    [InlineData(null, ", ")]
    public void A_translated_mark_becomes_a_separator_with_a_space_only_after_a_half_width_mark(string? translated, string expected) =>
        Assert.Equal(expected, TextFrame.Separator(",", translated));

    [Fact]
    public void The_card_takes_its_labels_from_the_table()
    {
        var labels = new PawnCardLabels
        {
            Temperament = "性情{0}", Speech = "说话{0}", Outlook = "看待未来{0}", Persona = "{0}：{1}。", Wants = "渴望：{0}。",
            Fears = "害怕：{0}。", Habit = "习惯：{0}。", Origin = "出身：{0}", Saga = "传奇：", Memory = "记忆：{0}", ListSeparator = "，", FullStop = "。",
        };
        var card = PawnCard.Render("切达", PersonaOf.Plain("温和", "朴实", "乐观", "自己的厨房", "溺水", "做饭时哼歌"),
            new PawnOrigin("切达从小拾荒。", null, null), new PawnSaga([new SagaEntry(1, "他守住了大门。")]), "切达记得那次袭击。", labels: labels);
        Assert.Equal("切达：性情温和，说话朴实，看待未来乐观。渴望：自己的厨房。害怕：溺水。习惯：做饭时哼歌。\n出身：切达从小拾荒。\n传奇：\n- 他守住了大门。\n记忆：切达记得那次袭击。\n", card);
    }

    [Fact]
    public void Unspaced_text_is_measured_by_its_tokens_and_held_to_the_same_budget()
    {
        Assert.Equal(10, SituationText.Measure("Ada is ok."));
        Assert.Equal(5, SituationText.Measure("艾达好"[..2]));
        var crowded = new SpeakerFacts("艾达", null, Drafted: false, MentalState: null, Mood: null, [], [], [],
            [.. Enumerable.Repeat(new StanceFacts("博", 34, "恋人", 1.2f, "一段关于一场旧争吵的漫长回忆，在寒冷中仍然隐隐作痛", 1), 30)]);
        var text = SituationText.Speaker(crowded, Chinese);
        Assert.True(SituationText.Measure(text) <= SituationText.SpeakerChars);
        Assert.True(text.Length < SituationText.SpeakerChars / 2);
    }
}

// The converse wire as the server reads it: snake_case, the trigger's sides with their options, names as pairs.
public class ConverseWireTests
{
    private static Job.Conversation Sample() => new(
        "c1",
        new ConversationTrigger("interaction", "Insult", "insult", ConversationTier.B, 5, "Ada insulted Bo.", null,
            ConversationCatalog.Insult.DyadSides(), ConversationCatalog.Offered(ConversationCatalog.Insult, -30, fightRolled: false)),
        [new ConversationSpeaker(412, "Ada", "female", 34, "Ada: card", "Ada is eating."), new ConversationSpeaker(977, "Bo", "male", 29, "Bo: card", "Bo is cooking.")],
        [new ConversationListener(1203, "Cy", "eating at the next table")],
        "Evening.",
        "",
        ConversationCatalog.Lines(ConversationCatalog.Insult, fightRolled: false),
        [new NamedText("pawn:412", "Ada"), new NamedText(NameKeys.Colony, "The Kinship")]);

    [Fact]
    public void The_params_carry_the_documented_fields()
    {
        var json = JsonSerializer.Serialize(ConverseWire.Params(Sample(), SupportedLanguage.English), RpcJsonContext.Default.ConverseParams);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        Assert.Equal((int)SupportedLanguage.English, root.GetProperty("language").GetInt32());
        var trigger = root.GetProperty("trigger");
        Assert.Equal("B", trigger.GetProperty("tier").GetString());
        Assert.False(trigger.TryGetProperty("decision", out _));
        Assert.Equal(JsonValueKind.Null, trigger.GetProperty("about").ValueKind);
        Assert.Equal(JsonValueKind.Null, trigger.GetProperty("ending").ValueKind);
        Assert.False(trigger.TryGetProperty("fight", out _));
        var recipient = trigger.GetProperty("sides")[1];
        Assert.Equal((1, 0), (recipient.GetProperty("from").GetInt32(), recipient.GetProperty("to").GetInt32()));
        Assert.Equal("insulted", recipient.GetProperty("thoughts")[0].GetProperty("tag").GetString());
        Assert.Equal(-15, recipient.GetProperty("thoughts")[0].GetProperty("min").GetInt32());
        Assert.Equal(["none", "cold_shoulder"], trigger.GetProperty("escalations").EnumerateArray().Select(e => e.GetString()));
        Assert.Equal("Ada: card", root.GetProperty("speakers")[0].GetProperty("card").GetString());
        var lines = root.GetProperty("lines");
        Assert.Equal((1, 8, 360), (lines.GetProperty("min").GetInt32(), lines.GetProperty("max").GetInt32(), lines.GetProperty("budget").GetInt32()));
        Assert.False(lines.TryGetProperty("max_chars", out _));
        Assert.Equal("Ada", root.GetProperty("names").GetProperty("pawn:412").GetString());
        Assert.Equal("The Kinship", root.GetProperty("names").GetProperty("colony").GetString());
    }

    [Fact]
    public void A_rolled_outcome_travels_as_its_ending_word_beside_the_calm_word()
    {
        var spec = ConversationCatalog.RomanceAttempt;
        var job = Sample() with
        {
            Trigger = new ConversationTrigger("interaction", spec.Def, "romance attempt", spec.Tier, spec.Severity, "Ada makes a romantic advance on Bo.", null,
                spec.DyadSides(), ConversationCatalog.Offered(spec, 0, fightRolled: false), ConversationEnding.RomanceRebuffed),
        };
        var json = JsonSerializer.Serialize(ConverseWire.Params(job, SupportedLanguage.English), RpcJsonContext.Default.ConverseParams);
        using var doc = JsonDocument.Parse(json);
        var trigger = doc.RootElement.GetProperty("trigger");

        Assert.Equal("romance_rebuffed", trigger.GetProperty("ending").GetString());
        Assert.Equal(["none"], trigger.GetProperty("escalations").EnumerateArray().Select(e => e.GetString()));
        Assert.Equal(0, trigger.GetProperty("sides").GetArrayLength());
    }

    [Fact]
    public void A_conversation_s_ending_round_trips_through_the_payload()
    {
        var payload = new EventPayload.Conversation("interaction", "Breakup", 7, 100, new PawnRef(1, "Ada"), [new PawnRef(1, "Ada"), new PawnRef(2, "Bo")], null, "",
            [new ConversationLine(0, "We need to talk.")], null, "none", Ending: "talked_out");

        var read = Assert.IsType<EventPayload.Conversation>(EventPayload.FromJson(payload.ToJson()));
        Assert.Equal("talked_out", read.Ending);
        Assert.Contains("\"ending\":\"talked_out\"", payload.ToJson(), StringComparison.Ordinal);
    }

    [Fact]
    public void A_rolled_fight_travels_as_the_ending_with_its_word_alone_and_its_budget()
    {
        var job = Sample() with
        {
            Trigger = Sample().Trigger with { Escalations = ConversationCatalog.Offered(ConversationCatalog.Insult, -30, fightRolled: true), Ending = ConversationCatalog.Ending(fightRolled: true) },
            Lines = ConversationCatalog.Lines(ConversationCatalog.Insult, fightRolled: true),
        };
        var json = JsonSerializer.Serialize(ConverseWire.Params(job, SupportedLanguage.English), RpcJsonContext.Default.ConverseParams);
        using var doc = JsonDocument.Parse(json);
        var trigger = doc.RootElement.GetProperty("trigger");

        Assert.Equal("social_fight", trigger.GetProperty("ending").GetString());
        Assert.Equal(["social_fight"], trigger.GetProperty("escalations").EnumerateArray().Select(e => e.GetString()));
        Assert.Equal(540, doc.RootElement.GetProperty("lines").GetProperty("budget").GetInt32());
    }

    [Fact]
    public void The_reply_reads_back_into_the_result_case()
    {
        const string reply = """{"lines":[{"speaker":0,"text":"You burned the stew."},{"speaker":1,"text":"Cook it yourself."}],"sides":[{"from":1,"to":0,"thought":"insulted","opinion":-9}],"escalation":"cold_shoulder","note":null}""";
        var wire = JsonSerializer.Deserialize(reply, RpcJsonContext.Default.ConverseWireResult)!;

        var result = ConverseWire.Result(Sample(), wire);

        Assert.Equal("c1", result.Key);
        Assert.Equal(2, result.Lines.Count);
        Assert.Equal(new ConversationSide(1, 0, "insulted", -9), Assert.Single(result.Sides));
        Assert.Equal("cold_shoulder", result.Escalation);
    }

    [Fact]
    public void The_past_talks_and_the_topics_travel_and_used_and_gist_read_back()
    {
        var job = Sample() with
        {
            Talked = ["the clay for the oven (3 hours ago)"],
            Topics = [new TopicOffer(0, "a want", "a full kitchen"), new TopicOffer(1, "shared, 2 days ago", "the raid")],
        };
        var json = JsonSerializer.Serialize(ConverseWire.Params(job, SupportedLanguage.English), RpcJsonContext.Default.ConverseParams);
        using var doc = JsonDocument.Parse(json);

        Assert.Equal("the clay for the oven (3 hours ago)", doc.RootElement.GetProperty("talked")[0].GetString());
        var topic = doc.RootElement.GetProperty("topics")[1];
        Assert.Equal((1, "shared, 2 days ago", "the raid"), (topic.GetProperty("speaker").GetInt32(), topic.GetProperty("label").GetString(), topic.GetProperty("text").GetString()));

        const string reply = """{"lines":[{"speaker":0,"text":"A kitchen."}],"sides":[],"escalation":"none","note":null,"used":[1,1,7,-1],"gist":" a full kitchen "}""";
        var result = ConverseWire.Result(job, JsonSerializer.Deserialize(reply, RpcJsonContext.Default.ConverseWireResult)!);
        Assert.Equal([1], result.Used!);
        Assert.Equal("a full kitchen", result.Gist);

        var plain = JsonSerializer.Serialize(ConverseWire.Params(Sample(), SupportedLanguage.English), RpcJsonContext.Default.ConverseParams);
        using var empty = JsonDocument.Parse(plain);
        Assert.Equal(0, empty.RootElement.GetProperty("topics").GetArrayLength());
        var old = ConverseWire.Result(Sample(), JsonSerializer.Deserialize("""{"lines":[],"sides":[],"escalation":"none"}""", RpcJsonContext.Default.ConverseWireResult)!);
        Assert.Empty(old.Used!);
        Assert.Null(old.Gist);
    }

    [Fact]
    public void The_conversation_event_keeps_its_gist_and_topics()
    {
        var payload = new EventPayload.Conversation("interaction", "DeepTalk", 77, 1_000, new PawnRef(1, "Ada"), [new PawnRef(1, "Ada"), new PawnRef(2, "Bo")],
            null, "", [new ConversationLine(0, "Sit.")], null, "none", "⟦pawn:2|Bo⟧'s stew", [new TopicRef(0, "want", "want", Told: true)]);

        var back = Assert.IsType<EventPayload.Conversation>(EventPayload.FromJson(payload.ToJson()));

        Assert.Equal("⟦pawn:2|Bo⟧'s stew", back.Gist);
        Assert.Equal(new TopicRef(0, "want", "want", true), Assert.Single(back.Topics!));
        Assert.Contains("\"gist\":", payload.ToJson(), StringComparison.Ordinal);
        Assert.Equal([new NamedText("pawn:2", "Bo")], PayloadPeople.Placeholders(back).Distinct());
    }

    [Fact]
    public void The_conversation_event_round_trips_through_the_ledger_json()
    {
        var payload = new EventPayload.Conversation("interaction", "DeepTalk", 77, 1_000, new PawnRef(1, "Ada"), [new PawnRef(1, "Ada"), new PawnRef(2, "Bo")],
            null, "the dining room", [new ConversationLine(0, "⟦pawn:2|Bo⟧, sit.")], [new ConversationSide(1, 0, "deep_talk", 8)], "none");

        var back = Assert.IsType<EventPayload.Conversation>(EventPayload.FromJson(payload.ToJson()));

        Assert.Equal(EventKind.Conversation, back.Kind);
        Assert.Contains("\"kind\":\"conversation\"", payload.ToJson(), StringComparison.Ordinal);
        Assert.Contains("\"log_id\":77", payload.ToJson(), StringComparison.Ordinal);
        Assert.Equal(payload.Lines, back.Lines);
        Assert.Equal(payload.Sides, back.Sides);
    }

    [Fact]
    public void A_thought_line_round_trips_and_a_spoken_line_stores_no_thought_field()
    {
        var payload = new EventPayload.Conversation("interaction", "Slight", 78, 1_000, new PawnRef(1, "Ada"), [new PawnRef(1, "Ada"), new PawnRef(2, "Bo")],
            null, "", [new ConversationLine(0, "Nice hat."), new ConversationLine(1, "As if she knows hats.", Thought: true)], null, "none");
        var json = payload.ToJson();

        var back = Assert.IsType<EventPayload.Conversation>(EventPayload.FromJson(json));

        Assert.Equal(payload.Lines, back.Lines);
        Assert.Null(back.Lines[0].Thought);
        Assert.True(back.Lines[1].Thought);
        Assert.Contains("{\"speaker\":0,\"text\":\"Nice hat.\"}", json, StringComparison.Ordinal);
        Assert.Contains("\"thought\":true", json, StringComparison.Ordinal);
    }

    [Fact]
    public void A_conversation_stored_before_thoughts_reads_every_line_as_spoken()
    {
        const string stored = """{"kind":"conversation","trigger":"interaction","def":"Chitchat","log_id":5,"trigger_tick":1000,"initiator":{"id":1,"name":"Ada"},"speakers":[{"id":1,"name":"Ada"},{"id":2,"name":"Bo"}],"place":"","lines":[{"speaker":0,"text":"Cold out."},{"speaker":1,"text":"It is."}],"escalation":"none"}""";

        var back = Assert.IsType<EventPayload.Conversation>(EventPayload.FromJson(stored));

        Assert.All(back.Lines, l => Assert.Null(l.Thought));
    }

    [Fact]
    public void Clean_keeps_a_thought_marked_and_reads_any_other_line_as_spoken()
    {
        IReadOnlyList<ConversationLine> reply = [new(0, "Hello.", Thought: false), new(1, " Not  now. ", Thought: true), new(0, "Fine.")];

        var lines = ConversationLines.Clean(reply, 2, new LineBounds(1, 8, 100));

        Assert.Equal([new ConversationLine(0, "Hello."), new ConversationLine(1, "Not now.", true), new ConversationLine(0, "Fine.")], lines);
    }

    [Fact]
    public void A_reply_s_thoughts_read_back_into_the_result_case()
    {
        const string reply = """{"lines":[{"speaker":0,"text":"Lovely stew."},{"speaker":0,"text":"Too much salt again.","thought":true},{"speaker":1,"text":"Thanks."}],"sides":[],"escalation":"none","note":null}""";

        var result = ConverseWire.Result(Sample(), JsonSerializer.Deserialize(reply, RpcJsonContext.Default.ConverseWireResult)!);

        Assert.Equal([null, true, null], result.Lines.Select(l => l.Thought));
        Assert.Equal("Too much salt again.", result.Lines[1].Text);
    }

    [Fact]
    public void A_stored_conversation_with_a_decision_field_still_reads()
    {
        const string stored = """{"kind":"conversation","trigger":"interaction","def":"DeepTalk","log_id":77,"trigger_tick":1000,"initiator":{"id":1,"name":"Ada"},"speakers":[{"id":1,"name":"Ada"},{"id":2,"name":"Bo"}],"place":"the dining room","lines":[{"speaker":0,"text":"Sit."}],"decision":{"kind":"romance","answer":"no","prior":0.04,"forced":true},"sides":[{"from":1,"to":0,"thought":"deep_talk","opinion":8}],"escalation":"none"}""";

        var back = Assert.IsType<EventPayload.Conversation>(EventPayload.FromJson(stored));

        Assert.Equal("Sit.", Assert.Single(back.Lines).Text);
        Assert.Equal(new ConversationSide(1, 0, "deep_talk", 8), Assert.Single(back.Sides!));
        Assert.Equal("none", back.Escalation);
        Assert.Null(back.Gist);
        Assert.Null(back.Topics);
    }
}

// The server counts a line and trims a reply the same way (AIServer/tests/test_measure.py reads the same cases from
// its copy, AIServer/tests/fixtures/conversation_lengths.json, and checks that the two copies are one file).
public class MeasureParityTests
{
    private static readonly Lazy<JsonNode> Cases = new(() => JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "ConversationLengths.json")))!);

    public static TheoryData<int> MeasureCases => Indices("measure");

    public static TheoryData<int> FitCases => Indices("fit");

    private static TheoryData<int> Indices(string section)
    {
        var data = new TheoryData<int>();
        for (var i = 0; i < Cases.Value[section]!.AsArray().Count; i++) data.Add(i);
        return data;
    }

    [Theory]
    [MemberData(nameof(MeasureCases))]
    public void A_text_measures_as_the_server_measures_it(int index)
    {
        var item = Cases.Value["measure"]![index]!;
        Assert.Equal(item["measure"]!.GetValue<int>(), SituationText.Measure(item["text"]!.GetValue<string>()));
    }

    [Theory]
    [MemberData(nameof(FitCases))]
    public void A_reply_is_fitted_as_the_server_fits_it(int index)
    {
        var item = Cases.Value["fit"]![index]!;
        var bounds = new LineBounds(item["min"]!.GetValue<int>(), item["max"]!.GetValue<int>(), item["budget"]!.GetValue<int>());

        var fitted = ConversationLines.Fit(Lines(item["lines"]!), bounds);

        Assert.Equal(Lines(item["fitted"]!), fitted);
    }

    private static List<ConversationLine> Lines(JsonNode node) =>
        [.. node.AsArray().Select(l => new ConversationLine(l!["speaker"]!.GetValue<int>(), l["text"]!.GetValue<string>()))];
}
