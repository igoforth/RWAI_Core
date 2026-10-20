using AICore.Profiles;

namespace AICore.Tests;

public class EncounterTests
{
    private static readonly EncounterWhere Home = new(EncounterPlace.Home, "Oakhaven", null, "temperate forest", 412);

    private static PawnEncounter Raid(string? letter = "Pirates from the Iron Bloods have arrived. Borcoton leads them.") => new(
        new EncounterWhere(EncounterPlace.Site, "Bandit camp", "Iron Bloods", "boreal forest", 77),
        new EncounterHow(EncounterCause.Incident, "RaidEnemy", "raid (enemy)", "Iron Bloods", "immediate attack", "edge walk-in", "Raid", letter),
        "Iron Bloods",
        "pirate gunner",
        90_000);

    [Fact]
    public void A_raid_renders_where_how_and_letter_on_one_line()
    {
        Assert.Equal(
            "where: a site, Bandit camp, of Iron Bloods (boreal forest); how: raid (enemy), by Iron Bloods (immediate attack, edge walk-in), as a pirate gunner of Iron Bloods; "
            + "letter: Raid: Pirates from the Iron Bloods have arrived. Borcoton leads them.",
            Raid().Render());
    }

    [Fact]
    public void Each_place_and_cause_has_its_wording()
    {
        var quest = new PawnEncounter(new EncounterWhere(EncounterPlace.Settlement, "Kaltrop", "the Union", "desert"),
            new EncounterHow(EncounterCause.Quest, "OpportunitySite_PrisonerWillingToJoin", "The prisoner", Letter: "A prisoner wants out."), "the Union", "slave", 5);
        Assert.Equal("where: a settlement, Kaltrop, of the Union (desert); how: the quest The prisoner, as a slave of the Union; letter: A prisoner wants out.", quest.Render());

        var stranger = new PawnEncounter(new EncounterWhere(EncounterPlace.Caravan, Biome: "tundra"), EncounterHow.Unknown, null, "wild man", 5);
        Assert.Equal("where: a caravan on the road (tundra); how: met, as a wild man without a faction", stranger.Render());

        var elf = new PawnEncounter(new EncounterWhere(EncounterPlace.TemporaryMap), EncounterHow.Unknown, "the Outlanders", "elder", 5);
        Assert.Equal("where: a stop on the road, where the colony's caravan was met; how: met, as an elder of the Outlanders", elf.Render());

        Assert.StartsWith("where: an orbital map, Asteroid", new PawnEncounter(new EncounterWhere(EncounterPlace.Space, "Asteroid"), EncounterHow.Unknown, null, null, 1).Render(), StringComparison.Ordinal);
        Assert.StartsWith("where: away from any map; how: met, as a stranger without a faction", new PawnEncounter(new EncounterWhere(EncounterPlace.World), EncounterHow.Unknown, null, null, 1).Render(), StringComparison.Ordinal);
    }

    [Fact]
    public void A_founder_takes_the_scenario_and_its_opening()
    {
        var seed = new ColonySeed("Crashlanded", "Three survivors", "You awaken in your cryptosleep pod...", "", "The ship broke apart.", "Cassandra", "Strive to survive",
            "New Hope", "Oakhaven", "temperate forest", "spring", ["Ana", "Bo", "Cy"], 0);
        var founder = PawnEncounter.Founder(seed, Home, "New Hope", "colonist", 0);
        Assert.Equal(EncounterCause.Start, founder.How.Cause);
        Assert.Equal("where: the colony's home, Oakhaven (temperate forest); how: one of the colony's founders, scenario Crashlanded; letter: The ship broke apart.", founder.Render());

        var silent = PawnEncounter.Founder(seed with { StartDialog = null }, Home, "New Hope", "colonist", 0);
        Assert.Equal("Three survivors", silent.How.Letter);
    }

    [Fact]
    public void Clipping_cuts_the_letter_and_labels_and_drops_blanks()
    {
        var clipped = Raid(new string('a', 200) + " " + new string('b', 200)).Clipped();
        Assert.True(clipped.How.Letter!.Length <= EncounterLimits.MaxLetter);
        var blank = new PawnEncounter(new EncounterWhere(EncounterPlace.Map, "  "), new EncounterHow(EncounterCause.Incident, Label: "\n", Letter: " "), " ", null, 1).Clipped();
        Assert.Null(blank.Where.Label);
        Assert.Null(blank.How.Label);
        Assert.Null(blank.How.Letter);
        Assert.Null(blank.PawnFaction);
    }

    [Fact]
    public void The_row_round_trips_as_json_with_string_enums()
    {
        var raid = Raid();
        var json = raid.ToJson();
        Assert.Contains("\"place\":\"Site\"", json, StringComparison.Ordinal);
        Assert.Contains("\"cause\":\"Incident\"", json, StringComparison.Ordinal);
        Assert.Contains("\"pawn_kind\":\"pirate gunner\"", json, StringComparison.Ordinal);
        Assert.Equal(raid, PawnEncounter.FromJson(json));
        Assert.Null(PawnEncounter.FromJson("{not json"));
    }

    [Fact]
    public void Names_are_stored_as_placeholders_and_rendered_current()
    {
        var names = new NameSet([new NamedText(NameKeys.Pawn(9), "Borcoton"), new NamedText(NameKeys.Colony, "Iron Bloods")]);
        var stored = StoredNames.Map(Raid(), names.Tokenize);
        Assert.Contains("⟦pawn:9|Borcoton⟧ leads them", stored.How.Letter, StringComparison.Ordinal);
        Assert.Equal("⟦colony|Iron Bloods⟧", stored.How.Faction);
        Assert.Equal("RaidEnemy", stored.How.Def);
        Assert.Equal(2, StoredNames.Placeholders(StoredNames.Texts(stored)).Select(p => p.Key).Distinct(StringComparer.Ordinal).Count());

        var current = new Dictionary<string, string>(StringComparer.Ordinal) { [NameKeys.Pawn(9)] = "Whale" };
        var rendered = StoredNames.Map(stored, text => NameTokens.Render(text, key => current.GetValueOrDefault(key))).Render();
        Assert.Contains("Whale leads them", rendered, StringComparison.Ordinal);
        Assert.DoesNotContain(NameTokens.Open.ToString(), rendered, StringComparison.Ordinal);
    }

    private static EncounterSighting Seen(int pawn, long tick = 100) => new(pawn, Home, "Iron Bloods", "pirate", tick);

    [Fact]
    public void A_sighting_waits_in_its_scope_for_the_letter_sent_after_it()
    {
        var frames = new EncounterFrames();
        Assert.False(frames.Hold(Seen(1)));
        frames.Push("raid");
        Assert.True(frames.Hold(Seen(1)));
        Assert.True(frames.Hold(Seen(1)));
        Assert.True(frames.Hold(Seen(2)));
        frames.Letter("Raid", "Pirates arrive.");
        frames.Letter("Second", "ignored");
        var closed = frames.Pop()!;
        Assert.Equal("raid", closed.Context);
        Assert.Equal(("Raid", "Pirates arrive."), (closed.LetterLabel, closed.Letter));
        Assert.Equal([1, 2], closed.Seen.Select(s => s.Pawn));
        Assert.True(closed.Touched);
        Assert.Null(frames.Pop());
    }

    [Fact]
    public void A_scope_open_or_closed_within_the_window_keeps_a_fresh_colonist_from_reading_as_made()
    {
        var frames = new EncounterFrames();
        Assert.False(frames.Busy(1_000, EncounterLimits.MadeQuietTicks));
        frames.Push("wanderer joins");
        Assert.True(frames.Busy(1_000, EncounterLimits.MadeQuietTicks));
        _ = frames.Pop();
        frames.Linger(new EncounterHow(EncounterCause.Incident, "WandererJoin"), 1_000);
        Assert.Null(frames.Lingering(1_000 + EncounterLimits.LingerTicks + 1));
        Assert.True(frames.Busy(1_000 + EncounterLimits.LingerTicks + 1, EncounterLimits.MadeQuietTicks));
        Assert.False(frames.Busy(1_000 + EncounterLimits.MadeQuietTicks + 1, EncounterLimits.MadeQuietTicks));
    }

    [Fact]
    public void The_innermost_scope_takes_the_sighting_and_the_letter()
    {
        var frames = new EncounterFrames();
        frames.Push("incident");
        frames.Push("quest");
        Assert.Equal("quest", frames.Innermost);
        Assert.True(frames.Hold(Seen(5)));
        frames.Letter("Joiner", "A wanderer asks to join.");
        var quest = frames.Pop()!;
        Assert.Equal([5], quest.Seen.Select(s => s.Pawn));
        Assert.Equal("Joiner", quest.LetterLabel);
        var incident = frames.Pop()!;
        Assert.Empty(incident.Seen);
        Assert.False(incident.Touched);

        // a reused frame starts empty
        frames.Push("again");
        Assert.False(frames.Pop()!.Touched);
    }

    [Fact]
    public void A_closed_scope_lingers_briefly_for_sightings_outside_every_scope()
    {
        var frames = new EncounterFrames();
        var how = new EncounterHow(EncounterCause.Incident, "CaravanMeeting");
        Assert.Null(frames.Lingering(100));
        frames.Linger(how, 100);
        Assert.Same(how, frames.Lingering(100));
        Assert.Same(how, frames.Lingering(100 + EncounterLimits.LingerTicks));
        Assert.Null(frames.Lingering(101 + EncounterLimits.LingerTicks));
        Assert.Null(frames.Lingering(99));
        frames.Push("other");
        Assert.Null(frames.Lingering(100));
        frames.Clear();
        Assert.Equal(0, frames.Depth);
        Assert.Null(frames.Lingering(100));
    }

    [Fact]
    public void A_sighting_completes_with_the_how()
    {
        var how = new EncounterHow(EncounterCause.Incident, "VisitorGroup", "visitors", Letter: new string('x', 400));
        var encounter = Seen(3, 250).With(how);
        Assert.Equal(250, encounter.Tick);
        Assert.Equal("pirate", encounter.PawnKind);
        Assert.Equal(EncounterLimits.MaxLetter, encounter.How.Letter!.Length);
    }
}
