using AICore.Profiles;
using Xunit.Abstractions;

namespace AICore.Tests;

public class ReflectedNodeTests
{
    private const string Sample = """
        <saveable Class="Pawn">
          <def>Human</def>
          <questTags IsNull="True" />
          <faction>null</faction>
          <empty />
          <list>
            <li>a</li>
            <li Class="Thing_X">
              <def>B</def>
              <n>2</n>
            </li>
          </list>
          <nested>
            <leaf>v</leaf>
          </nested>
        </saveable>
        """;

    [Fact]
    public void Parses_values_classes_nulls_and_lists()
    {
        var root = ReflectedNode.Parse(Sample);
        Assert.Equal("Pawn", root.TypeName);
        Assert.Equal("Human", root.Text("def"));
        Assert.True(root.Child("questTags")!.IsNull);
        Assert.True(root.Child("questTags")!.IsEmpty);
        Assert.Null(root.Text("faction"));
        Assert.True(root.Child("faction")!.IsEmpty);
        Assert.True(root.Child("empty")!.IsEmpty);
        Assert.True(root.Child("list")!.IsList);
        Assert.Equal(2, root.Items("list").Count);
        Assert.Equal("Thing_X", root.Items("list")[1].TypeName);
        Assert.Equal(2, root.Items("list")[1].Whole("n"));
        Assert.Equal("v", root.TextAt("nested/leaf"));
        Assert.Null(root.At("nested/missing/deeper"));
    }

    [Fact]
    public void Renders_the_key_value_form_losslessly()
    {
        var text = ReflectedText.Render(ReflectedNode.Parse(Sample));
        Assert.Equal("""
            def: Human
            questTags: null
            faction: null
            empty:
            list:
              - a
              - Class: Thing_X
                def: B
                n: 2
            nested:
              leaf: v

            """, text);
    }
}

public class GameTimeTests
{
    [Theory]
    [InlineData(0, "less than an hour ago")]
    [InlineData(1_200, "less than an hour ago")]
    [InlineData(2_500, "an hour ago")]
    [InlineData(12, "less than an hour ago")]
    [InlineData(13_800, "6 hours ago")]
    [InlineData(74_850, "30 hours ago")]
    [InlineData(76_805, "31 hours ago")]
    [InlineData(120_000, "2 days ago")]
    [InlineData(141_900, "2 days ago")]
    [InlineData(1_830_000, "31 days ago")]
    [InlineData(3_600_000, "a year ago")]
    [InlineData(4_320_000, "a year and 12 days ago")]
    [InlineData(7_260_000, "2 years and a day ago")]
    public void Periods_are_whole_units(long ticks, string expected) => Assert.Equal(expected, GameTime.Ago(ticks));

    [Theory]
    [InlineData(141_059_602, "39 years and 10 days")]
    [InlineData(3_600_000, "a year")]
    [InlineData(1_500_000, "25 days")]
    public void Ages_are_years_and_days(long ticks, string expected) => Assert.Equal(expected, GameTime.Age(ticks));
}

public class ProfileFixtureTests(ITestOutputHelper output)
{
    public static TheoryData<string, string> Pawns => new()
    {
        { "Cheda", ProfileFixture.Cheda },
        { "Lavexaga", ProfileFixture.Lavexaga },
        { "Lavivon", ProfileFixture.Lavivon },
    };

    private static ProfileViews Run(string name, string id) => ProfilePipeline.Run(ProfileFixture.Xml(name), new ProfileFixture(id));

    [Theory]
    [MemberData(nameof(Pawns))]
    public void Each_stage_is_smaller_than_the_last(string name, string id)
    {
        var views = Run(name, id);
        var measure = views.Measure;
        output.WriteLine($"{name}: raw {measure.Raw} clean {measure.Clean} digest {measure.Digest} draft {measure.Draft}");
        Assert.True(measure.Clean < measure.Raw / 2, "clean should be under half the raw");
        Assert.True(measure.Digest < measure.Clean, "digest should be smaller than clean");
        Assert.True(measure.Draft < measure.Clean, "draft should be smaller than clean");
    }

    [Theory]
    [MemberData(nameof(Pawns))]
    public void No_identifier_or_bookkeeping_survives_the_clean(string name, string id)
    {
        var views = Run(name, id);
        foreach (var text in new[] { views.CleanText, views.DigestText, views.DraftText })
        {
            Assert.DoesNotContain("Thing_", text, StringComparison.Ordinal);
            Assert.DoesNotContain("Faction_", text, StringComparison.Ordinal);
            Assert.DoesNotContain("Ideo_", text, StringComparison.Ordinal);
            Assert.DoesNotContain("Precept_", text, StringComparison.Ordinal);
            Assert.DoesNotContain("LogEntry_", text, StringComparison.Ordinal);
            Assert.DoesNotContain("IsNull", text, StringComparison.Ordinal);
            Assert.DoesNotContain("Wait_Downed", text, StringComparison.Ordinal);
            Assert.DoesNotContain("suppressed", text, StringComparison.Ordinal);
            Assert.DoesNotContain("Ticks", text, StringComparison.Ordinal);
            Assert.DoesNotContain("<color", text, StringComparison.Ordinal);
            Assert.DoesNotContain("verbTracker", text, StringComparison.Ordinal);
            Assert.DoesNotContain("workSettings", text, StringComparison.Ordinal);
            Assert.DoesNotContain("null", text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Cheda_restores_defaults_and_resolves_the_traps()
    {
        var views = Run("Cheda", ProfileFixture.Cheda);
        var clean = views.CleanText;
        output.WriteLine(clean);

        // defaults the serializer omits
        Assert.Contains("gender: male\n", clean, StringComparison.Ordinal);
        Assert.Contains("    level: 0%\n", clean, StringComparison.Ordinal);
        Assert.Contains("- mining: 0\n", clean, StringComparison.Ordinal);
        Assert.Contains("- memory: catharsis\n        mood: +40\n        when: just now\n", clean, StringComparison.Ordinal);
        // cumulative chitchat carries no date
        Assert.Contains("- memory: chitchat\n        about: Treseapeco Lavexaga\n      - memory", clean, StringComparison.Ordinal);
        // the combat log entry leads to the attacker, the corpse to the dead pawn, the precept to its issue
        Assert.Contains("text: Tolcroi slammed Cheda in the left leg.\n      by: Légua Tolcroi\n", clean, StringComparison.Ordinal);
        Assert.Contains("by: Coquette\n", clean, StringComparison.Ordinal);
        Assert.Contains("- memory: observed corpse\n        about: Légua Tolcroi\n", clean, StringComparison.Ordinal);
        Assert.Contains("precept: drug use: prohibited\n", clean, StringComparison.Ordinal);
        // relations as the game computes them, including the sibling through two shared parents
        Assert.Contains("- mother: Basil 'BB' Batter\n    - father: Hummingbird (known only by name)\n    - brother: Treseapeco Lavexaga\n", clean, StringComparison.Ordinal);
        Assert.Contains("- Treseapeco Lavexaga (brother): kidnapped by Filth Army, alive\n", clean, StringComparison.Ordinal);
        Assert.Contains("- Coquette: a monitor lizard, a colony animal\n", clean, StringComparison.Ordinal);
        // a condition carried since the pawn was made has no date; items keep their fields nested
        Assert.Contains("- hediff: asthma (major) on right lung\n    - hediff: asthma (major) on left lung\n    - hediff: bruise on left leg\n      gained: 27 hours ago\n", clean, StringComparison.Ordinal);
        Assert.Contains("- item: cloth tribalwear (normal)\n    hitPoints: 86/100 (the item's durability)\n", clean, StringComparison.Ordinal);
        Assert.Contains("age: 39 years and 10 days\n", clean, StringComparison.Ordinal);
        Assert.Contains("job: downed\n", clean, StringComparison.Ordinal);
        Assert.Contains("records:\n  damage taken: 72\n  times in mental state: 3\n  time as a colonist: 2 days\nneeds:", clean, StringComparison.Ordinal);
        Assert.DoesNotContain("nutrition eaten", clean, StringComparison.Ordinal);
        Assert.DoesNotContain("time downed", clean, StringComparison.Ordinal);
        Assert.Contains("favoriteColor: light red\n", clean, StringComparison.Ordinal);
        Assert.Contains("- shooting: 3 (disabled)\n", clean, StringComparison.Ordinal);
        Assert.Contains("childhood: sole survivor: Cheda's entire tribe was wiped out in a raid. Though he was adopted", clean, StringComparison.Ordinal);
        Assert.DoesNotContain("Skin_Melanin", clean, StringComparison.Ordinal);
        Assert.DoesNotContain("hairColor", clean, StringComparison.Ordinal);
        Assert.DoesNotContain("status:", clean, StringComparison.Ordinal);
    }

    [Fact]
    public void Cheda_digest_groups_memories_and_injuries_by_person()
    {
        var views = Run("Cheda", ProfileFixture.Cheda);
        output.WriteLine(views.DigestText);
        var tolcroi = views.Digest.People.Single(p => p.Person.ShortName == "Tolcroi");
        Assert.Equal("a fellow colonist, dead; mixed memories, mostly bitter; the loss weighed on him; she injured him", tolcroi.Summary);
        Assert.NotNull(tolcroi.Injuries);
        Assert.Equal("bruise on left leg, right shoulder, right leg, torso; crack on right clavicle, left tibia, right tibia", tolcroi.Injuries.List());
        Assert.Equal("27 hours ago", tolcroi.Injuries.When);
        var insulted = tolcroi.Memories.Single(m => m.Label == "insulted");
        Assert.Equal(2, insulted.Count);
        Assert.True(insulted.Mood < 0 && insulted.Opinion < 0);
        Assert.Equal("'insulted' (twice, weighed on his mood, turned Cheda against her, 26 hours ago)", insulted.Line(views.Clean, tolcroi.Person));

        var brother = views.Digest.People.Single(p => p.Person.ShortName == "Treseapeco");
        Assert.Equal("brother, kidnapped by Filth Army, alive; mixed memories, fond and bitter alike; the loss weighed on him", brother.Summary);
        Assert.Contains(brother.Memories, m => m.Cumulative && m.Line(views.Clean, brother.Person) == "'chitchat' (ongoing)");
        Assert.Contains(brother.Memories, m => m.Label == "my brother Treseapeco lost" && m.Loss && m.Line(views.Clean, brother.Person) == "his brother Treseapeco lost (weighed on his mood, 30 hours ago)");
        Assert.Contains("harmed him (turned Cheda against her, 26 hours ago)", views.DigestText, StringComparison.Ordinal);

        var zebra = views.Digest.People.Single(p => p.Person.ShortName == "Zebra");
        Assert.Equal("a fellow colonist, dead; fond memories; the loss weighed on him", zebra.Summary);
        Assert.Equal(2, views.Digest.Injuries.Count);
        Assert.Equal(["Légua Tolcroi", "Coquette"], views.Digest.Injuries.Select(g => g.By));
        Assert.Equal(149_520, views.Digest.TimeAsColonistTicks);
        Assert.Contains("Other memories: 'initial optimism' (lifted his mood, 2 days ago); 'ate without table' (weighed on his mood, 6 hours ago)", views.DigestText, StringComparison.Ordinal);
        Assert.Contains("Records: damage taken 72, times in mental state 3, time as a colonist 2 days\n", views.DigestText, StringComparison.Ordinal);
        Assert.Contains("Gear: cloth tribalwear (normal, 86/100)\n", views.DigestText, StringComparison.Ordinal);
    }

    [Fact]
    public void Cheda_draft_opens_with_the_colony_anchor()
    {
        var views = Run("Cheda", ProfileFixture.Cheda);
        output.WriteLine(views.DraftText);
        Assert.StartsWith("Cheda Hummingbird, called Cheda, is a 39-year-old man who joined New Tribe 2 days ago. Before he joined New Tribe, as a child he was a sole survivor: Cheda's entire tribe", views.DraftText, StringComparison.Ordinal);
        Assert.Contains("As an adult he was a stew keeper: ", views.DraftText, StringComparison.Ordinal);
        Assert.Contains("\n\nHe has the trait psychically sensitive: ", views.DraftText, StringComparison.Ordinal);
        Assert.Contains("He has the trait cannibal: Cheda was taught", views.DraftText, StringComparison.Ordinal);
        Assert.Contains("He is incapable of violent work. He follows the Chelisi Doctrine (ideological, collectivist) with 64% certainty.", views.DraftText, StringComparison.Ordinal);
        Assert.Contains("\n\nHis brother, Treseapeco Lavexaga, was kidnapped by Filth Army and is alive. He remembers Treseapeco: ", views.DraftText, StringComparison.Ordinal);
        Assert.Contains("\n\nNow he is downed. He has asthma (major) on right lung, left lung. He carries injuries from Légua Tolcroi, 27 hours ago: bruise on left leg", views.DraftText, StringComparison.Ordinal);
        Assert.EndsWith("He wears cloth tribalwear (normal). He carries no weapon.\n", views.DraftText, StringComparison.Ordinal);
    }

    [Fact]
    public void A_relative_the_world_keeps_lives_elsewhere()
    {
        var views = Run("Cheda", ProfileFixture.Cheda);
        Assert.Contains("- Basil 'BB' Batter (mother): lives elsewhere, a member of Wi-Lom (", views.CleanText, StringComparison.Ordinal);
        Assert.Contains("His mother, Basil 'BB' Batter, lives elsewhere, a member of Wi-Lom (", views.DraftText, StringComparison.Ordinal);
    }

    [Fact]
    public void A_relative_of_the_players_faction_who_never_joined_is_no_colonist()
    {
        // the backstory family the game generates with a colonist can carry the player's faction as a world pawn
        var player = new ResolvedFaction("New Tribe", "tribe", FactionStance.Player);
        var unmet = new ProfileFixture(ProfileFixture.Cheda, pawn => pawn.LoadId == "Thing_Human718" ? pawn with { Faction = player, Colonist = false } : pawn);
        var views = ProfilePipeline.Run(ProfileFixture.Xml("Cheda"), unmet);
        output.WriteLine(views.DraftText);
        Assert.Contains("- Basil 'BB' Batter (mother): lives elsewhere\n", views.CleanText, StringComparison.Ordinal);
        Assert.Contains("His mother, Basil 'BB' Batter, lives elsewhere.", views.DraftText, StringComparison.Ordinal);
        Assert.DoesNotContain("Batter, is a fellow colonist", views.DraftText, StringComparison.Ordinal);

        var lost = new ProfileFixture(ProfileFixture.Cheda, pawn => pawn.LoadId == "Thing_Human718" ? pawn with { Faction = null } : pawn);
        var unknown = ProfilePipeline.Run(ProfileFixture.Xml("Cheda"), lost);
        Assert.Contains("His mother, Basil 'BB' Batter, is alive, whereabouts unknown.", unknown.DraftText, StringComparison.Ordinal);
    }

    [Fact]
    public void Lavexaga_carries_his_captivity_with_its_own_date()
    {
        var views = Run("Lavexaga", ProfileFixture.Lavexaga);
        Assert.Contains("status: kidnapped by Filth Army 31 hours ago, held captive away from the colony\n", views.CleanText, StringComparison.Ordinal);
        Assert.Contains("- Cheda Hummingbird (brother): a colonist, alive\n", views.CleanText, StringComparison.Ordinal);
        Assert.Contains("Status: Kidnapped by Filth Army 31 hours ago, held captive away from the colony.\n", views.DigestText, StringComparison.Ordinal);
        Assert.Contains("incapable of dumb labor", views.DigestText, StringComparison.Ordinal);
        Assert.Contains("Injuries from an unknown cause, 2 days ago: stab on right leg\n", views.DigestText, StringComparison.Ordinal);
        Assert.StartsWith("Treseapeco Lavexaga, called Treseapeco, is a 52-year-old man who joined New Tribe 2 days ago. He was kidnapped by Filth Army 31 hours ago and is held captive away from the colony. Before he joined New Tribe, as a child he was a scavenger: ", views.DraftText, StringComparison.Ordinal);
        Assert.Contains("He has toxic buildup (extreme), gained 32 hours ago.", views.DraftText, StringComparison.Ordinal);
    }

    [Fact]
    public void Lavivon_ages_count_back_from_her_death()
    {
        var views = Run("Lavivon", ProfileFixture.Lavivon);
        output.WriteLine(views.CleanText);
        Assert.Contains("faction: Filth Army (waster pirates, hostile to the colony)\nstatus: died 31 hours ago\n", views.CleanText, StringComparison.Ordinal);
        Assert.Contains("healthState: Dead\n", views.CleanText, StringComparison.Ordinal);
        Assert.Contains("gained: less than an hour before death\n", views.CleanText, StringComparison.Ordinal);
        Assert.Contains("gained: 2 hours before death\n", views.CleanText, StringComparison.Ordinal);
        Assert.Contains("ideoligion: Plunderism (ideological, supremacist, raider)\n", views.CleanText, StringComparison.Ordinal);
        Assert.DoesNotContain("time as a colonist", views.CleanText, StringComparison.Ordinal);
        Assert.Null(views.Digest.TimeAsColonistTicks);
        Assert.Contains("Injuries from a short bow, 2 hours before death: cut on right foot, right arm\n", views.DigestText, StringComparison.Ordinal);
        Assert.Contains("Injuries from Sjoerd 'Bowman' Lukas, less than an hour before death: bruise on torso, right leg; crack on pelvis\n", views.DigestText, StringComparison.Ordinal);
        Assert.Contains("Gear: dog leather T-shirt (good, 105/130), flak pants (normal, 108/200)", views.DigestText, StringComparison.Ordinal);
        Assert.StartsWith("Roznovo Lavivon, called Lavivon, is a 46-year-old woman of Filth Army (waster pirates, hostile to the colony). She died 31 hours ago. As a child she was an urbworld urchin: ", views.DraftText, StringComparison.Ordinal);
        Assert.Contains("\n\nNow she is dead. She has ambrosia addiction (withdrawal), gained 2 hours before death.", views.DraftText, StringComparison.Ordinal);
        var bowman = views.Digest.People.Single();
        Assert.Equal("lives elsewhere, a member of Filth Army (waster pirates, hostile to the colony); she injured her", bowman.Summary);
    }

    [Fact]
    public void A_persona_follows_the_draft_with_its_habit_marked()
    {
        var persona = PersonaOf.Plain("warm", "plain", "hopeful", "a kitchen of his own", "drowning", "hums a low tune when he cooks");
        var views = ProfilePipeline.Run(ProfileFixture.Xml("Cheda"), new ProfileFixture(ProfileFixture.Cheda), persona);
        Assert.EndsWith("""
            Persona of Cheda Hummingbird (how he behaves when well):
            temperament: warm
            speech: plain
            outlook: hopeful
            wants: a kitchen of his own
            fears: drowning
            habit when able: hums a low tune when he cooks

            """, views.DraftText, StringComparison.Ordinal);
    }

    [Fact]
    public void The_origin_draft_is_the_life_before_the_colony()
    {
        var views = Run("Lavexaga", ProfileFixture.Lavexaga);
        var origin = PawnDraft.RenderOrigin(views.Digest);
        output.WriteLine(origin);
        Assert.StartsWith("Treseapeco Lavexaga, called Treseapeco, is a 52-year-old man who joined New Tribe 2 days ago. Before he joined New Tribe, as a child he was a scavenger: ", origin, StringComparison.Ordinal);
        Assert.Contains("He has the trait ", origin, StringComparison.Ordinal);
        Assert.Contains("His skills: ", origin, StringComparison.Ordinal);
        Assert.DoesNotContain("kidnapped", origin, StringComparison.Ordinal);
        Assert.DoesNotContain("injuries", origin, StringComparison.Ordinal);
        Assert.DoesNotContain("remembers", origin, StringComparison.Ordinal);
        // the close family, parents first, so the origin cannot invent caretakers that clash with them
        Assert.Contains("\n\nHis mother, Basil 'BB' Batter, lives elsewhere, a member of Wi-Lom (rough pig union, hostile to the colony). His father, Hummingbird, is known only by name. His brother, Cheda Hummingbird, is a colonist, alive.\n\n", origin, StringComparison.Ordinal);
        Assert.DoesNotContain("Tolcroi", origin, StringComparison.Ordinal);
        Assert.EndsWith(".\n", origin, StringComparison.Ordinal);
    }
}

public class GenericCleanTests
{
    private sealed class EmptyResolver : IProfileResolver
    {
        public ProfileSubject Subject { get; } = new("Thing_Human1", "Ana Bell", "Ana", PawnGender.Female, 1000, 1000, "Colony", SubjectStatus.Colonist, null, null, false, null, [], []);
        public IReadOnlyList<ResolvedRecordDef> RecordDefs => [];
        public ResolvedPawn? Pawn(string loadId) => loadId == "Thing_Human2" ? new ResolvedPawn(loadId, "Bo Crane", "Bo", PawnGender.Male, true, null, false, true, false, false, null, null, null) : null;
        public ResolvedPawn? CorpseOf(int thingIdNumber) => null;
        public ResolvedPawn? Attacker(string logEntryId) => null;
        public ResolvedFaction? Faction(string loadId) => loadId == "Faction_3" ? new ResolvedFaction("Dolemaia", "civil outlander union", FactionStance.Neutral) : null;
        public ResolvedIdeo? Ideo(string loadId) => null;
        public string? Precept(string loadId) => null;
        public ResolvedRecord? RelationshipRecord(string loadId) => null;
        public string? Label(DefKind kind, string defName) => null;
        public string? Relation(string defName, PawnGender otherGender) => null;
        public ResolvedBackstory? Backstory(string defName) => null;
        public ResolvedTrait? Trait(string defName, int degree) => null;
        public ResolvedHediff? Hediff(string defName, double severity) => null;
        public string? BodyPart(string bodyDef, int index) => null;
        public ResolvedThought? Thought(string defName) => null;
        public ResolvedSkill? Skill(string defName) => null;
        public ResolvedItem? Item(string defName, string? stuffDef) => null;
        public ResolvedGene? Gene(string defName) => null;
    }

    [Fact]
    public void Unknown_sections_pass_through_bounded_and_resolved()
    {
        var items = string.Concat(Enumerable.Range(0, 20).Select(i => $"<li>{i}</li>"));
        var xml = $"""
            <saveable Class="Pawn">
              <name Class="NameTriple"><first>Ana</first><last>Bell</last></name>
              <ageTracker><ageBiologicalTicks>72000000</ageBiologicalTicks></ageTracker>
              <modComp Class="Mod.Comp">
                <friend>Thing_Human2</friend>
                <patron>Faction_3</patron>
                <nothing IsNull="True" />
                <gone>null</gone>
                <blank />
                <long>{new string('x', 400)}</long>
                <many>{items}</many>
                <d1><d2><d3><kept>x</kept><d4><d5>deep</d5></d4></d3></d2></d1>
              </modComp>
              <verbTracker><verbs /></verbTracker>
            </saveable>
            """;
        var clean = ProfileClean.Run(ReflectedNode.Parse(xml), new EmptyResolver());
        var comp = Assert.Single(clean.Extras);
        Assert.Equal("modComp", comp.Name);
        Assert.Null(comp.TypeName);
        Assert.Equal("Bo Crane", comp.Text("friend"));
        Assert.Equal("Dolemaia", comp.Text("patron"));
        Assert.Null(comp.Child("nothing"));
        Assert.Null(comp.Child("gone"));
        Assert.Null(comp.Child("blank"));
        Assert.Equal(303, comp.Text("long")!.Length);
        Assert.Equal(13, comp.Items("many").Count);
        Assert.Equal("and 8 more", comp.Items("many")[^1].Value);
        Assert.Equal("x", comp.TextAt("d1/d2/d3/kept"));
        Assert.Null(comp.At("d1/d2/d3/d4"));
        Assert.Equal("20 years", clean.Age);
        Assert.Contains("modComp:\n  friend: Bo Crane\n", ReflectedText.Render(clean.ToTree()), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Hair_DarkSaturatedReddish", "hair dark saturated reddish")]
    [InlineData("Wait_Downed", "wait downed")]
    [InlineData("PsychicSensitivity", "psychic sensitivity")]
    [InlineData("ABC", "ABC")]
    public void Def_names_humanize(string def, string expected) => Assert.Equal(expected, ProfileClean.Humanize(def));
}

public class ProfileBacklogTests
{
    [Fact]
    public void Claim_takes_a_pawn_out_of_turn_whatever_its_state()
    {
        var backlog = new ProfileBacklog();
        backlog.Seed([5]);
        Assert.True(backlog.Offer(1, ProfileTrigger.Joined, 10));
        Assert.True(backlog.Claim(5));
        Assert.False(backlog.IsKnown(5));
        Assert.True(backlog.IsPending(5));
        Assert.False(backlog.Claim(5));
        Assert.True(backlog.Claim(1));
        Assert.Equal(0, backlog.Count);
        Assert.True(backlog.Claim(9));
        backlog.Completed(9);
        Assert.True(backlog.IsKnown(9));
    }

    [Fact]
    public void Orders_by_trigger_then_arrival_and_tracks_flight()
    {
        var backlog = new ProfileBacklog();
        Assert.True(backlog.Offer(1, ProfileTrigger.Seen, 10));
        Assert.True(backlog.Offer(2, ProfileTrigger.Arrived, 11));
        Assert.True(backlog.Offer(3, ProfileTrigger.Joined, 12));
        Assert.True(backlog.Offer(4, ProfileTrigger.Arrived, 13));
        Assert.False(backlog.Offer(4, ProfileTrigger.Seen, 14));
        Assert.True(backlog.Offer(1, ProfileTrigger.Captured, 15));
        Assert.Equal(4, backlog.Count);

        Assert.Equal([3, 1, 2, 4], Drain(backlog));
        Assert.Equal(4, backlog.InFlightCount);
        Assert.True(backlog.IsPending(3));
        Assert.False(backlog.Offer(3, ProfileTrigger.Joined, 20));

        backlog.Completed(3);
        backlog.Failed(1);
        Assert.True(backlog.IsKnown(3));
        Assert.False(backlog.Offer(3, ProfileTrigger.Joined, 21));
        Assert.True(backlog.Offer(1, ProfileTrigger.Seen, 22));
        backlog.Forget(3);
        Assert.True(backlog.Offer(3, ProfileTrigger.Seen, 23));
    }

    [Fact]
    public void Seeded_pawns_and_a_full_backlog_refuse_offers()
    {
        var backlog = new ProfileBacklog(capacity: 2);
        backlog.Seed([7, 8]);
        Assert.False(backlog.Offer(7, ProfileTrigger.Joined, 1));
        Assert.True(backlog.Offer(1, ProfileTrigger.Arrived, 1));
        Assert.True(backlog.Offer(2, ProfileTrigger.Seen, 2));
        Assert.False(backlog.Offer(3, ProfileTrigger.Seen, 3));
        Assert.True(backlog.Offer(4, ProfileTrigger.Named, 4));
        Assert.Equal(2, backlog.Count);
        Assert.Equal([4, 1], Drain(backlog));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ProfileBacklog(0));
    }

    private static List<int> Drain(ProfileBacklog backlog)
    {
        var taken = new List<int>();
        while (backlog.Take() is { } request) taken.Add(request.Pawn);
        return taken;
    }
}

public class ProfileRowTests
{
    [Fact]
    public void Persona_round_trips_in_snake_case()
    {
        var persona = PersonaOf.Plain("calm", "terse", "wary", "a quiet room", "fire", "counts the doors", ProfileSource.Player, 9);
        var json = persona.ToJson();
        Assert.Equal("{\"temperament\":\"calm\",\"speech\":\"terse\",\"outlook\":\"wary\",\"wants\":[{\"text\":\"a quiet room\"}],\"fears\":[{\"text\":\"fire\"}],\"habit\":{\"text\":\"counts the doors\"},\"secret\":\"\",\"source\":\"Player\",\"tick\":9}", json);
        Assert.Equal(persona, Persona.FromJson(json));
        Assert.Null(Persona.FromJson("not json"));
        Assert.Equal("persona", Persona.Kind);
        Assert.Equal("12", Persona.Key(12));
    }

    [Fact]
    public void Persona_slots_are_cut_to_their_caps()
    {
        var long60 = string.Join(' ', Enumerable.Repeat("longword", 12));
        var clipped = PersonaOf.Plain("extraordinarily", "terse", "wary", long60, "fire", "  hums   softly ").Clipped();
        Assert.True(clipped.Temperament.Length <= ProfileLimits.MaxPersonaWord);
        Assert.True(clipped.Wants[0].Text.Length <= ProfileLimits.MaxPersonaPhrase);
        Assert.EndsWith("longword", clipped.Wants[0].Text, StringComparison.Ordinal);
        Assert.Equal("hums softly", clipped.Habit.Text);
    }

    [Fact]
    public void Origin_round_trips_and_names_the_part_for_each_slot()
    {
        var origin = new PawnOrigin("Ana was born in a cave and grew up there.", "Ana was born in a cave.", null, ProfileSource.Model, 5);
        Assert.Equal("{\"text\":\"Ana was born in a cave and grew up there.\",\"childhood\":\"Ana was born in a cave.\",\"source\":\"Model\",\"tick\":5}", origin.ToJson());
        Assert.Equal(origin, PawnOrigin.FromJson(origin.ToJson()));
        Assert.True(origin.HasParts);
        Assert.Equal("Ana was born in a cave.", origin.For(adulthood: false));
        Assert.Null(origin.For(adulthood: true));
        Assert.Equal("origin", PawnOrigin.Kind);
        var unsplit = new PawnOrigin("Ana was born in a cave.");
        Assert.False(unsplit.HasParts);
        Assert.Null(unsplit.For(adulthood: false));
        var clipped = new PawnOrigin(new string('o', ProfileLimits.MaxOrigin + 100), new string('a', ProfileLimits.MaxOriginPart + 50), "  ").Clipped();
        Assert.Equal(ProfileLimits.MaxOrigin, clipped.Text.Length);
        Assert.Equal(ProfileLimits.MaxOriginPart, clipped.Childhood!.Length);
        Assert.Null(clipped.Adulthood);
    }

    [Fact]
    public void An_edited_origin_keeps_its_old_parts_marked_stale_until_the_split()
    {
        var split = new PawnOrigin("Ana was born in a cave.", "Ana grew up in a cave.", "She hunted.", ProfileSource.Model, 5);
        Assert.False(split.NeedsSplit);

        var edited = split.Edited("Ana was born on a boat.", 9, SupportedLanguage.German);
        Assert.Equal(new PawnOrigin("Ana was born on a boat.", "Ana grew up in a cave.", "She hunted.", ProfileSource.Player, 9, PartsStale: true, Language: SupportedLanguage.German), edited);
        Assert.True(edited.NeedsSplit);
        Assert.Equal("Ana grew up in a cave.", edited.For(adulthood: false));
        Assert.Contains("\"parts_stale\":true", edited.ToJson(), StringComparison.Ordinal);
        Assert.Equal(edited, PawnOrigin.FromJson(edited.ToJson()));

        var unsplit = new PawnOrigin("Ana was born in a cave.").Edited("Ana was born on a boat.", 9, SupportedLanguage.English);
        Assert.False(unsplit.PartsStale);
        Assert.True(unsplit.NeedsSplit);
    }

    [Fact]
    public void A_two_part_origin_row_reads_with_its_parts_joined_as_the_text()
    {
        var old = PawnOrigin.FromJson("{\"childhood\":\"Whale grew up wild.\",\"adulthood\":\"He cooked.\",\"source\":\"Model\",\"tick\":9}");
        Assert.Equal(new PawnOrigin("Whale grew up wild. He cooked.", "Whale grew up wild.", "He cooked.", ProfileSource.Model, 9), old);
        Assert.Equal("Whale grew up wild.", PawnOrigin.FromJson("{\"childhood\":\"Whale grew up wild.\",\"adulthood\":null}")!.Text);
    }

    [Fact]
    public void Saga_and_view_rows_round_trip()
    {
        var saga = new PawnSaga([new SagaEntry(10, "Slew the thrumbo.", 44), new SagaEntry(20, "Lost an arm.")], ProfileSource.Player, 30);
        Assert.Equal(saga.ToJson(), PawnSaga.FromJson(saga.ToJson())!.ToJson());
        Assert.True(saga.Holds(44));
        Assert.False(saga.Holds(45));
        Assert.Equal("saga", PawnSaga.Kind);
        Assert.Equal("{\"vanilla\":true}", new ProfileView(Vanilla: true).ToJson());
        Assert.True(ProfileView.FromJson("{\"vanilla\":true}")!.Vanilla);
        Assert.Equal("profile_view", ProfileView.Kind);
    }

    [Fact]
    public void Profile_rows_name_their_source()
    {
        var row = new ProfileRow("A tale.", ProfileSource.Player, 500);
        Assert.Equal("{\"text\":\"A tale.\",\"source\":\"Player\",\"tick\":500}", row.ToJson());
        Assert.Equal(row, ProfileRow.FromJson(row.ToJson()));
        Assert.Equal("profile", ProfileRow.Kind);
        Assert.Equal("colony", ProfileRow.ColonyKey);
    }

    [Fact]
    public void Colony_seed_renders_and_round_trips()
    {
        var seed = new ColonySeed("Lost Tribe", "Five tribespeople.", "A tribe lost its home.", "A tribe lost its home.\nStart with 5 people.", "You flee.", "Cassandra Classic", "Strive to survive", "New Tribe", "Haven", "temperate forest", "spring", ["Ana", "Bo"], 0);
        Assert.Equal(seed.ToJson(), ColonySeed.FromJson(seed.ToJson())!.ToJson());
        Assert.Equal("""
            Scenario: Lost Tribe
            Summary: Five tribespeople.
            A tribe lost its home.
            Start with 5 people.
            Opening: You flee.
            Storyteller: Cassandra Classic, Strive to survive
            Faction: New Tribe, settled at Haven
            Land: temperate forest, arrived in spring
            Starting colonists: Ana, Bo

            """, seed.Render());
    }
}

public class MemoryVoiceTests
{
    [Theory]
    [InlineData("harmed me", PawnGender.Male, "harmed him")]
    [InlineData("harmed me", PawnGender.Female, "harmed her")]
    [InlineData("my brother Treseapeco lost", PawnGender.Male, "his brother Treseapeco lost")]
    [InlineData("my friend Zebra died", PawnGender.Female, "her friend Zebra died")]
    [InlineData("I butchered humanlike", PawnGender.Male, "he butchered humanlike")]
    [InlineData("rescued me", PawnGender.None, "rescued them")]
    [InlineData("botched my surgery", PawnGender.Male, "botched his surgery")]
    [InlineData("used drug", PawnGender.Male, "'used drug'")]
    [InlineData("insulted", PawnGender.Female, "'insulted'")]
    [InlineData("chitchat", PawnGender.Male, "'chitchat'")]
    [InlineData("minor passion for my work", PawnGender.Male, "minor passion for his work")]
    public void Labels_read_in_the_third_person_or_quoted(string label, PawnGender gender, string expected) =>
        Assert.Equal(expected, MemoryVoice.ThirdPerson(label, gender));
}

public class RecordRuleTests
{
    [Theory]
    [InlineData("Kills", false, 1, true)]
    [InlineData("DamageTaken", false, 7, true)]
    [InlineData("TimeAsColonistOrColonyAnimal", true, 1, true)]
    [InlineData("TimeAsPrisoner", true, 2500, true)]
    [InlineData("MessesCleaned", false, 42, false)]
    [InlineData("MessesCleaned", false, 100, true)]
    [InlineData("NutritionEaten", false, 4.5, false)]
    [InlineData("TimeHauling", true, 72_000, false)]
    [InlineData("TimeMining", true, 300_000, true)]
    [InlineData("TimeUnderRoof", true, 120_000, false)]
    [InlineData("Kills", false, 0, false)]
    public void Notable_records_stay_and_the_rest_need_a_high_count(string def, bool isTime, double value, bool kept) =>
        Assert.Equal(kept, RecordRule.Keep(def, isTime, value));
}

// Every string the game hands back wrapped in its rich-text tags, the way a pawn's name arrives in rendered prose.
public sealed class TaggedResolver(IProfileResolver inner) : IProfileResolver
{
    private static string Tag(string text) => "<color=#D09B61FF>" + text + "</color>";

    private static string? TagOrNull(string? text) => text is null ? null : Tag(text);

    public ProfileSubject Subject => inner.Subject;
    public IReadOnlyList<ResolvedRecordDef> RecordDefs => inner.RecordDefs;
    public ResolvedPawn? Pawn(string loadId) => inner.Pawn(loadId) is { } p ? p with { FullName = Tag(p.FullName), ShortName = Tag(p.ShortName), Race = TagOrNull(p.Race), Faction = p.Faction is { } f ? f with { Name = Tag(f.Name) } : null } : null;
    public ResolvedPawn? CorpseOf(int thingIdNumber) => inner.CorpseOf(thingIdNumber);
    public ResolvedPawn? Attacker(string logEntryId) => inner.Attacker(logEntryId);
    public ResolvedFaction? Faction(string loadId) => inner.Faction(loadId) is { } f ? f with { Name = Tag(f.Name), Kind = Tag(f.Kind) } : null;
    public ResolvedIdeo? Ideo(string loadId) => inner.Ideo(loadId);
    public string? Precept(string loadId) => inner.Precept(loadId);
    public ResolvedRecord? RelationshipRecord(string loadId) => inner.RelationshipRecord(loadId);
    public string? Label(DefKind kind, string defName) => inner.Label(kind, defName);
    public string? Relation(string defName, PawnGender otherGender) => inner.Relation(defName, otherGender);
    public ResolvedBackstory? Backstory(string defName) => inner.Backstory(defName) is { } b ? new ResolvedBackstory(Tag(b.Title), b.Description.Replace(Subject.ShortName, Tag(Subject.ShortName), StringComparison.Ordinal)) : null;
    public ResolvedTrait? Trait(string defName, int degree) => inner.Trait(defName, degree) is { } t ? new ResolvedTrait(Tag(t.Label), Tag(t.Description)) : null;
    public ResolvedHediff? Hediff(string defName, double severity) => inner.Hediff(defName, severity) is { } h ? h with { Label = Tag(h.Label), Stage = TagOrNull(h.Stage) } : null;
    public string? BodyPart(string bodyDef, int index) => inner.BodyPart(bodyDef, index);
    public ResolvedThought? Thought(string defName) => inner.Thought(defName) is { } t ? t with { Label = Tag(t.Label) } : null;
    public ResolvedSkill? Skill(string defName) => inner.Skill(defName);
    public ResolvedItem? Item(string defName, string? stuffDef) => inner.Item(defName, stuffDef) is { } i ? i with { Label = Tag(i.Label) } : null;
    public ResolvedGene? Gene(string defName) => inner.Gene(defName);
}

public class TagStrippingTests
{
    [Fact]
    public void No_rich_text_tag_survives_any_stage()
    {
        var views = ProfilePipeline.Run(ProfileFixture.Xml("Cheda"), new TaggedResolver(new ProfileFixture(ProfileFixture.Cheda)));
        foreach (var text in new[] { views.CleanText, views.DigestText, views.DraftText })
        {
            Assert.DoesNotContain("<color", text, StringComparison.Ordinal);
            Assert.DoesNotContain("</", text, StringComparison.Ordinal);
            Assert.DoesNotContain("<", text, StringComparison.Ordinal);
        }
        Assert.Contains("childhood: sole survivor: Cheda's entire tribe was wiped out", views.CleanText, StringComparison.Ordinal);
        Assert.Contains("- Légua Tolcroi: a fellow colonist, dead\n", views.CleanText, StringComparison.Ordinal);
        Assert.Contains("- item: cloth tribalwear (normal)\n", views.CleanText, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("<color=#D09B61FF>Morg</color> grew up", "Morg grew up")]
    [InlineData("(*Pawn_Human711)Cheda(/Pawn_Human711) slammed", "Cheda slammed")]
    [InlineData("  <b>bold</b>  ", "bold")]
    [InlineData("<color=red></color>", null)]
    public void Plain_strips_the_games_tag_forms(string tagged, string? expected) => Assert.Equal(expected, ProfileClean.Plain(tagged));
}

public class ProfileRetriesTests
{
    private static readonly DateTime Start = new(2026, 10, 16, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void A_failed_pawn_waits_one_five_and_fifteen_minutes_then_is_given_up()
    {
        var retries = new ProfileRetries();
        var retry = new ProfileRetry(7, ProfileTrigger.Joined, SplitOnly: false);
        var now = Start;
        foreach (var minutes in new[] { 1, 5, 15 })
        {
            Assert.Equal(TimeSpan.FromMinutes(minutes), retries.Failed(retry, now));
            Assert.True(retries.Holds(7, now));
            Assert.Empty(retries.Due(now.AddMinutes(minutes) - TimeSpan.FromSeconds(1)));
            now = now.AddMinutes(minutes);
            Assert.Equal([retry], retries.Due(now));
            Assert.False(retries.Holds(7, now));
            Assert.Empty(retries.Due(now));
        }

        Assert.Null(retries.Failed(retry, now));
        Assert.True(retries.GaveUp(7));
        Assert.True(retries.Holds(7, now.AddDays(1)));
        Assert.Empty(retries.Due(now.AddDays(1)));
    }

    [Fact]
    public void A_success_or_a_new_session_forgets_the_failures()
    {
        var retries = new ProfileRetries();
        var split = new ProfileRetry(3, ProfileTrigger.Seen, SplitOnly: true);
        _ = retries.Failed(split, Start);
        _ = retries.Failed(split, Start);
        retries.Succeeded(3);
        Assert.False(retries.Holds(3, Start));
        Assert.Equal(TimeSpan.FromMinutes(1), retries.Failed(split, Start));
        retries.Clear();
        Assert.False(retries.Holds(3, Start));
        Assert.False(retries.Holds(99, Start));
    }
}
