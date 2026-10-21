using AICore.Conversations;
using AICore.Ledger;

namespace AICore.Tests;

public class GroupTalkTests
{
    private static readonly TriggerSpec Group = ConversationCatalog.GroupChat;

    private static GroupMember At(int pawn, int x, int z, Gathering gathering = Gathering.Social, int? table = null) => new(pawn, x, z, gathering, table);

    private static bool Clear(GroupMember a, GroupMember b) => true;

    [Fact]
    public void A_group_has_the_initiator_s_two_sides_with_each_other_speaker_offered_as_chitchat_s()
    {
        var sides = Group.Sides(4);

        Assert.Equal(6, sides.Count);
        Assert.Equal([(0, 1), (1, 0), (0, 2), (2, 0), (0, 3), (3, 0)], sides.Select(s => (s.From, s.To)));
        // the initiator's view of each is the ordinary chitchat alone; each other's view of the initiator none or slighted
        Assert.All(sides.Where(s => s.From == 0), s => Assert.False(s.HasChoice));
        Assert.All(sides.Where(s => s.To == 0), s => Assert.True(s.HasChoice));
        var words = sides.SelectMany(s => s.Thoughts).Select(t => ConversationWords.Of(t.Thought)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);
        Assert.Equal(["none", "slighted"], words);
        Assert.DoesNotContain(sides.SelectMany(s => s.Thoughts), t => t.Thought == ConversationThought.Chitchat);
    }

    [Fact]
    public void A_side_left_out_of_the_request_applies_vanilla_s_chitchat_and_the_offered_ones_clamp()
    {
        var sides = Group.Sides(3);
        // the reply filled only the sides with a choice; Cy's slight came back too strong
        var applied = ConversationEffects.ClampAll(sides, [new ConversationSide(1, 0, "none", 0), new ConversationSide(2, 0, "slighted", -9)]);

        Assert.Equal(["chitchat", "chitchat", "chitchat", "slighted"], applied.Select(s => s.Thought));
        Assert.Equal(-3, applied.Single(s => s.From == 2).Opinion);
    }

    [Fact]
    public void A_group_is_not_a_dyad_or_a_monologue_and_states_no_escalation_or_ending()
    {
        Assert.Equal("group_chat", Group.Trigger);
        Assert.False(Group.IsChitchat);
        Assert.Equal([ConversationEscalation.None], ConversationCatalog.Offered(Group, -80, fightRolled: false));
        Assert.Equal(ConversationTier.B, Group.Tier);
        Assert.Empty(Group.Sides(1));
        Assert.Equal(2, ConversationCatalog.ChitchatSpec.Sides(5).Count);
    }

    [Theory]
    [InlineData(3, 360)]
    [InlineData(4, 420)]
    [InlineData(5, 480)]
    public void The_budget_grows_by_a_line_s_worth_a_speaker_in_three_to_eight_lines(int speakers, int budget)
    {
        var lines = ConversationCatalog.Lines(Group, fightRolled: false, speakers);

        Assert.Equal(new LineBounds(3, 8, budget), lines);
        Assert.Equal(0, budget % 60);
    }

    [Fact]
    public void The_group_key_is_the_set_whoever_opens()
    {
        Assert.Equal("GroupChat:3:7:12", ConversationKeys.Group("GroupChat", [12, 3, 7]));
        Assert.Equal(ConversationKeys.Group("GroupChat", [7, 12, 3]), ConversationKeys.Group("GroupChat", [3, 7, 12]));
    }

    [Fact]
    public void The_largest_gathered_company_in_range_and_sight_is_picked_closest_first()
    {
        var members = new[]
        {
            At(1, 10, 10), At(2, 11, 10), At(3, 13, 12), At(4, 10, 15), At(5, 30, 30), At(6, 12, 11),
        };

        var group = GroupRules.Pick(members, Clear, seed: 1);

        Assert.NotNull(group);
        Assert.Equal(5, group.Count);
        Assert.DoesNotContain(5, group);
        // the others follow the initiator closest first
        var initiator = members.Single(m => m.Pawn == group[0]);
        var distances = group.Skip(1).Select(id => initiator.DistanceSquared(members.Single(m => m.Pawn == id))).ToList();
        Assert.Equal(distances.Order(), distances);
    }

    [Fact]
    public void No_group_without_two_others_in_company_out_of_sight_or_out_of_range()
    {
        Assert.Null(GroupRules.Pick([At(1, 0, 0), At(2, 1, 0)], Clear, 0));
        Assert.Null(GroupRules.Pick([At(1, 0, 0), At(2, 1, 0), At(3, 8, 0)], Clear, 0));
        Assert.Null(GroupRules.Pick([At(1, 0, 0), At(2, 1, 0), At(3, 2, 0)], (a, b) => false, 0));
        Assert.Null(GroupRules.Pick([At(1, 0, 0), At(2, 1, 0), At(3, 2, 0, Gathering.None)], Clear, 0));
    }

    [Fact]
    public void Diners_at_one_table_are_company_and_at_two_tables_are_not_but_a_pastime_joins_either()
    {
        var sameTable = new[] { At(1, 0, 0, Gathering.Table, 50), At(2, 1, 0, Gathering.Table, 50), At(3, 2, 0, Gathering.Table, 50) };
        Assert.Equal(3, GroupRules.Pick(sameTable, Clear, 0)!.Count);

        var twoTables = new[] { At(1, 0, 0, Gathering.Table, 50), At(2, 1, 0, Gathering.Table, 51), At(3, 2, 0, Gathering.Table, 52) };
        Assert.Null(GroupRules.Pick(twoTables, Clear, 0));

        var mixed = new[] { At(1, 0, 0, Gathering.Table, 50), At(2, 1, 0, Gathering.Table, 51), At(3, 2, 0) };
        Assert.Equal([3, 2, 1], GroupRules.Pick(mixed, Clear, 0));
    }

    [Fact]
    public void At_most_five_speak_and_a_throttled_group_is_passed_over()
    {
        var crowd = Enumerable.Range(1, 8).Select(i => At(i, i % 3, i / 3)).ToList();

        var group = GroupRules.Pick(crowd, Clear, 0)!;
        Assert.Equal(GroupRules.MaxSpeakers, group.Count);

        var held = ConversationKeys.Group("GroupChat", group);
        var other = GroupRules.Pick(crowd, Clear, 0, ids => ConversationKeys.Group("GroupChat", ids) != held);
        Assert.NotNull(other);
        Assert.NotEqual(held, ConversationKeys.Group("GroupChat", other));
    }

    [Fact]
    public void Who_opens_among_equal_groups_follows_the_seed()
    {
        var triangle = new[] { At(1, 0, 0), At(2, 1, 0), At(3, 0, 1) };

        var openers = Enumerable.Range(0, 40).Select(seed => GroupRules.Pick(triangle, Clear, seed)![0]).ToHashSet();

        Assert.True(openers.Count > 1);
        Assert.Equal(GroupRules.Pick(triangle, Clear, 7), GroupRules.Pick(triangle, Clear, 7));
    }

    [Fact]
    public void A_map_scans_every_few_seconds_and_waits_hours_after_a_group_or_seconds_after_a_refusal()
    {
        var pacer = new GroupPacer();

        Assert.True(pacer.ScanDue(0));
        Assert.False(pacer.ScanDue(GroupRules.ScanSeconds - 0.1));
        Assert.True(pacer.ScanDue(GroupRules.ScanSeconds));

        Assert.True(pacer.MapReady(1, 0, 0));
        pacer.Offered(1, 1_000);
        Assert.False(pacer.MapReady(1, 0, 1_000 + GroupRules.MapIntervalTicks - 1));
        Assert.True(pacer.MapReady(1, 0, 1_000 + GroupRules.MapIntervalTicks));
        Assert.True(pacer.MapReady(2, 0, 1_000));

        pacer.Declined(2, 10);
        Assert.False(pacer.MapReady(2, 10 + GroupRules.RetrySeconds - 1, 0));
        Assert.True(pacer.MapReady(2, 10 + GroupRules.RetrySeconds, 0));
        pacer.Reset();
        Assert.True(pacer.MapReady(1, 0, 1_001));
    }

    [Fact]
    public void An_ambient_group_needs_a_speaker_in_view_and_a_bucket_over_half_and_otherwise_queues_behind_events()
    {
        var scheduler = new ConversationScheduler(BudgetPolicy.For(ModelProvider.ChatGpt, ModelSize.SMALL));
        static ConversationCandidate Gathered(string key, bool onScreen = true, params int[] speakers) =>
            new(key, Group.Tier, Group.Severity, speakers, Intercepted: false, OnScreen: onScreen, PairKey: ConversationKeys.Group(Group.Def, speakers),
                PairThrottleTicks: Group.PairThrottleTicks, Ambient: true);

        Assert.Equal("ambient off screen", scheduler.Offer(Gathered("off", onScreen: false, 1, 2, 3), SchedulerGate.Open, 0, 0).Reason);
        Assert.True(scheduler.Offer(Gathered("a", true, 1, 2, 3), SchedulerGate.Open, 0, 0).Admitted);
        Assert.True(scheduler.PairHeld(ConversationKeys.Group(Group.Def, [3, 2, 1]), 100));
        // the same three again inside the day, with the bucket still full enough
        scheduler.Finished("a");
        Assert.Equal("pair throttle", scheduler.Offer(Gathered("b", true, 3, 1, 2), SchedulerGate.Open, 100, 100).Reason);
        // 4 a minute: one token left of four is under half, and an ambient group waits for more
        Assert.True(scheduler.Offer(new ConversationCandidate("x", ConversationTier.A, 6, [7, 8], Intercepted: true), SchedulerGate.Open, 100, 100).Admitted);
        Assert.True(scheduler.Offer(new ConversationCandidate("y", ConversationTier.A, 6, [9, 10], Intercepted: true), SchedulerGate.Open, 100, 100).Admitted);
        Assert.Equal("ambient budget", scheduler.Offer(Gathered("c", true, 4, 5, 6), SchedulerGate.Open, 100, 100).Reason);
    }

    [Fact]
    public void A_group_s_past_talks_are_every_talk_two_of_them_had_each_once_newest_first()
    {
        var ledger = new TopicLedger();
        static EventPayload.Conversation Talk(long tick, string gist, params int[] speakers) => new(
            "interaction", "Chitchat", null, tick, new PawnRef(speakers[0], "?"), [.. speakers.Select(s => new PawnRef(s, "?"))], null, "", [new ConversationLine(0, "Hi.")], null, "none", gist);
        ledger.Add(Talk(100, "the well", 1, 2));
        ledger.Add(Talk(200, "the party", 1, 2, 3, 4));
        ledger.Add(Talk(300, "the ruins", 3, 9));
        ledger.Add(Talk(400, "the stew", 2, 3));

        var talks = ledger.GroupTalks([1, 2, 3], 500);

        Assert.Equal(["the stew", "the party", "the well"], talks.Select(t => t.Gist));
    }

    [Fact]
    public void Each_speaker_of_a_group_draws_one_item_and_the_small_model_two_in_all()
    {
        Assert.Equal([1, 1, 1, 1, 1], TopicSampler.GroupCounts(5, small: false));
        Assert.Equal([1, 1, 0, 0], TopicSampler.GroupCounts(4, small: true));
    }
}
