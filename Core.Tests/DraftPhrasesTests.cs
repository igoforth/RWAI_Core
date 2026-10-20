using System.Reflection;
using AICore.Profiles;
using Xunit.Abstractions;

namespace AICore.Tests;

public class DraftPhrasesTests(ITestOutputHelper output)
{
    // A stand-in language: every frame becomes its property's name in full-width brackets with its placeholders, and
    // a gendered frame names its variant and ends in a full-width full stop, so whatever English is left in the text
    // came from the game's labels, never from a frame.
    private static T Marked<T>(T english) where T : class
    {
        var copy = (T)typeof(T).GetMethod("<Clone>$")!.Invoke(english, null)!;
        foreach (var property in typeof(T).GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.CanWrite))
        {
            var value = property.GetValue(english);
            object? marked = value switch
            {
                string frame => Mark(property.Name, frame, ""),
                Gendered g => new Gendered(Mark(property.Name + "男", g.Male, "。"), Mark(property.Name + "女", g.Female, "。"), Mark(property.Name + "他", g.Other, "。")),
                TimePhrases time => Marked(time),
                Func<string, string> => (Func<string, string>)DraftPhrases.Bare,
                _ => value,
            };
            property.SetValue(copy, marked);
        }
        return copy;
    }

    private static string Mark(string name, string frame, string end)
    {
        if (name == "ListSeparator") return "、";
        var placeholders = System.Text.RegularExpressions.Regex.Matches(frame, @"\{\d+\}").Select(m => m.Value);
        return "〔" + name + "〕" + string.Join("・", placeholders) + end;
    }

    private static readonly string[] EnglishFrameWords =
    [
        "called ", "-year-old", "joined", "As a child", "As an adult", "has the trait", "skills:", "incapable", "certainty",
        "known only by name", "is a colonist", "lives elsewhere", "days ago", "(minor passion)", "(major passion)", "hostile to the colony",
    ];

    [Theory]
    [InlineData("Cheda", ProfileFixture.Cheda, "男")]
    [InlineData("Lavexaga", ProfileFixture.Lavexaga, "男")]
    [InlineData("Lavivon", ProfileFixture.Lavivon, "女")]
    public void Substituted_phrases_write_every_sentence_of_the_origin_draft(string name, string id, string gender)
    {
        var views = ProfilePipeline.Run(ProfileFixture.Xml(name), new ProfileFixture(id));
        var origin = PawnDraft.RenderOrigin(views.Digest, Marked(DraftPhrases.English));
        output.WriteLine(origin);
        foreach (var word in EnglishFrameWords) Assert.DoesNotContain(word, origin, StringComparison.Ordinal);
        Assert.Contains("〔Identity", origin, StringComparison.Ordinal);
        Assert.Contains(gender + "〕", origin, StringComparison.Ordinal);
        Assert.Contains("〔Trait", origin, StringComparison.Ordinal);
        Assert.Contains("〔Skills" + gender + "〕", origin, StringComparison.Ordinal);
        // sentences after a full-width full stop take no space
        Assert.DoesNotContain("。 ", origin, StringComparison.Ordinal);
    }

    [Fact]
    public void The_family_and_the_time_go_through_the_phrases()
    {
        var views = ProfilePipeline.Run(ProfileFixture.Xml("Lavexaga"), new ProfileFixture(ProfileFixture.Lavexaga));
        var origin = PawnDraft.RenderOrigin(views.Digest, Marked(DraftPhrases.English));
        Assert.Contains("〔Family男〕mother・Basil 'BB' Batter・〔PredicateLivesElsewhereMember〕〔Faction〕Wi-Lom・rough pig union・〔StanceHostile〕。", origin, StringComparison.Ordinal);
        Assert.Contains("〔FamilyByName男〕father・Hummingbird。", origin, StringComparison.Ordinal);
        Assert.Contains("〔PredicateColonistAlive〕", origin, StringComparison.Ordinal);
        Assert.Contains("〔Ago〕〔Days〕2", origin, StringComparison.Ordinal);
    }

    [Fact]
    public void The_english_phrases_word_each_relative_as_the_clean_pass_does()
    {
        // every branch of the status: the draft computes the predicate from the resolved pawn, the dev tree keeps the
        // English status the clean pass stored, and in English the two read the same
        var factions = new ResolvedFaction?[] { null, new("Wi-Lom", "rough pig union", FactionStance.Hostile), new("Dolemaia", "outlander union", FactionStance.Ally), new("Neutrals", "traders", FactionStance.Neutral), new("New Tribe", "tribe", FactionStance.Player) };
        var checkedCount = 0;
        foreach (var humanlike in new[] { true, false })
        foreach (var race in new[] { null, "muffalo", "elephant" })
        foreach (var dead in new[] { true, false })
        foreach (var colonist in new[] { true, false })
        foreach (var colonyAnimal in new[] { true, false })
        foreach (var worldPawn in new[] { true, false })
        foreach (var faction in factions)
        foreach (var captor in new[] { null, "Filth Army" })
        foreach (var fellow in new[] { true, false })
        {
            var pawn = new ResolvedPawn("Thing_Human1", "Ana Bell", "Ana", PawnGender.Female, humanlike, race, dead, colonist, colonyAnimal, worldPawn, faction, captor, null);
            // the clean pass's English names the player's own stance only in a form no game state reaches
            if (humanlike && captor is null && !colonist && !(worldPawn && !dead) && faction is { Stance: FactionStance.Player } && !dead) continue;
            var person = new CleanPerson(pawn.LoadId, pawn, "mother", PeopleText.Status(pawn, fellow));
            Assert.Equal(person.Predicate(), DraftPhrases.English.Predicate(pawn, fellow));
            checkedCount++;
        }
        Assert.True(checkedCount > 500);
    }

    [Fact]
    public void A_gendered_frame_picks_by_gender()
    {
        var trait = DraftPhrases.English.TraitBare;
        Assert.Equal("He has the trait {0}.", trait.For(PawnGender.Male));
        Assert.Equal("She has the trait {0}.", trait.For(PawnGender.Female));
        Assert.Equal("They have the trait {0}.", trait.For(PawnGender.None));
    }

    [Fact]
    public void English_puts_its_article_before_a_noun_and_other_languages_leave_it_bare()
    {
        Assert.Equal("a scavenger", DraftPhrases.EnglishArticle("scavenger"));
        Assert.Equal("an urbworld urchin", DraftPhrases.EnglishArticle("urbworld urchin"));
        Assert.Equal("拾荒者", DraftPhrases.Bare("拾荒者"));
    }

    private static readonly TimePhrases Chinese = new()
    {
        LessThanHour = "不到一小时",
        LessThanHourAgo = "不到一小时前",
        Hour = "一小时",
        Hours = "{0}小时",
        Day = "一天",
        Days = "{0}天",
        Year = "一年",
        Years = "{0}年",
        Combined = "{0}{1}",
        Ago = "{0}前",
    };

    [Theory]
    [InlineData(0, "不到一小时前")]
    [InlineData(2_500, "一小时前")]
    [InlineData(13_800, "6小时前")]
    [InlineData(1_830_000, "31天前")]
    [InlineData(3_600_000, "一年前")]
    [InlineData(4_320_000, "一年12天前")]
    [InlineData(7_260_000, "2年一天前")]
    public void Time_phrases_write_the_periods(long ticks, string expected) => Assert.Equal(expected, GameTime.Ago(ticks, Chinese));

    [Fact]
    public void Time_phrases_write_ages_and_spans()
    {
        Assert.Equal("39年10天", GameTime.Age(141_059_602, Chinese));
        Assert.Equal("25天", GameTime.Age(1_500_000, Chinese));
        Assert.Equal("不到一小时", GameTime.Span(100, Chinese));
    }

    [Fact]
    public void The_encounter_line_goes_through_its_phrases()
    {
        var raid = new PawnEncounter(
            new EncounterWhere(EncounterPlace.Site, "Bandit camp", "Iron Bloods", "boreal forest", 77),
            new EncounterHow(EncounterCause.Incident, "RaidEnemy", "raid (enemy)", "Iron Bloods", "immediate attack", "edge walk-in", "Raid", "Pirates have arrived."),
            "Iron Bloods",
            "pirate gunner",
            90_000);
        var chinese = new EncounterPhrases
        {
            Article = DraftPhrases.Bare,
            ListSeparator = "，",
            Line = "地点：{0}；经过：{1}",
            LineWithLetter = "地点：{0}；经过：{1}；信件：{2}",
            LetterTitled = "{0}：{1}",
            Site = "一处地点",
            PlaceLabel = "{0}，{1}",
            PlaceFaction = "{0}，属于{1}",
            PlaceBiome = "{0}（{1}）",
            IncidentBy = "{0}，由{1}发起",
            IncidentDetails = "{0}（{1}）",
            AsKindOf = "{0}，身份是{2}的{1}",
            Met = "相遇",
            World = "不在任何地图上",
            AsStranger = "{0}，一个无派系的陌生人",
        };
        Assert.Equal(
            "地点：一处地点，Bandit camp，属于Iron Bloods（boreal forest）；经过：raid (enemy)，由Iron Bloods发起（immediate attack，edge walk-in），身份是Iron Bloods的pirate gunner；信件：Raid：Pirates have arrived.",
            raid.Render(chinese));
        var stranger = new PawnEncounter(new EncounterWhere(EncounterPlace.World), EncounterHow.Unknown, null, null, 1);
        Assert.Equal("地点：不在任何地图上；经过：相遇，一个无派系的陌生人", stranger.Render(chinese));
    }

    [Fact]
    public void Every_encounter_frame_can_be_replaced()
    {
        var marked = Marked(EncounterPhrases.English);
        var founder = new PawnEncounter(new EncounterWhere(EncounterPlace.Home, "Oakhaven", null, "temperate forest"), new EncounterHow(EncounterCause.Start, Label: "Crashlanded", Letter: "The ship broke apart."), "New Tribe", "colonist", 1);
        var quest = new PawnEncounter(new EncounterWhere(EncounterPlace.Settlement, "Kaltrop", "the Union"), new EncounterHow(EncounterCause.Quest, Label: "The prisoner", Faction: "the Union"), "the Union", null, 1);
        var made = new PawnEncounter(new EncounterWhere(EncounterPlace.Home, "Oakhaven"), new EncounterHow(EncounterCause.Created), "New Tribe", "android", 1);
        foreach (var line in new[] { founder.Render(marked), quest.Render(marked), made.Render(marked) })
        {
            output.WriteLine(line);
            foreach (var word in new[] { "where:", "how:", "letter:", "founders", "scenario", "the quest", "colony's home", "a settlement", " as ", "stranger", "made in the colony" })
                Assert.DoesNotContain(word, line, StringComparison.Ordinal);
        }
    }
}
