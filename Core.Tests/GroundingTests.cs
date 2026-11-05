using AICore.Ledger;

namespace AICore.Tests;

public class GroundingDescribeTests
{
    private static readonly PawnRef Ana = new(7, "Ana");
    private static readonly PawnRef Bo = new(8, "Bo");

    [Fact]
    public void A_tick_is_the_colony_s_day_and_hour()
    {
        Assert.Equal("day 1, 00h", Grounding.DescribeTick(0));
        Assert.Equal("day 4, 14h", Grounding.DescribeTick(60_000 * 3 + 2_500 * 14 + 7));
    }

    [Fact]
    public void Every_kind_and_class_has_its_word()
    {
        Assert.Equal("art described", Grounding.DescribeKind(EventKind.ArtDescribed));
        Assert.Equal("carried off", Grounding.DescribeKind(EventKind.CarriedOff));
        Assert.Equal("99", Grounding.DescribeKind((EventKind)99));
        Assert.Equal(["fleeting", "ordinary", "lasting", "permanent"], Enum.GetValues<MemoryDecay>().Select(Grounding.DescribeDecay));
    }

    [Fact]
    public void Every_perception_kind_describes_itself()
    {
        Assert.Equal("Ana died.", Grounding.DescribePayload(new EventPayload.Message("PawnDeath", "Ana died.")));
        Assert.Equal("Ana (colonist) was downed by cut at the hands of Bo", Grounding.DescribePayload(new EventPayload.Downed(Ana, "colonist", "cut", Bo)));
        Assert.Equal("Ana went into social fight against Bo", Grounding.DescribePayload(new EventPayload.MentalState(Ana, "SocialFighting", "social fight", null, Bo)));
        Assert.Equal("Ana (colonist) died of blood loss, killed by Bo", Grounding.DescribePayload(new EventPayload.Death(Ana, "colonist", "blood loss", Bo)));
        Assert.Equal("Ana (colonist) died", Grounding.DescribePayload(new EventPayload.Death(Ana, "colonist", null, null)));
        Assert.Equal("Ana (colonist) died, killed by Bo", Grounding.DescribePayload(new EventPayload.Death(Ana, "colonist", null, Bo)));
        Assert.Equal("Ana: insult with Bo (a social fight started)", Grounding.DescribePayload(new EventPayload.Interaction("Insult", "insult", Ana, Bo, ["SocialFightStarted", "Unheard"])));
        Assert.Equal("Ana felt: insulted (-5 mood) about Bo", Grounding.DescribePayload(new EventPayload.Thought(Ana, "Insulted", "insulted", -5, Bo)));
        Assert.Equal("Ana felt: Colonist died (-12 mood)", Grounding.DescribePayload(new EventPayload.Thought(Ana, "ColonistDied", "Colonist died", -12, null)));
        Assert.Equal("Ana felt: fed (+3 mood)", Grounding.DescribePayload(new EventPayload.Thought(Ana, "Ate", "fed", 3, null)));
        Assert.Equal("raid by Pirates, 1200 points", Grounding.DescribePayload(new EventPayload.Incident("RaidEnemy", "raid", "ThreatBig", "Pirates", 1200, null, null)));
        Assert.Equal("flu: Ana caught the flu.", Grounding.DescribePayload(new EventPayload.Incident("Disease_Flu", "flu", "DiseaseHuman", null, -1, null, "Ana caught the flu.")));
        Assert.Equal("eclipse", Grounding.DescribePayload(new EventPayload.Incident("X", "eclipse", "Misc", null, -1, null, null)));
        Assert.Equal("raid by Pirates", Grounding.DescribePayload(new EventPayload.Incident("X", "raid", "T", "Pirates", -1, null, null)));
        Assert.Equal("raid, 300 points", Grounding.DescribePayload(new EventPayload.Incident("X", "raid", "T", null, 300, null, null)));
        Assert.Equal("Ana (colonist) was carried off by Bo of Pirates", Grounding.DescribePayload(new EventPayload.CarriedOff(Ana, "colonist", Bo, "Pirates")));
        Assert.Equal("Ana (colonist) was carried off by Bo", Grounding.DescribePayload(new EventPayload.CarriedOff(Ana, "colonist", Bo, null)));
        Assert.Equal("Raid: Pirates are coming.", Grounding.DescribePayload(new EventPayload.Letter("ThreatBig", "Raid", "Pirates are coming.", "Pirates")));
        Assert.Equal("Raid", Grounding.DescribePayload(new EventPayload.Letter("X", "Raid", "Raid", null)));
        Assert.Equal("described the art \"Weight of Dawn\"", Grounding.DescribePayload(new EventPayload.ArtDescribed("S1", "Weight of Dawn")));
        Assert.Equal("hi", Grounding.DescribePayload(new EventPayload.Note("hi")));
    }

    [Fact]
    public void A_tale_names_its_pawns_by_their_symbols()
    {
        // a symbol the prompt has no role word for leaves the name bare
        Assert.Equal("downed: Ana", Grounding.DescribePayload(new EventPayload.Tale("Downed", "downed", [Ana], ["DOWNED"])));
        Assert.Equal("killed: killer Bo, victim Ana", Grounding.DescribePayload(new EventPayload.Tale("KilledColonist", "killed", [Bo, Ana], ["KILLER", "VICTIM"])));
        Assert.Equal("party", Grounding.DescribePayload(new EventPayload.Tale("X", "party", [], null)));
    }

    [Fact]
    public void A_stored_event_this_build_cannot_read_stays_as_its_json()
    {
        var unknownKind = new StoredEvent(1, "T", 0, (EventKind)99, 1, EventPayload.Format, """{"kind":"duel","winner":3}""");
        Assert.Equal("""{"kind":"duel","winner":3}""", Grounding.DescribePayload(unknownKind));
        var newerFormat = new StoredEvent(1, "T", 0, EventKind.Note, 1, EventPayload.Format + 1, """{"kind":"note","text":"hi"}""");
        Assert.Equal("""{"kind":"note","text":"hi"}""", Grounding.DescribePayload(newerFormat));
        Assert.Equal("hi", Grounding.DescribePayload(new StoredEvent(1, "T", 0, EventKind.Note, 1, EventPayload.Format, """{"kind":"note","text":"hi"}""")));
    }

    [Fact]
    public void An_event_line_carries_the_time_the_kind_the_role_and_the_score()
    {
        var letter = new EventPayload.Letter("ThreatBig", "Raid", "Pirates are coming.", "Pirates");
        var stored = new StoredEvent(5, "T", 60_000 * 3 + 2_500 * 14 + 7, EventKind.Letter, 3, EventPayload.Format, letter.ToJson()) { Pawns = [new EventPawn(7, PawnRole.Witness)] };
        var scored = new SalienceRow(9, "T", 7, 5, 6, MemoryDecay.Ordinary, "scary");
        Assert.Equal("- day 4, 14h: letter: Raid: Pirates are coming. (as witness, salience 6)", Grounding.DescribeEvent(stored, 7, scored));
        Assert.Equal("- day 4, 14h: letter: Raid: Pirates are coming. (as witness)", Grounding.DescribeEvent(stored, 7));
        Assert.Equal("- day 4, 14h: letter: Raid: Pirates are coming. (salience 6)", Grounding.DescribeEvent(stored, null, scored));
        Assert.Equal("- day 4, 14h: letter: Raid: Pirates are coming.", Grounding.DescribeEvent(stored));
        Assert.Equal("- day 4, 14h: letter: Raid: Pirates are coming.", Grounding.DescribeEvent(stored, 8));

        var names = new Dictionary<string, string>(StringComparer.Ordinal) { ["pawn:8"] = "Boris" };
        var lasting = new PawnMemory(stored, new SalienceRow(9, "T", 7, 5, 6, MemoryDecay.Lasting, "⟦pawn:8|Bo⟧ warned her"), 1.0);
        Assert.Equal("- day 4, 14h: letter: Raid: Pirates are coming. (salience 6, lasting: Boris warned her)", Grounding.DescribeMemory(lasting, names));
        Assert.Equal("- day 4, 14h: letter: Raid: Pirates are coming. (salience 6, lasting: Bo warned her)", Grounding.DescribeMemory(lasting));
        Assert.Equal("- day 4, 14h: letter: Raid: Pirates are coming. (salience 6, fleeting)", Grounding.DescribeMemory(new PawnMemory(stored, new SalienceRow(9, "T", 7, 5, 6, MemoryDecay.Fleeting, null), 1.0)));
    }

    [Fact]
    public void A_stored_part_reads_as_a_prompt_line_with_its_names_rendered()
    {
        var names = new Dictionary<string, string>(StringComparer.Ordinal) { ["colony"] = "The Kinship" };
        Assert.Equal("Memory: Ana misses The Kinship.", Grounding.DescribeState("memory", """{"text":"⟦pawn:7|Ana⟧ misses ⟦colony|New Tribe⟧.","consolidated_through_seq":0}""", names));
        Assert.Equal("Memory: Ana misses New Tribe.", Grounding.DescribeState("memory", """{"text":"⟦pawn:7|Ana⟧ misses ⟦colony|New Tribe⟧.","consolidated_through_seq":0}"""));
        Assert.Equal("Origin: Ana grew up. She hunted.", Grounding.DescribeState("origin", """{"childhood":"Ana grew up.","adulthood":"She hunted."}"""));
        Assert.Equal("Origin: Ana grew up. She hunted.", Grounding.DescribeState("origin", """{"text":"Ana grew up. She hunted.","childhood":"x"}"""));
        var persona = """{"temperament":"calm","speech":"terse","outlook":"wary","wants":[{"text":"a dog","open":"open"},{"text":"quiet"}],"fears":[{"text":"fire"}],"habit":{"text":"hums"},"secret":"stole","language":"English"}""";
        Assert.Equal("Persona: calm, terse, wary; wants a dog and quiet; fears fire; habit when able: hums", Grounding.DescribeState("persona", persona));
        Assert.Equal("Persona: calm, -, -; wants a dog; fears -; habit when able: hums", Grounding.DescribeState("persona", """{"temperament":"calm","wants":"a dog","fears":"","habit":"hums"}"""));
        Assert.Null(Grounding.DescribeState("persona", "{}"));
        Assert.Equal("Saga: day 1, 00h: Ana came. day 3, 02h: Ana fought.", Grounding.DescribeState("saga", """{"entries":[{"tick":0,"text":"Ana came."},{"tick":125000,"text":"Ana fought."},{"text":"no tick"}]}"""));
        Assert.Equal("The player's notes: likes dogs", Grounding.DescribeState("profile", """{"text":"  likes   dogs "}"""));
        Assert.Null(Grounding.DescribeState("encounter", """{"text":"x"}"""));
        Assert.Null(Grounding.DescribeState("memory", """{"text":""}"""));
        Assert.Null(Grounding.DescribeState("memory", "not json"));
        Assert.Equal("calm, -, -; wants a dog; fears -; habit when able: -", Grounding.DescribePersona(new Dictionary<string, string>(StringComparer.Ordinal) { ["temperament"] = "calm", ["wants"] = "a dog" }));
    }
}

public class GroundingConversationTests
{
    private const int Pawn = SampleHistory.Pawn;
    private const int OtherPawn = SampleHistory.OtherPawn;
    private static readonly PawnRef Ada = new(Pawn, "Ada", "female");
    private static readonly PawnRef Bo = new(OtherPawn, "Bo", "male");
    private static readonly PawnRef Cy = new(30, "Cy");

    private static EventPayload.Conversation Talk(IReadOnlyList<ConversationLine>? lines = null, string? def = "Insult", string trigger = "interaction",
        string escalation = "social_fight", string? ending = null, IReadOnlyList<PawnRef>? speakers = null) =>
        new(trigger, def, 812, 4400, Ada, speakers ?? [Ada, Bo], null, "Evening. The dining room of New Tribe.",
            lines ?? [new(0, "You eat like a pig, ⟦pawn:9|Bo⟧."), new(1, "Say that again!"), new(0, "Pig."), new(1, "Enough.")],
            [new ConversationSide(1, 0, "insulted", -12)], escalation, Ending: ending);

    [Fact]
    public void A_conversation_reads_from_each_pawn_s_view()
    {
        var payload = Talk();
        var names = new Dictionary<string, string>(StringComparer.Ordinal) { ["pawn:9"] = "Boris" };
        // Bo's first line and the line addressed to it
        Assert.Equal(
            "Ada and Bo talked (insult), Evening. The dining room of New Tribe; it came to blows: Ada: \"You eat like a pig, Boris.\" Bo: \"Say that again!\"",
            Grounding.DescribePayload(payload, OtherPawn, names));
        // Ada spoke first: her line and the answer to it
        Assert.EndsWith("Ada: \"You eat like a pig, Bo.\" Bo: \"Say that again!\"", Grounding.DescribePayload(payload, Pawn), StringComparison.Ordinal);
        // a listener overheard the first two lines
        Assert.StartsWith("overheard Ada and Bo (insult)", Grounding.DescribePayload(payload, Cy.Id), StringComparison.Ordinal);
        // a def this build does not know: the def as the game named it
        Assert.StartsWith("Ada and Bo talked (Gossip), Evening.", Grounding.DescribePayload(Talk(def: "Gossip"), Pawn), StringComparison.Ordinal);
        Assert.DoesNotContain("romance", Grounding.DescribePayload(Talk(escalation: "none"), Pawn), StringComparison.Ordinal);
    }

    [Fact]
    public void A_thought_is_known_only_to_the_one_who_thought_it()
    {
        var payload = Talk([new(0, "You eat like a pig."), new(1, "She never stops.", true), new(1, "Enough.")]);
        // Bo knows his own thought, told as one; Ada and a listener hear only what was said
        Assert.EndsWith("Ada: \"You eat like a pig.\" Bo thought: *She never stops.*", Grounding.DescribePayload(payload, OtherPawn), StringComparison.Ordinal);
        Assert.EndsWith("Ada: \"You eat like a pig.\" Bo: \"Enough.\"", Grounding.DescribePayload(payload, Pawn), StringComparison.Ordinal);
        Assert.DoesNotContain("never stops", Grounding.DescribePayload(payload, Cy.Id), StringComparison.Ordinal);
    }

    [Fact]
    public void A_conversation_tells_the_ending_the_game_decided()
    {
        var line = Grounding.DescribePayload(Talk(def: "RomanceAttempt", escalation: "none", ending: "romance_rebuffed"), Pawn);
        Assert.StartsWith("Ada and Bo talked (romance attempt), Evening. The dining room of New Tribe (the romance was rejected):", line, StringComparison.Ordinal);
        var @void = Grounding.DescribePayload(Talk(def: "RomanceAttempt", escalation: "none", ending: "void"), Pawn);
        Assert.DoesNotContain("rejected", @void, StringComparison.Ordinal);
        Assert.Contains("(romance attempt)", @void, StringComparison.Ordinal);
    }

    [Fact]
    public void A_break_line_reads_as_said_aloud_alone()
    {
        var payload = Talk([new(0, "Leave me be.")], def: null, trigger: "mental_break", escalation: "none", speakers: [Ada]);
        Assert.StartsWith("Ada spoke aloud (words during a mental break), Evening.", Grounding.DescribePayload(payload, Pawn), StringComparison.Ordinal);
        Assert.StartsWith("overheard Ada (words during a mental break)", Grounding.DescribePayload(payload, Cy.Id), StringComparison.Ordinal);
    }

    [Fact]
    public void A_talk_about_someone_names_them()
    {
        var about = Talk(escalation: "none") with { About = Cy, Def = null, Trigger = "event_remark", Place = "" };
        Assert.StartsWith("Ada and Bo talked (event_remark) about Cy:", Grounding.DescribePayload(about, Pawn), StringComparison.Ordinal);
        Assert.StartsWith("overheard Ada and Bo (event_remark) about Cy:", Grounding.DescribePayload(about, Cy.Id), StringComparison.Ordinal);
    }

    [Fact]
    public void The_quoted_lines_stay_within_their_budget()
    {
        var payload = Talk([new(0, new string('a', 200) + "."), new(1, new string('b', 200) + ".")]);
        var line = Grounding.DescribePayload(payload, Pawn);
        var quoted = line[line.IndexOf("Ada: \"", StringComparison.Ordinal)..];
        Assert.True(quoted.Count(c => c == 'a') <= Grounding.ConversationLinesChars / 2);
        Assert.EndsWith("...\"", quoted, StringComparison.Ordinal);
    }

    [Fact]
    public void A_stored_conversation_describes_with_its_lines_and_the_pawn_s_role()
    {
        var stored = new StoredEvent(4, "T", 4500, EventKind.Conversation, 6, EventPayload.Format, Talk().ToJson())
        {
            Pawns = [new EventPawn(Pawn, PawnRole.Doer), new EventPawn(OtherPawn, PawnRole.Subject), new EventPawn(30, PawnRole.Heard)],
        };
        var names = new Dictionary<string, string>(StringComparer.Ordinal) { ["pawn:9"] = "Boris" };
        Assert.Equal(
            "- day 1, 01h: conversation: Ada and Bo talked (insult), Evening. The dining room of New Tribe; it came to blows: Ada: \"You eat like a pig, Boris.\" Bo: \"Say that again!\" (as subject)",
            Grounding.DescribeEvent(stored, OtherPawn, null, names));
        Assert.EndsWith("(heard it)", Grounding.DescribeEvent(stored, 30), StringComparison.Ordinal);
    }
}

public class GroundingBlockTests : LedgerTest
{
    private const int Pawn = SampleHistory.Pawn;
    private const long Day = DecayPolicy.TicksPerDay;

    private static DecayPolicy Uniform(long halfLifeTicks) => new(halfLifeTicks, halfLifeTicks, halfLifeTicks);

    [Fact]
    public void The_block_renders_visible_history()
    {
        using var w = new RawLedger(OpenFile());
        SampleHistory.Write(w);
        using var query = w.Query(SampleHistory.ChainC);
        var block = Grounding.Block(query, Pawn, budgetChars: 10_000);
        var lines = block.Split('\n');
        // the sample's only state row is of a kind no prompt shows
        Assert.Equal("Current state:", lines[0]);
        Assert.Equal("- none recorded", lines[1]);
        Assert.Equal("Top memories, most salient first:", lines[2]);
        Assert.Equal("- day 1, 00h: art described: described the art \"C-title\" (salience 8, ordinary: proud of the piece)", lines[3]);
        Assert.Equal("Recent events, newest first:", lines[4]);
        Assert.Equal("- day 1, 00h: art described: described the art \"C-title\" (as doer, salience 8)", lines[5]);
        Assert.Equal("- day 1, 00h: note: c10 (as subject)", lines[6]);
        Assert.Equal("- day 1, 00h: note: b6 (as witness)", lines[7]);
        Assert.Equal("- day 1, 00h: art described: described the art \"A\" (as doer)", lines[8]);
        Assert.Equal("- day 1, 00h: note: a1 (as subject)", lines[9]);
        Assert.Equal(10, lines.Length);
        foreach (var absent in new[] { "a4-past-fork", "b9-past-fork", "d13", "bitter", "b-past-fork", "d-sibling", "lost a friend", "salience 4", "salience 9" })
            Assert.DoesNotContain(absent, block, StringComparison.Ordinal);
    }

    [Fact]
    public void The_block_trims_the_oldest_events_first()
    {
        using var w = new RawLedger(OpenFile());
        SampleHistory.Write(w);
        using var query = w.Query(SampleHistory.ChainC);
        var lines = Grounding.Block(query, Pawn, budgetChars: 10_000).Split('\n');
        var budget = string.Join('\n', lines[..7]).Length;
        var trimmed = Grounding.Block(query, Pawn, budgetChars: budget);
        Assert.Equal(lines[..7], trimmed.Split('\n'));
        Assert.True(trimmed.Length <= budget);
        Assert.Equal(lines[..6], Grounding.Block(query, Pawn, budgetChars: budget - 1).Split('\n'));
        Assert.Equal("", Grounding.Block(query, Pawn, budgetChars: 5));
    }

    [Fact]
    public void The_block_for_an_unknown_pawn_records_nothing()
    {
        using var w = new RawLedger(OpenFile());
        SampleHistory.Write(w);
        using var query = w.Query(SampleHistory.ChainC);
        Assert.Equal(
            ["Current state:", "- none recorded", "Top memories, most salient first:", "- none recorded", "Recent events, newest first:", "- none recorded"],
            Grounding.Block(query, 404).Split('\n'));
    }

    // One timeline A with four scored events and one unscored, then the branches the isolation tests need. Seq 1-5
    // are events on A, 6-9 the first scores of events 1-4, 10 re-scores event 1 on A to 10; B and D fork from A at
    // 10. Seq 11 re-scores event 1 on B to 2, and 12 re-scores it on A to 7, past the fork.
    private static Dictionary<string, long> SalienceLedger(RawLedger w)
    {
        w.Timeline("A");
        w.Timeline("B", "A", 10, "2026-10-13T02:00:00Z");
        w.Timeline("D", "A", 10, "2026-10-13T03:00:00Z");
        long Note(long tick, string text) => w.Event("A", tick, new EventPayload.Note(text), [(Pawn, PawnRole.Subject)]);
        var seqs = new Dictionary<string, long>(StringComparer.Ordinal)
        {
            ["old"] = Note(0, "the old raid"),
            ["middle"] = Note(5_000, "the wedding"),
            ["recent"] = Note(9_000, "a fine meal"),
            ["ignored"] = Note(9_500, "a bird flew by"),
            ["unscored"] = Note(9_600, "never scored"),
        };
        _ = w.Salience("A", Pawn, seqs["old"], 3, "first thoughts");
        _ = w.Salience("A", Pawn, seqs["middle"], 8, "married Ada");
        _ = w.Salience("A", Pawn, seqs["recent"], 6, "fine meal");
        _ = w.Salience("A", Pawn, seqs["ignored"], 0, "nothing");
        _ = w.Salience("A", Pawn, seqs["old"], 10, "lost an arm");
        _ = w.Salience("B", Pawn, seqs["old"], 2, "child re-score");
        _ = w.Salience("A", Pawn, seqs["old"], 7, "parent past the fork");
        return seqs;
    }

    [Fact]
    public void The_block_orders_memories_by_decayed_weight()
    {
        using var w = new RawLedger(OpenFile());
        _ = SalienceLedger(w);
        using var query = w.Query(("A", 10));
        var fresh = Grounding.Block(query, Pawn, budgetChars: 10_000, nowTick: 10_000, policy: Uniform(1_000)).Split('\n');
        var start = Array.IndexOf(fresh, "Top memories, most salient first:");
        Assert.Equal(
            [
                "- day 1, 03h: note: a fine meal (salience 6, ordinary: fine meal)",
                "- day 1, 02h: note: the wedding (salience 8, ordinary: married Ada)",
                "- day 1, 00h: note: the old raid (salience 10, ordinary: lost an arm)",
            ],
            fresh[(start + 1)..(start + 4)]);
        var lasting = Grounding.Block(query, Pawn, budgetChars: 10_000, nowTick: 10_000, policy: Uniform(1_000_000_000_000), memoryLimit: 1).Split('\n');
        Assert.Equal(["- day 1, 00h: note: the old raid (salience 10, ordinary: lost an arm)", "Recent events, newest first:"], lasting[(start + 1)..(start + 3)]);
        Assert.Contains("- day 1, 03h: note: a bird flew by (as subject, salience 0)", fresh);
        Assert.Contains("- day 1, 03h: note: never scored (as subject)", fresh);
    }

    [Fact]
    public void The_block_tells_each_memory_s_class()
    {
        using var w = new RawLedger(OpenFile());
        w.Timeline("A");
        long Note(long tick, string text) => w.Event("A", tick, new EventPayload.Note(text), [(Pawn, PawnRole.Subject)]);
        _ = w.Salience("A", Pawn, Note(0, "the old raid"), 9, "lost an arm", MemoryDecay.Ordinary);
        _ = w.Salience("A", Pawn, Note(0, "first child born"), 6, "a daughter", MemoryDecay.Permanent);
        _ = w.Salience("A", Pawn, Note(10 * Day, "a fine meal"), 10, "the best meal in years", MemoryDecay.Fleeting);
        _ = w.Salience("A", Pawn, Note(10 * Day, "the long winter"), 5, "nearly starved", MemoryDecay.Lasting);
        using var query = w.Query(TimelineChain.Only("A"));
        var block = Grounding.Block(query, Pawn, budgetChars: 10_000, nowTick: 90 * Day).Split('\n');
        var start = Array.IndexOf(block, "Top memories, most salient first:");
        Assert.Equal(
            [
                "- day 1, 00h: note: first child born (salience 6, permanent: a daughter)",
                "- day 11, 00h: note: the long winter (salience 5, lasting: nearly starved)",
            ],
            block[(start + 1)..(start + 3)]);
    }

    // One timeline: the pawn's remembered state, seven raider deaths of mixed severity, a thought of another pawn's,
    // and an earlier note with a lasting score.
    private static List<long> RaidLedger(RawLedger w)
    {
        w.Timeline("T");
        var seqs = new List<long>();
        int[] severities = [2, 9, 4, 4, 7, 1, 9];
        for (var i = 0; i < severities.Length; i++)
        {
            var payload = new EventPayload.Death(new PawnRef(100 + i, "Raider" + i), "raider", "gunshot", null);
            seqs.Add(w.Event("T", 1000 * (i + 1), payload, [(Pawn, i % 2 == 1 ? PawnRole.Witness : PawnRole.Heard), (100 + i, PawnRole.Victim)], severities[i]));
        }
        var earlier = w.Event("T", 500, new EventPayload.Note("the old well collapsed"), [(Pawn, PawnRole.Subject)], 6);
        _ = w.State("T", PawnMemoryState.Kind, PawnMemoryState.Key(Pawn), new PawnMemoryState("⟦pawn:7|Ana⟧ misses the old well.", 0, 400, 1).ToJson());
        _ = w.Salience("T", Pawn, earlier, 8, "the well was home", MemoryDecay.Lasting);
        return seqs;
    }

    [Fact]
    public void The_anchors_leave_the_recent_events_to_the_window()
    {
        using var w = new RawLedger(OpenFile());
        _ = RaidLedger(w);
        using var query = w.Query(TimelineChain.Only("T"));
        var anchors = Grounding.Block(query, Pawn, budgetChars: 2500, limit: 0, nowTick: 10_000, memoryLimit: 8);
        Assert.Contains("- Memory: Ana misses the old well.", anchors, StringComparison.Ordinal);
        Assert.Contains("the well was home", anchors, StringComparison.Ordinal);
        Assert.Contains("lasting", anchors, StringComparison.Ordinal);
        Assert.DoesNotContain("Recent events", anchors, StringComparison.Ordinal);
    }

    [Fact]
    public void A_rebuild_starts_without_the_old_memory_or_scores()
    {
        using var w = new RawLedger(OpenFile());
        _ = RaidLedger(w);
        using var query = w.Query(TimelineChain.Only("T"));
        var anchors = Grounding.Block(query, Pawn, budgetChars: 2500, limit: 0, nowTick: 10_000, memoryLimit: 8, rebuiltThrough: 0);
        Assert.DoesNotContain("Ana misses the old well.", anchors, StringComparison.Ordinal);
        Assert.DoesNotContain("the well was home", anchors, StringComparison.Ordinal);
    }

    [Fact]
    public void A_rebuild_is_anchored_by_what_it_has_rewritten_so_far()
    {
        using var w = new RawLedger(OpenFile());
        var seqs = RaidLedger(w);
        // the earlier run's verdict on a later event, then this run's first window: its memory and a re-score
        _ = w.Salience("T", Pawn, seqs[4], 9, "the old verdict", MemoryDecay.Permanent);
        _ = w.Salience("T", Pawn, seqs[1], 7, "the new verdict", MemoryDecay.Ordinary);
        _ = w.State("T", PawnMemoryState.Kind, PawnMemoryState.Key(Pawn), new PawnMemoryState("Ana watched the raiders fall.", seqs[2], 3000, 3).ToJson());
        using var query = w.Query(TimelineChain.Only("T"));

        var anchors = Grounding.Block(query, Pawn, budgetChars: 2500, limit: 0, nowTick: 10_000, memoryLimit: 8, rebuiltThrough: seqs[2]);
        Assert.Contains("Ana watched the raiders fall.", anchors, StringComparison.Ordinal);
        Assert.Contains("the new verdict", anchors, StringComparison.Ordinal);
        // the earlier run's verdicts on events past the rebuilt seq wait for their own window
        Assert.DoesNotContain("the old verdict", anchors, StringComparison.Ordinal);
        Assert.DoesNotContain("the well was home", anchors, StringComparison.Ordinal);

        var ordinary = Grounding.Block(query, Pawn, budgetChars: 2500, limit: 0, nowTick: 10_000, memoryLimit: 8);
        Assert.Contains("the old verdict", ordinary, StringComparison.Ordinal);
    }

    [Fact]
    public void The_block_renders_the_stored_rows_with_the_names_map()
    {
        using var w = new RawLedger(OpenFile());
        _ = RaidLedger(w);
        using var query = w.Query(TimelineChain.Only("T"));
        var names = new Dictionary<string, string>(StringComparer.Ordinal) { ["pawn:7"] = "Anabel" };
        Assert.Contains("- Memory: Anabel misses the old well.", Grounding.Block(query, Pawn, limit: 0, names: names), StringComparison.Ordinal);
    }
}
