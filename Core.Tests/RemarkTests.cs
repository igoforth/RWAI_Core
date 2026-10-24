using System.Text.Json;
using AICore.Conversations;
using AICore.Ledger;
using AICore.Perception;

namespace AICore.Tests;

// Event remarks (CONVERSATION.md 26): which events, who speaks, the pacing and the live place on the feed.
public class RemarkRulesTests
{
    [Theory]
    [InlineData(EventKind.Death, 9, null, false, true, true, null)]
    [InlineData(EventKind.Conversation, 9, null, false, true, true, "a conversation")]
    [InlineData(EventKind.Note, 9, null, false, true, true, "nothing that happened in place")]
    [InlineData(EventKind.Incident, 8, false, false, true, true, "silenced by its def")]
    [InlineData(EventKind.Message, 5, null, true, true, true, "on the deny list")]
    [InlineData(EventKind.Message, 3, null, false, true, true, "below the floor")]
    [InlineData(EventKind.Tale, 2, true, false, true, true, null)]
    [InlineData(EventKind.Downed, 6, null, false, false, false, "no place")]
    [InlineData(EventKind.Downed, 6, null, false, true, false, "no witness")]
    public void Skip_takes_the_default_rule_and_the_defs_override(EventKind kind, int severity, bool? declared, bool denied, bool place, bool perceived, string? reason) =>
        Assert.Equal(reason, RemarkRules.Skip(kind, severity, declared, denied, place, perceived));

    [Fact]
    public void A_death_and_a_downing_share_one_bucket()
    {
        Assert.Equal(RemarkRules.Bucket(EventKind.Death), RemarkRules.Bucket(EventKind.Downed));
        Assert.Equal(RemarkRules.Bucket(EventKind.Incident), RemarkRules.Bucket(EventKind.Letter));
        Assert.NotEqual(RemarkRules.Bucket(EventKind.Death), RemarkRules.Bucket(EventKind.MentalState));
    }

    [Fact]
    public void A_witness_speaks_before_one_who_only_heard_then_the_closest_to_the_victim()
    {
        RemarkPerceiver[] perceivers =
        [
            new(1, Saw: false, Hold: WitnessHold.Free, Closeness: 0.9, X: 10, Z: 10),
            new(2, Saw: true, Hold: WitnessHold.Free, Closeness: 0.25, X: 30, Z: 30),
            new(3, Saw: true, Hold: WitnessHold.Free, Closeness: 0.65, X: 40, Z: 40),
        ];

        Assert.Equal([3], RemarkRules.Speakers(perceivers, 0, 0));
    }

    [Fact]
    public void A_second_free_perceiver_within_the_pair_radius_makes_a_pair_never_three()
    {
        RemarkPerceiver[] perceivers =
        [
            new(1, true, WitnessHold.Free, 0.4, 10, 10),
            new(2, true, WitnessHold.Free, 0.4, 14, 10),
            new(3, false, WitnessHold.Free, 0.4, 11, 11),
            new(4, true, WitnessHold.Free, 0.4, 40, 40),
        ];

        // 1 is nearest the place; of those within six cells of it, the witness before the hearer
        Assert.Equal([1, 2], RemarkRules.Speakers(perceivers, 9, 9));
    }

    [Fact]
    public void Busy_perceivers_are_passed_over_and_none_free_is_no_one()
    {
        RemarkPerceiver[] busy = [new(1, true, WitnessHold.InTalk, 0.9, 0, 0, "DeepTalk"), new(2, false, WitnessHold.CannotSpeak, 0.9, 1, 1)];
        Assert.Empty(RemarkRules.Speakers(busy, 0, 0));
        RemarkPerceiver[] one = [new(1, true, WitnessHold.InBreak, 0.9, 0, 0), new(2, false, WitnessHold.Free, 0.1, 50, 50), new(3, true, WitnessHold.Free, 0.1, 80, 80)];
        Assert.Equal([3], RemarkRules.Speakers(one, 0, 0));
    }

    [Theory]
    [InlineData(-12, true, null, false, true, null)]
    [InlineData(-10, true, null, false, true, null)]
    [InlineData(-9, true, null, false, true, "a mild feeling")]
    [InlineData(-3, true, true, false, true, null)]
    [InlineData(-20, false, null, false, true, "a thought about no one else")]
    [InlineData(-20, true, false, false, true, "silenced by its def")]
    [InlineData(-20, true, null, true, true, "on the deny list")]
    [InlineData(-20, true, null, false, false, "no place")]
    public void A_thought_about_another_pawn_gives_its_thinker_a_line(int mood, bool aboutOther, bool? declared, bool denied, bool place, string? reason) =>
        Assert.Equal(reason, RemarkRules.FeltSkip(mood, aboutOther, declared, denied, place));

    [Fact]
    public void A_thinker_who_just_spoke_of_the_pawn_gives_no_second_line()
    {
        var abouts = new RemarkAbouts();
        abouts.Spoke([1, 2], [9], 1_000);

        Assert.True(abouts.Recent(1, 9, 1_000 + RemarkRules.FeltWindowTicks - 1));
        Assert.True(abouts.Recent(2, 9, 1_500));
        Assert.False(abouts.Recent(1, 9, 1_000 + RemarkRules.FeltWindowTicks));
        Assert.False(abouts.Recent(1, 8, 1_500));
        Assert.False(abouts.Recent(3, 9, 1_500));
        abouts.Clear();
        Assert.False(abouts.Recent(1, 9, 1_001));
        Assert.Equal("feeling", RemarkRules.Bucket(EventKind.Thought));
        Assert.Equal("felt", new PerceivedBy(0, Saw: false, Felt: true).Sense);
    }

    [Fact]
    public void A_remark_waits_only_when_a_witness_is_kept_by_a_conversation()
    {
        Assert.True(RemarkRules.Waits([new(1, true, WitnessHold.InTalk, 0.9, 0, 0, "DeepTalk"), new(2, true, WitnessHold.CannotSpeak, 0, 0, 0)]));
        Assert.True(RemarkRules.Waits([new(1, true, WitnessHold.QueuedTalk, 0.9, 0, 0, "FightAftermath")]));
        Assert.False(RemarkRules.Waits([new(1, true, WitnessHold.InRemark, 0.9, 0, 0), new(2, true, WitnessHold.InBreak, 0, 0, 0)]));
        Assert.False(RemarkRules.WaitOver(RemarkRules.WaitSeconds - 1, RemarkRules.WaitTicks - 1));
        Assert.True(RemarkRules.WaitOver(RemarkRules.WaitSeconds, 0));
        Assert.True(RemarkRules.WaitOver(0, RemarkRules.WaitTicks));
    }

    [Theory]
    [InlineData(EventKind.Death, 4, true)]
    [InlineData(EventKind.Downed, 6, false)]
    [InlineData(EventKind.Incident, RemarkRules.SevereSeverity, true)]
    [InlineData(EventKind.MentalState, RemarkRules.SevereSeverity - 1, false)]
    public void A_death_or_a_severe_event_is_not_paced(EventKind kind, int severity, bool severe) =>
        Assert.Equal(severe, RemarkRules.Severe(kind, severity));

    [Theory]
    // outside a threat: the map's windows hold back all but a severe event
    [InlineData(false, false, false, "a harm remark on the map just now", true, RemarkPacing.Throttled)]
    [InlineData(false, true, false, "a harm remark on the map just now", true, RemarkPacing.Go)]
    [InlineData(false, false, false, null, false, RemarkPacing.Go)]
    // during a threat: only the combat interval, and what it holds back is a hold candidate, severe or not
    [InlineData(true, false, false, "a harm remark on the map just now", true, RemarkPacing.Go)]
    [InlineData(true, false, false, "another remark on the map just now", false, RemarkPacing.Hold)]
    [InlineData(true, true, false, null, false, RemarkPacing.Hold)]
    [InlineData(true, false, true, "another remark on the map just now", false, RemarkPacing.Go)]
    public void During_a_threat_only_the_combat_interval_paces_and_the_rest_is_held(bool threat, bool severe, bool forced, string? mapHeld, bool combatReady, RemarkPacing pacing) =>
        Assert.Equal(pacing, RemarkRules.Pacing(threat, severe, forced, mapHeld, combatReady));

    [Theory]
    [InlineData(WitnessHold.NotColony, null, "not the colony's")]
    [InlineData(WitnessHold.CannotSpeak, null, "not able to speak")]
    [InlineData(WitnessHold.InBreak, null, "in a break")]
    [InlineData(WitnessHold.InRemark, null, "a remark of theirs is in flight")]
    [InlineData(WitnessHold.InTalk, "DeepTalk", "in a conversation of kind DeepTalk")]
    [InlineData(WitnessHold.QueuedTalk, "FightAftermath", "speaking in a queued talk of kind FightAftermath")]
    public void Each_hold_names_the_check_that_failed(WitnessHold hold, string? talk, string word) =>
        Assert.Equal(word, RemarkRules.Word(hold, talk));

    [Fact]
    public void None_free_counts_break_down_by_each_witness_reason()
    {
        var counts = new RemarkCounts();
        counts.NoneWasFree([new(1, true, WitnessHold.InTalk, 0, 0, 0, "DeepTalk"), new(2, true, WitnessHold.InRemark, 0, 0, 0)]);
        counts.NoneWasFree([new(3, true, WitnessHold.InTalk, 0, 0, 0, "DeepTalk"), new(4, true, WitnessHold.Free, 0, 0, 0)]);

        Assert.Equal(2, counts.Skips[RemarkCounts.NoneFree]);
        Assert.Equal(2, counts.Unfree["in a conversation of kind DeepTalk"]);
        Assert.Equal(1, counts.Unfree["a remark of theirs is in flight"]);
        Assert.False(counts.Unfree.ContainsKey("free"));
        Assert.EndsWith("no witness is free to speak 2 (witnesses: in a conversation of kind DeepTalk 2, a remark of theirs is in flight 1)", counts.Render(), StringComparison.Ordinal);
    }

    [Fact]
    public void The_pacer_holds_a_bucket_a_map_and_a_combat_window()
    {
        var pacer = new RemarkPacer();
        Assert.Null(pacer.MapHeld(1, "harm", 1_000));
        Assert.True(pacer.CombatReady(1, 1_000));
        pacer.Offered(1, "harm", 1_000, duringThreat: true);

        Assert.NotNull(pacer.MapHeld(1, "news", 1_000 + RemarkRules.MapIntervalTicks - 1));
        Assert.Null(pacer.MapHeld(1, "news", 1_000 + RemarkRules.MapIntervalTicks));
        Assert.NotNull(pacer.MapHeld(1, "harm", 1_000 + RemarkRules.MapIntervalTicks));
        Assert.Null(pacer.MapHeld(1, "harm", 1_000 + RemarkRules.BucketThrottleTicks));
        Assert.Null(pacer.MapHeld(2, "harm", 1_001));
        Assert.False(pacer.CombatReady(1, 1_000 + RemarkRules.CombatIntervalTicks - 1));
        Assert.True(pacer.CombatReady(2, 1_001));

        pacer.Reset();
        Assert.Null(pacer.MapHeld(1, "harm", 1_001));
        Assert.True(pacer.CombatReady(1, 1_001));
    }

    [Fact]
    public void A_map_holds_its_strongest_remark_and_lets_it_go_while_recent()
    {
        var holds = new RemarkHolds<string>();
        Assert.Null(holds.Hold(1, "downed", 6, 100));
        Assert.Equal("downed", holds.Hold(1, "death", 9, 200));
        Assert.Equal("weaker", holds.Hold(1, "weaker", 4, 300));
        Assert.Equal("death", holds.Release(1, 200 + RemarkRules.HeldTicks, out var stale));
        Assert.False(stale);
        Assert.Equal(0, holds.Count);

        _ = holds.Hold(2, "old", 5, 0);
        Assert.Null(holds.Release(2, RemarkRules.HeldTicks + 1, out stale));
        Assert.True(stale);
        Assert.Null(holds.Release(3, 0, out stale));
        Assert.False(stale);
    }

    [Fact]
    public void Counts_render_what_was_seen_offered_and_why_not()
    {
        var counts = new RemarkCounts();
        counts.Saw(place: true, witnesses: true);
        counts.Saw(place: true, witnesses: false);
        counts.Saw(place: false, witnesses: true);
        counts.Skipped("no witness");
        counts.Offer();
        counts.Spoke();
        counts.Drop("dropped: timed out");

        Assert.Equal((3, 2, 1, 1, 1, 1), (counts.Seen, counts.WithPlace, counts.WithWitnesses, counts.Offered, counts.Spoken, counts.Dropped));
        Assert.Equal("3 events seen, 2 with a place, 1 with witnesses; 1 offered, 1 spoken, 1 dropped; dropped: timed out 1, no witness 1", counts.Render());
        counts.Reset();
        Assert.Equal("0 events seen, 0 with a place, 0 with witnesses; 0 offered, 0 spoken, 0 dropped", counts.Render());
    }

    [Theory]
    [InlineData("{0} is fully healed.", "Ada is fully healed.", true)]
    [InlineData("{0} is fully healed.", "ADA IS FULLY HEALED.", true)]
    [InlineData("{0} is fully healed.", "Ada is wounded.", false)]
    [InlineData("Critical alert: {0}", "Critical alert: Colonist needs rescue", true)]
    [InlineData("{PAWN_labelShort} has formed a caravan {1}. Orders", "Ada has formed a caravan to the east. Orders", true)]
    [InlineData("{0}", "anything", false)]
    [InlineData("{0}.", "anything.", false)]
    public void A_keyed_pattern_matches_the_messages_built_from_its_key(string template, string text, bool matches) =>
        Assert.Equal(matches, KeyedPattern.Of(template).Matches(text));

    [Fact]
    public void A_keyed_pattern_wants_its_parts_in_order()
    {
        var pattern = KeyedPattern.Of("{0} left {1} behind");
        Assert.Equal(["left", "behind"], pattern.Parts);
        Assert.True(pattern.Matches("Ada left Bo behind"));
        Assert.False(pattern.Matches("behind it all, Ada left"));
    }

    [Fact]
    public void A_letters_opening_is_its_first_sentence_cut_at_a_word()
    {
        Assert.Equal("Raiders have arrived from the east.", RemarkText.Opening("Raiders have arrived from the east. They will attack at once."));
        var longText = string.Join(' ', Enumerable.Repeat("word", 80)) + ".";
        var cut = RemarkText.Opening(longText);
        Assert.True(cut.Length <= RemarkText.MaxChars + 3);
        Assert.EndsWith("word...", cut, StringComparison.Ordinal);
    }

    [Fact]
    public void A_remark_is_ambient_without_sides_or_topics_and_a_pair_says_two_to_four_lines()
    {
        var alone = ConversationCatalog.EventRemark;
        var pair = ConversationCatalog.EventRemarkPair;
        Assert.True(alone is { Remark: true, Ambient: true, Monologue: true });
        Assert.True(pair is { Remark: true, Ambient: true, Monologue: false, Group: false });
        Assert.True(ConversationCatalog.GroupChat.Ambient);
        Assert.Empty(pair.Sides(2));
        Assert.Equal(LineBounds.Monologue(RemarkRules.MonologueBudget), ConversationCatalog.Lines(alone, fightRolled: false, speakers: 1));
        Assert.Equal(new LineBounds(2, RemarkRules.PairMaxLines, RemarkRules.PairBudget), ConversationCatalog.Lines(pair, fightRolled: false));
        Assert.Equal((0, 0), TopicSampler.Counts(pair.Def, small: false, 0));
        Assert.Equal(["none"], ConversationCatalog.Offered(pair, -50, fightRolled: false).Select(ConversationWords.Of));
    }

    [Fact]
    public void A_remark_carries_how_each_speaker_took_it_in_and_others_carry_nothing()
    {
        var spec = ConversationCatalog.EventRemarkPair;
        var job = new Job.Conversation("r1",
            new ConversationTrigger(spec.Trigger, null, spec.Def, spec.Tier, spec.Severity, "Bo was killed by a raider.", null, [], [ConversationEscalation.None],
                Perceived: [new PerceivedBy(0, Saw: true), new PerceivedBy(1, Saw: false)]),
            [new ConversationSpeaker(1, "Ada", "female", 30, "", ""), new ConversationSpeaker(2, "Cy", "male", 40, "", "")],
            [], "", "", ConversationCatalog.Lines(spec, fightRolled: false), []);
        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(ConverseWire.Params(job, SupportedLanguage.English), RpcJsonContext.Default.ConverseParams));
        var trigger = doc.RootElement.GetProperty("trigger");

        Assert.Equal("event_remark", trigger.GetProperty("kind").GetString());
        Assert.Equal(["saw", "heard"], trigger.GetProperty("perceived").EnumerateArray().Select(p => p.GetProperty("sense").GetString()));
        Assert.Equal([0, 1], trigger.GetProperty("perceived").EnumerateArray().Select(p => p.GetProperty("speaker").GetInt32()));

        Assert.Equal(JsonValueKind.Null, trigger.GetProperty("about").ValueKind);
        var about = job with { Trigger = job.Trigger with { About = new ConversationAbout(3, "Bo", "steady.", "male") } };
        using var withAbout = JsonDocument.Parse(JsonSerializer.Serialize(ConverseWire.Params(about, SupportedLanguage.English), RpcJsonContext.Default.ConverseParams));
        Assert.Equal("male", withAbout.RootElement.GetProperty("trigger").GetProperty("about").GetProperty("gender").GetString());

        var plain = job with { Trigger = job.Trigger with { Perceived = null } };
        using var none = JsonDocument.Parse(JsonSerializer.Serialize(ConverseWire.Params(plain, SupportedLanguage.English), RpcJsonContext.Default.ConverseParams));
        Assert.False(none.RootElement.GetProperty("trigger").TryGetProperty("perceived", out _));
    }
}

public class EventPlacesTests
{
    [Fact]
    public void The_center_is_the_place_nearest_the_centroid_on_the_busiest_map()
    {
        EventPlace[] places = [new(1, 0, 0), new(1, 10, 0), new(1, 4, 1), new(2, 5, 5)];
        Assert.Equal(new EventPlace(1, 4, 1), EventPlaces.Center(places));
        Assert.Null(EventPlaces.Center([]));
        // a tie between maps goes to the lower id
        Assert.Equal(new EventPlace(1, 3, 3), EventPlaces.Center([new(2, 9, 9), new(1, 3, 3)]));
    }

    [Fact]
    public void Threats_carry_as_violence_and_the_rest_as_quiet()
    {
        Assert.Equal(PerceptionKind.Violence, EventPlaces.ForIncident("ThreatBig"));
        Assert.Equal(PerceptionKind.Quiet, EventPlaces.ForIncident("FactionArrival"));
        Assert.Equal(PerceptionKind.Quiet, EventPlaces.ForIncident(null));
        Assert.Equal(PerceptionKind.Violence, EventPlaces.ForLetter(LetterUrgency.AnyThreat));
        Assert.Equal(PerceptionKind.Quiet, EventPlaces.ForLetter(LetterUrgency.AnyLetter));
        Assert.Equal(PerceptionKind.Violence, EventPlaces.ForMessage("PawnDeath"));
        Assert.Equal(PerceptionKind.Quiet, EventPlaces.ForMessage("PositiveEvent"));
    }
}

public class EventFeedPlaceTests : LedgerTest
{
    private static EventEnvelope Letter(long tick, string label, EventPlace? place) =>
        new(tick, 8, new EventPayload.Letter("ThreatBig", label, null, null)) { Place = place };

    [Fact]
    public async Task Every_listener_hears_each_written_event_with_its_seq_and_place_and_a_disposed_one_stops()
    {
        await using var session = OpenSession(OpenFile());
        var feed = new EventFeed(() => session, () => true, new EventThrottle(_ => 1));
        var first = new List<(long, EventPlace?)>();
        var second = new List<long>();
        using var one = feed.Listen((seq, e) => first.Add((seq, e.Place)));
        var two = feed.Listen((seq, _) => second.Add(seq));
        using var broken = feed.Listen((_, _) => throw new InvalidOperationException("a listener's own failure"));

        var a = feed.Record(Letter(10, "Raid", new EventPlace(3, 4, 5)), "a");
        two.Dispose();
        var b = feed.Record(Letter(20, "Visitors", null), "b");

        Assert.Equal([(a, new EventPlace(3, 4, 5)), (b, null)], first);
        Assert.Equal([a], second);
    }

    [Fact]
    public async Task A_folded_letter_keeps_its_place_and_the_scopes_spawns_name_where_it_happened()
    {
        await using var session = OpenSession(OpenFile());
        var feed = new EventFeed(() => session, () => true);
        Assert.False(feed.Scoped);
        feed.Spawned(new EventPlace(1, 99, 99), pawn: true);

        feed.Enter(CaptureScope.Event);
        Assert.True(feed.Scoped);
        Assert.Null(feed.SpawnedPlace());
        _ = feed.Record(Letter(10, "Raid", new EventPlace(1, 2, 3)), "Raid");
        _ = feed.Record(Letter(10, "Second", new EventPlace(1, 7, 7)), "Second");
        feed.Spawned(new EventPlace(1, 50, 50), pawn: false);
        feed.Spawned(new EventPlace(1, 10, 10), pawn: true);
        feed.Spawned(new EventPlace(1, 12, 10), pawn: true);
        Assert.Equal(new EventPlace(1, 10, 10), feed.SpawnedPlace());
        var (letter, place) = feed.TakeFolded();
        Assert.Equal(("Raid", new EventPlace(1, 2, 3)), (letter?.Label, place));
        feed.Exit(CaptureScope.Event);

        Assert.Null(feed.SpawnedPlace());
        Assert.Equal((null, null), feed.TakeFolded());
    }

    [Fact]
    public void Perceived_means_someone_saw_or_heard_it_besides_those_it_happened_to()
    {
        var payload = new EventPayload.Death(new PawnRef(1, "Ana"), "colonist", null, null);
        Assert.False(new EventEnvelope(1, 9, payload, new EventPawn(1, PawnRole.Victim), new EventPawn(2, PawnRole.Doer)).Perceived);
        Assert.True(new EventEnvelope(1, 9, payload, new EventPawn(1, PawnRole.Victim), new EventPawn(3, PawnRole.Heard)).Perceived);
    }
}

public class RemarkAboutTests
{
    [Theory]
    [InlineData(false, true, false, false, false, false, false, PawnSide.Colonist)]
    [InlineData(true, true, false, false, false, false, false, PawnSide.ColonyAnimal)]
    [InlineData(false, false, true, false, false, true, true, PawnSide.Prisoner)]
    [InlineData(false, true, false, true, false, false, false, PawnSide.Slave)]
    [InlineData(false, false, false, false, true, false, true, PawnSide.Guest)]
    [InlineData(false, false, false, false, false, true, true, PawnSide.Enemy)]
    [InlineData(true, false, false, false, false, true, false, PawnSide.HostileAnimal)]
    [InlineData(false, false, false, false, false, false, true, PawnSide.Visitor)]
    [InlineData(false, false, false, false, false, false, false, PawnSide.Stranger)]
    [InlineData(true, false, false, false, false, false, false, PawnSide.WildAnimal)]
    public void A_pawn_s_side_comes_from_what_the_game_says_of_it(bool animal, bool colonys, bool prisoner, bool slave, bool guest, bool hostile, bool faction, PawnSide side) =>
        Assert.Equal(side, SideWords.Of(animal, colonys, prisoner, slave, guest, hostile, faction));

    [Fact]
    public void Every_side_has_a_frame_and_an_enemy_names_its_faction()
    {
        Assert.All(Enum.GetValues<PawnSide>(), side => Assert.StartsWith("RWAI_ConvSide", SideWords.Frame(side, faction: true).Key, StringComparison.Ordinal));
        Assert.Contains("{0}", SideWords.Frame(PawnSide.Enemy, faction: true).English, StringComparison.Ordinal);
        Assert.DoesNotContain("{0}", SideWords.Frame(PawnSide.Enemy, faction: false).English, StringComparison.Ordinal);
        Assert.Contains("{1}", SideWords.Frame(PawnSide.ColonyAnimal, faction: false).English, StringComparison.Ordinal);
    }

    [Fact]
    public void Deeds_are_what_the_doer_did_to_the_speakers_or_the_colony_lately()
    {
        var deeds = new RecentDeeds();
        deeds.Add(new Deed(EventKind.Downed, 9, 1, "Lester", true, 1_000));
        deeds.Add(new Deed(EventKind.Downed, 9, 2, "Watkins", true, 1_500));
        deeds.Add(new Deed(EventKind.CarriedOff, 9, 1, "Lester", true, 2_000));
        deeds.Add(new Deed(EventKind.Downed, 9, 50, "a raider", false, 2_100));
        deeds.Add(new Deed(EventKind.Downed, 8, 1, "Lester", true, 2_200));
        deeds.Add(new Deed(EventKind.Downed, 9, 9, "self", true, 2_300));

        Assert.Equal(["Lester", "Watkins", "Lester"], deeds.By(9, [3], 2_500).Select(d => d.VictimName));
        Assert.Equal(EventKind.CarriedOff, deeds.By(9, [3], 2_500)[0].Kind);
        // one who is not the colony's counts when it is a speaker
        Assert.Contains(deeds.By(9, [50], 2_500), d => d.Victim == 50);
        Assert.Empty(deeds.By(9, [3], 2_000 + RecentDeeds.DeedWindowTicks + 1));
        Assert.True(deeds.By(9, [50], 2_500).Count <= RecentDeeds.MaxDeeds);
    }
}
