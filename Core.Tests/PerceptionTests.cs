using AICore.Ledger;
using AICore.Perception;

namespace AICore.Tests;

public class EventPayloadTests
{
    public static TheoryData<EventPayload, EventKind, string> Cases => new()
    {
        { new EventPayload.Letter("ThreatBig", "Raid", "Pirates are coming.", "Bloody Pirates"), EventKind.Letter, "letter" },
        { new EventPayload.Message("PawnDeath", "Ana died."), EventKind.Message, "message" },
        { new EventPayload.Death(new PawnRef(7, "Ana"), "colonist", "Gunshot", new PawnRef(30, "Raider")), EventKind.Death, "death" },
        { new EventPayload.Downed(new PawnRef(7, "Ana"), "colonist", "Cut", null), EventKind.Downed, "downed" },
        { new EventPayload.MentalState(new PawnRef(7, "Ana"), "Berserk", "berserk", "mood", null), EventKind.MentalState, "mental_state" },
        { new EventPayload.Incident("RaidEnemy", "raid", "ThreatBig", "Bloody Pirates", 1200, "Raid: Bloody Pirates", "A group of pirates."), EventKind.Incident, "incident" },
        { new EventPayload.Tale("KilledColonist", "killed colonist", [new PawnRef(30, "Raider"), new PawnRef(7, "Ana")], ["KILLER", "VICTIM"]), EventKind.Tale, "tale" },
        { new EventPayload.Interaction("Insult", "insult", new PawnRef(7, "Ana"), new PawnRef(8, "Bo"), ["SocialFightStarted"]), EventKind.Interaction, "interaction" },
        { new EventPayload.Thought(new PawnRef(7, "Ana"), "ColonistDied", "Colonist died", -12, new PawnRef(9, "Cy")), EventKind.Thought, "thought" },
        { new EventPayload.CarriedOff(new PawnRef(7, "Ana"), "colonist", new PawnRef(30, "Raider"), "Bloody Pirates"), EventKind.CarriedOff, "carried_off" },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void Each_case_round_trips_under_its_kind_and_discriminator(EventPayload payload, EventKind kind, string discriminator)
    {
        Assert.Equal(kind, payload.Kind);
        var json = payload.ToJson();
        Assert.StartsWith($"{{\"kind\":\"{discriminator}\"", json, StringComparison.Ordinal);
        var back = EventPayload.FromJson(json);
        Assert.NotNull(back);
        Assert.Equal(payload.GetType(), back.GetType());
        Assert.Equal(json, back.ToJson());
    }

    [Fact]
    public void Payloads_are_compact_snake_case_and_omit_nulls()
    {
        var json = new EventPayload.Downed(new PawnRef(7, "Ana"), "colonist", null, null).ToJson();
        Assert.Equal("{\"kind\":\"downed\",\"pawn\":{\"id\":7,\"name\":\"Ana\"},\"pawn_kind\":\"colonist\"}", json);
    }

    [Fact]
    public void A_pawn_carries_its_gender_when_it_has_one()
    {
        var json = new EventPayload.Downed(new PawnRef(7, "Ana", "female"), "colonist", null, null).ToJson();
        Assert.Contains("\"pawn\":{\"id\":7,\"name\":\"Ana\",\"gender\":\"female\"}", json, StringComparison.Ordinal);
        Assert.Equal(new PawnRef(7, "Ana", "female"), ((EventPayload.Downed)EventPayload.FromJson(json)!).Pawn);
    }

    [Fact]
    public void Kind_numbers_are_stable()
    {
        Assert.Equal(
            [0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12],
            new[] { EventKind.Note, EventKind.ArtDescribed, EventKind.Letter, EventKind.Message, EventKind.Death, EventKind.Downed, EventKind.MentalState, EventKind.Incident, EventKind.Tale, EventKind.Interaction, EventKind.Thought, EventKind.Conversation, EventKind.CarriedOff }.Select(k => (int)k));
        Assert.Equal(4, (int)PawnRole.Heard);
    }
}

public class EventSeverityTests
{
    [Theory]
    [InlineData(PawnStanding.Colonist, true, false, true, false, 8)]
    [InlineData(PawnStanding.Colonist, false, false, true, false, 8)]
    [InlineData(PawnStanding.Ward, false, false, true, true, 5)]
    [InlineData(PawnStanding.Stranger, true, false, true, false, 5)]
    [InlineData(PawnStanding.Stranger, false, false, true, false, 0)]
    [InlineData(PawnStanding.Colonist, true, true, false, false, 0)]
    [InlineData(PawnStanding.Stranger, true, false, false, true, 0)]
    [InlineData(PawnStanding.HostileHumanlike, true, false, true, true, 0)]
    public void A_carry_off_is_a_colonist_ward_or_downed_ally_taken_by_someone_else(PawnStanding carried, bool downed, bool carrierOfColony, bool hostile, bool sameFaction, int severity)
    {
        Assert.Equal(severity, EventSeverity.CarriedOff(carried, downed, carrierOfColony, hostile, sameFaction));
        if (severity > 0) Assert.True(severity >= AICore.Conversations.RemarkRules.SeverityFloor);
        if (carried == PawnStanding.Colonist && severity > 0) Assert.True(AICore.Conversations.RemarkRules.Severe(EventKind.CarriedOff, severity));
    }

    [Fact]
    public void One_carry_off_per_victim_inside_its_window()
    {
        var throttle = new EventThrottle();
        Assert.True(throttle.Admit(EventKind.CarriedOff, "Human7", 100));
        Assert.False(throttle.Admit(EventKind.CarriedOff, "Human7", 100 + EventThrottle.DefaultWindow(EventKind.CarriedOff) - 1));
        Assert.True(throttle.Admit(EventKind.CarriedOff, "Human8", 101));
        Assert.Equal("harm", AICore.Conversations.RemarkRules.Bucket(EventKind.CarriedOff));
    }

    [Theory]
    [InlineData("ThreatBig", LetterUrgency.MajorThreat, 8)]
    [InlineData("Death", LetterUrgency.AnyLetter, 8)]
    [InlineData("NeutralEvent", LetterUrgency.AnyLetter, 3)]
    [InlineData("GameEnded", LetterUrgency.Never, 10)]
    [InlineData("ModdedDisaster", LetterUrgency.MajorThreat, 8)]
    [InlineData("ModdedWarning", LetterUrgency.AnyThreat, 6)]
    [InlineData("ModdedNews", LetterUrgency.AnyLetter, EventSeverity.LetterDefault)]
    [InlineData(null, LetterUrgency.AnyLetter, EventSeverity.DialogDefault)]
    public void Letters_rank_by_def_then_by_the_games_pause_urgency(string? def, LetterUrgency urgency, int expected) =>
        Assert.Equal(expected, EventSeverity.Letter(def, urgency));

    [Theory]
    [InlineData("ThreatBig", 5)]
    [InlineData("PawnDeath", 5)]
    [InlineData("ThreatSmall", 4)]
    [InlineData("TaskCompletion", 1)]
    [InlineData("RejectInput", 0)]
    [InlineData("CautionInput", 0)]
    [InlineData("SilentInput", 0)]
    [InlineData("SomethingModded", EventSeverity.MessageDefault)]
    public void Messages_drop_input_feedback(string def, int expected) => Assert.Equal(expected, EventSeverity.Message(def));

    [Theory]
    [InlineData("ThreatBig", 8)]
    [InlineData("ThreatSmall", 6)]
    [InlineData("OrbitalVisitor", 2)]
    [InlineData("Unknown", EventSeverity.IncidentDefault)]
    [InlineData(null, EventSeverity.IncidentDefault)]
    public void Incidents_rank_by_category(string? category, int expected) => Assert.Equal(expected, EventSeverity.Incident(category));

    [Fact]
    public void Interactions_outside_the_allow_list_without_facts_are_not_recorded()
    {
        Assert.Equal(0, EventSeverity.Interaction("Chitchat"));
        Assert.Equal(0, EventSeverity.Interaction("AnimalChat"));
        Assert.Equal(0, EventSeverity.Interaction("Chitchat", ["SocialFightStarted"]));
        Assert.Equal(5, EventSeverity.Interaction("Insult"));
        Assert.Equal(8, EventSeverity.Interaction("MarriageProposal"));
    }

    [Fact]
    public void An_interactions_outcome_raises_it()
    {
        Assert.Equal(6, EventSeverity.Interaction("Insult", ["SocialFightStarted"]));
        Assert.Equal(7, EventSeverity.Interaction("RomanceAttempt", ["RomanceAttemptAccepted"]));
        Assert.Equal(6, EventSeverity.Interaction("RomanceAttempt", ["RomanceAttemptRejected"]));
        Assert.Equal(6, EventSeverity.Interaction("RecruitAttempt", ["RecruitAttemptAccepted"]));
        Assert.Equal(8, EventSeverity.Interaction("MarriageProposal", ["MarriageProposalRejected"]));
    }

    // Vanilla's own defs as InteractionFactsReader reads them (Interactions_Social.xml and the thoughts they make).
    [Theory]
    [InlineData(15f, 0f, 0f, true, 3)] // DeepTalk
    [InlineData(15f, 5f, 0f, true, 3)] // KindWords, with KindWordsMood
    [InlineData(5f, 0f, 0.005f, true, 4)] // Slight
    [InlineData(15f, 5f, 0.04f, true, 4)] // Insult, with InsultedMood
    [InlineData(0.66f, 0f, 0f, true, 0)] // Chitchat
    [InlineData(2f, 0f, 0f, false, 0)] // BuildRapport
    [InlineData(0f, 0f, 0f, false, 0)] // a lesson, a speech, a nuzzle
    public void The_default_rule_lands_vanillas_defs_near_the_list(float opinion, float mood, float fight, bool chatLoop, int expected) =>
        Assert.Equal(expected, EventSeverity.InteractionDefault(new InteractionFacts(opinion, mood, fight, chatLoop)));

    [Theory]
    [InlineData(4f, 0f, 2)]
    [InlineData(8f, 0f, 3)]
    [InlineData(30f, 0f, 6)]
    [InlineData(-30f, 0f, 6)]
    [InlineData(0f, 2f, 2)]
    [InlineData(0f, -4f, 3)]
    [InlineData(0f, 8f, 4)]
    [InlineData(3f, 15f, 6)]
    [InlineData(100f, 100f, 6)]
    public void A_mods_interaction_scores_by_its_strongest_effect(float opinion, float mood, int expected) =>
        Assert.Equal(expected, EventSeverity.InteractionDefault(new InteractionFacts(opinion, mood, 0f, ChatLoop: false)));

    [Fact]
    public void A_fight_chance_makes_an_interaction_worth_recording()
    {
        Assert.Equal(4, EventSeverity.InteractionDefault(new InteractionFacts(0f, 0f, 0.01f, ChatLoop: true)));
        Assert.Equal(5, EventSeverity.InteractionDefault(new InteractionFacts(15f, 0f, 0.01f, ChatLoop: false)));
        Assert.Equal(EventSeverity.InteractionDefaultMax, EventSeverity.InteractionDefault(new InteractionFacts(30f, 0f, 0.5f, ChatLoop: false)));
    }

    [Fact]
    public void An_unlisted_interaction_takes_the_default_and_its_outcome()
    {
        var facts = new InteractionFacts(15f, 0f, 0.02f, ChatLoop: false);
        Assert.Equal(5, EventSeverity.Interaction("Mod_Taunt", facts: facts));
        Assert.Equal(6, EventSeverity.Interaction("Mod_Taunt", ["SocialFightStarted"], facts));
        Assert.Equal(0, EventSeverity.Interaction("Mod_Wave", facts: new InteractionFacts(1f, 0f, 0f, ChatLoop: true)));
    }

    [Fact]
    public void The_list_wins_over_the_default_and_a_declared_severity_wins_over_both()
    {
        var weak = new InteractionFacts(0f, 0f, 0f, ChatLoop: true);
        Assert.Equal(8, EventSeverity.Interaction("MarriageProposal", facts: weak));
        Assert.Equal(2, EventSeverity.Interaction("MarriageProposal", facts: weak with { Declared = 2 }));
        Assert.Equal(0, EventSeverity.Interaction("Insult", facts: weak with { Declared = 0 }));
        Assert.Equal(9, EventSeverity.Interaction("Mod_Oath", facts: weak with { Declared = 9 }));
        Assert.Equal(EventSeverity.Max, EventSeverity.Interaction("Mod_Oath", facts: weak with { Declared = 40 }));
    }

    [Theory]
    [InlineData(PawnStanding.Colonist, false, 9)]
    [InlineData(PawnStanding.Ward, false, 6)]
    [InlineData(PawnStanding.ColonyAnimal, false, 6)]
    [InlineData(PawnStanding.Stranger, false, 5)]
    [InlineData(PawnStanding.HostileHumanlike, true, 4)]
    [InlineData(PawnStanding.HostileOther, true, 2)]
    [InlineData(PawnStanding.WildAnimal, true, 2)]
    [InlineData(PawnStanding.WildAnimal, false, 0)]
    public void Deaths_rank_by_who_died(PawnStanding pawn, bool byColony, int expected) => Assert.Equal(expected, EventSeverity.Death(pawn, byColony));

    [Theory]
    [InlineData(PawnStanding.Colonist, 6)]
    [InlineData(PawnStanding.HostileHumanlike, 3)]
    [InlineData(PawnStanding.WildAnimal, 0)]
    public void Downs_rank_by_who_went_down(PawnStanding pawn, int expected) => Assert.Equal(expected, EventSeverity.Downed(pawn));

    [Theory]
    [InlineData("Berserk", BreakIntensity.Extreme, true, PawnStanding.Colonist, 8)]
    [InlineData("GiveUpExit", BreakIntensity.Extreme, false, PawnStanding.Colonist, 7)]
    [InlineData("Binging_DrugMajor", BreakIntensity.Major, false, PawnStanding.Colonist, 5)]
    [InlineData("Wander_Sad", BreakIntensity.Minor, false, PawnStanding.Colonist, 3)]
    [InlineData("SocialFighting", BreakIntensity.None, true, PawnStanding.Colonist, 6)]
    [InlineData("Manhunter", BreakIntensity.None, true, PawnStanding.WildAnimal, 4)]
    [InlineData("Wander_Sad", BreakIntensity.Minor, false, PawnStanding.Stranger, 1)]
    public void Mental_states_rank_by_break_intensity_aggression_and_standing(string def, BreakIntensity intensity, bool aggro, PawnStanding pawn, int expected) =>
        Assert.Equal(expected, EventSeverity.MentalState(def, intensity, aggro, pawn));

    [Theory]
    [InlineData("Raid", 0f, 0)]
    [InlineData("AttendedParty", 1f, 0)]
    [InlineData("Hunted", 0.2f, 0)]
    [InlineData("BuriedCorpse", 2f, 3)]
    [InlineData("Downed", 4f, 4)]
    [InlineData("BondedWithAnimal", 6f, 5)]
    [InlineData("SocialFight", 10f, EventSeverity.TaleMax)]
    [InlineData("DeathPall", 50f, EventSeverity.TaleMax)]
    [InlineData("ToxicityRevealed", 4f, 2)]
    [InlineData("IllnessRevealed", 4f, 2)]
    public void Tales_spread_the_games_interest_up_to_a_cap(string def, float interest, int expected) => Assert.Equal(expected, EventSeverity.Tale(def, interest));

    [Theory]
    [InlineData("AteRottenFood", -7.9f, 0)]
    [InlineData("AteRottenFood", 5f, 0)]
    [InlineData("WitnessedDeathBloodlust", 8f, 4)]
    [InlineData("MyFatherDied", -8f, 4)]
    [InlineData("AteHumanlikeMeatAsIngredient", -15f, 5)]
    [InlineData("MySonDied", -20f, 6)]
    [InlineData("MyOrganHarvested", -30f, 8)]
    [InlineData("Catharsis", 40f, 10)]
    [InlineData("GotMarried", 80f, 10)]
    [InlineData("SleptInBedroom", 8f, 0)]
    [InlineData("AteInImpressiveDiningRoom", 8f, 0)]
    [InlineData("AteLavishMeal", 12f, 0)]
    [InlineData("GotSomeLovin", 8f, 0)]
    public void Thoughts_below_the_mood_threshold_or_routine_are_not_events(string def, float mood, int expected) => Assert.Equal(expected, EventSeverity.Thought(def, mood));
}

public class EventThrottleTests
{
    [Fact]
    public void A_repeat_inside_the_window_is_dropped_and_does_not_extend_it()
    {
        var throttle = new EventThrottle(_ => 100);
        Assert.True(throttle.Admit(EventKind.Message, "raid", 1000));
        Assert.False(throttle.Admit(EventKind.Message, "raid", 1050));
        Assert.False(throttle.Admit(EventKind.Message, "raid", 1099));
        Assert.True(throttle.Admit(EventKind.Message, "raid", 1100));
    }

    [Fact]
    public void Kinds_and_subjects_are_throttled_apart()
    {
        var throttle = new EventThrottle(_ => 100);
        Assert.True(throttle.Admit(EventKind.Message, "raid", 0));
        Assert.True(throttle.Admit(EventKind.Letter, "raid", 0));
        Assert.True(throttle.Admit(EventKind.Message, "fire", 0));
        Assert.False(throttle.Admit(EventKind.Message, "raid", 1));
    }

    [Fact]
    public void A_clock_that_went_back_admits_and_clear_forgets()
    {
        var throttle = new EventThrottle(_ => 100);
        Assert.True(throttle.Admit(EventKind.Thought, "x", 5000));
        Assert.True(throttle.Admit(EventKind.Thought, "x", 10));
        Assert.False(throttle.Admit(EventKind.Thought, "x", 20));
        throttle.Clear();
        Assert.True(throttle.Admit(EventKind.Thought, "x", 20));
    }

    [Fact]
    public void Expired_subjects_are_pruned_past_the_bound()
    {
        var throttle = new EventThrottle(_ => 10);
        for (var i = 0; i <= EventThrottle.PruneAbove; i++)
            Assert.True(throttle.Admit(EventKind.Tale, "t" + i, i));
        Assert.True(throttle.Count < EventThrottle.PruneAbove);
        Assert.False(throttle.Admit(EventKind.Tale, "t" + EventThrottle.PruneAbove, EventThrottle.PruneAbove + 1));
    }

    [Fact]
    public void A_window_of_the_callers_choosing_overrides_the_kinds_and_survives_pruning()
    {
        const string alert = "Critical alert: Major break risk";
        var throttle = new EventThrottle(_ => 10);
        Assert.True(throttle.Admit(EventKind.Message, alert, 0, EventThrottle.CriticalAlertWindow));
        Assert.False(throttle.Admit(EventKind.Message, alert, 6_500, EventThrottle.CriticalAlertWindow));
        Assert.True(throttle.Admit(EventKind.Message, "other", 100, 50));
        Assert.False(throttle.Admit(EventKind.Message, "other", 140, 50));
        Assert.True(throttle.Admit(EventKind.Message, "other", 150, 50));
        for (var i = 0; i <= EventThrottle.PruneAbove; i++)
            _ = throttle.Admit(EventKind.Tale, "t" + i, 200 + i);
        Assert.True(throttle.Count < EventThrottle.PruneAbove);
        Assert.False(throttle.Admit(EventKind.Message, alert, EventThrottle.CriticalAlertWindow - 1, EventThrottle.CriticalAlertWindow));
        Assert.True(throttle.Admit(EventKind.Message, alert, EventThrottle.CriticalAlertWindow, EventThrottle.CriticalAlertWindow));
    }

    [Fact]
    public void Default_windows_cover_every_hooked_kind()
    {
        foreach (var kind in Enum.GetValues<EventKind>().Where(k => k is not (EventKind.Note or EventKind.ArtDescribed)))
            Assert.True(EventThrottle.DefaultWindow(kind) > 0, kind.ToString());
    }
}

public class EventFeedTests : LedgerTest
{
    private static EventEnvelope Thought(long tick, int severity, int pawn) =>
        new(tick, severity, new EventPayload.Thought(new PawnRef(pawn, "P"), "Def", "label", -10, null), new EventPawn(pawn, PawnRole.Subject));

    [Fact]
    public async Task Records_admitted_events_and_skips_zero_severity_disabled_and_repeats()
    {
        await using var session = OpenSession(OpenFile());
        var enabled = true;
        var feed = new EventFeed(() => session, () => enabled, new EventThrottle(_ => 100));

        var first = feed.Record(Thought(10, 4, 7), "a");
        Assert.True(first > 0);
        Assert.Equal(0, feed.Record(Thought(20, 4, 7), "a"));
        Assert.Equal(0, feed.Record(Thought(20, 0, 7), "b"));
        enabled = false;
        Assert.Equal(0, feed.Record(Thought(20, 4, 7), "c"));
        enabled = true;
        var second = feed.Record(Thought(200, 5, 7), "a");
        Assert.True(second > first);
        Assert.Equal((2, 1), (feed.Recorded, feed.Throttled));

        await session.FlushAsync();
        var stored = session.Query.EventsForPawn(7, 0);
        Assert.Equal([second, first], stored.Select(e => e.Seq));
        Assert.Equal([5, 4], stored.Select(e => e.Severity));
        Assert.IsType<EventPayload.Thought>(stored[0].DecodePayload());
    }

    [Fact]
    public async Task Without_a_session_nothing_is_recorded_and_a_new_session_starts_the_throttle_over()
    {
        await using var one = OpenSession(OpenFile("one"));
        await using var two = OpenSession(OpenFile("two"));
        LedgerSession? current = null;
        var feed = new EventFeed(() => current, () => true, new EventThrottle(_ => 1000));

        Assert.Equal(0, feed.Record(Thought(10, 4, 7), "a"));
        current = one;
        Assert.True(feed.Record(Thought(10, 4, 7), "a") > 0);
        Assert.Equal(0, feed.Record(Thought(11, 4, 7), "a"));
        current = two;
        Assert.True(feed.Record(Thought(11, 4, 7), "a") > 0);
    }
}

public class EventFeedScopeTests : LedgerTest
{
    private static EventEnvelope Letter(long tick, string label) => new(tick, 8, new EventPayload.Letter("ThreatBig", label, "text of " + label, null));

    private static EventEnvelope Message(long tick, string text) => new(tick, 5, new EventPayload.Message("ThreatBig", text));

    private static EventEnvelope Death(long tick, int pawn) =>
        new(tick, 9, new EventPayload.Death(new PawnRef(pawn, "P"), "colonist", null, null), new EventPawn(pawn, PawnRole.Victim));

    [Fact]
    public async Task Letters_messages_and_tales_inside_an_event_scope_fold_into_the_hooks_event()
    {
        await using var session = OpenSession(OpenFile());
        var feed = new EventFeed(() => session, () => true, new EventThrottle(_ => 1));

        feed.Enter(CaptureScope.Event);
        Assert.Equal(0, feed.Record(Letter(10, "Death: Ana"), "Death: Ana"));
        Assert.Equal(0, feed.Record(Letter(10, "Funeral opportunity"), "Funeral opportunity"));
        Assert.Equal(0, feed.Record(Message(10, "Ana died."), "Ana died."));
        var death = feed.Record(Death(10, 7), "Human7");
        Assert.True(death > 0);
        Assert.Equal("Death: Ana", feed.TakeFolded().Letter?.Label);
        Assert.Null(feed.TakeFolded().Letter);
        feed.Exit(CaptureScope.Event);

        Assert.True(feed.Record(Letter(20, "Raid"), "Raid") > 0);
        Assert.Equal((2, 3), (feed.Recorded, feed.Folded));
    }

    [Fact]
    public async Task Scopes_nest_and_the_folded_letter_ends_with_the_outermost()
    {
        await using var session = OpenSession(OpenFile());
        var feed = new EventFeed(() => session, () => true);
        feed.Enter(CaptureScope.Event);
        feed.Enter(CaptureScope.Event);
        _ = feed.Record(Letter(10, "inner"), "inner");
        feed.Exit(CaptureScope.Event);
        Assert.Equal(0, feed.Record(Message(10, "still inside"), "still inside"));
        feed.Exit(CaptureScope.Event);
        Assert.Null(feed.TakeFolded().Letter);
        feed.Exit(CaptureScope.Event);
        Assert.True(feed.Record(Message(11, "outside"), "outside") > 0);
    }

    [Fact]
    public async Task A_critical_alerts_message_is_written_at_the_alert_severity()
    {
        await using var session = OpenSession(OpenFile());
        var feed = new EventFeed(() => session, () => true);
        feed.Enter(CaptureScope.CriticalAlert);
        var seq = feed.Record(Message(10, "Critical alert: Colonist needs rescue"), "rescue");
        var letter = feed.Record(Letter(10, "Raid"), "Raid");
        feed.Exit(CaptureScope.CriticalAlert);
        await session.FlushAsync();

        var stored = session.Query.EventsBySeq([seq, letter]);
        Assert.Equal([EventSeverity.CriticalAlertMessage, 8], stored.Select(e => e.Severity));
    }

    [Fact]
    public async Task A_critical_alert_that_re_arms_is_one_row_a_day()
    {
        await using var session = OpenSession(OpenFile());
        var feed = new EventFeed(() => session, () => true);
        long Alert(long tick)
        {
            feed.Enter(CaptureScope.CriticalAlert);
            var seq = feed.Record(Message(tick, "Critical alert: Major break risk"), "Critical alert: Major break risk");
            feed.Exit(CaptureScope.CriticalAlert);
            return seq;
        }

        Assert.True(Alert(1_000) > 0);
        Assert.Equal(0, Alert(1_000 + 6_500));
        Assert.Equal(0, Alert(1_000 + 42_000));
        Assert.True(Alert(1_000 + EventThrottle.CriticalAlertWindow) > 0);
        // the same text outside an alert scope is an ordinary message under the message window
        Assert.Equal(0, feed.Record(Message(1_000 + EventThrottle.CriticalAlertWindow + 100, "Critical alert: Major break risk"), "Critical alert: Major break risk"));
        Assert.True(feed.Record(Message(1_000 + EventThrottle.CriticalAlertWindow + 600, "Critical alert: Major break risk"), "Critical alert: Major break risk") > 0);
        Assert.Equal((3, 3), (feed.Recorded, feed.Throttled));
    }
}
