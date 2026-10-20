using AICore.Profiles;

namespace AICore.Tests;

public class ProfileEligibilityTests
{
    [Theory]
    [InlineData(true, null, true)] // any humanlike, flesh or not
    [InlineData(false, null, false)]
    [InlineData(true, false, false)] // a race that opts out
    [InlineData(false, true, true)] // a race that opts in
    public void Humanlikes_are_people_unless_their_race_says_otherwise(bool humanlike, bool? declared, bool expected) =>
        Assert.Equal(expected, ProfileEligibility.For(humanlike, declared));

    private static readonly BeginningFacts Met = new(
        ColonyChildBackstory: false, WholeLifeColonist: false, Grown: true, FreeColonist: true, Founder: false, Framed: true, OnHomeMap: true, JustJoined: true);

    [Fact]
    public void A_colony_child_or_a_whole_life_child_is_born_in_the_colony()
    {
        Assert.Equal(ColonyBeginning.Born, ColonyBeginnings.Of(Met with { ColonyChildBackstory = true, Grown = true }));
        Assert.Equal(ColonyBeginning.Born, ColonyBeginnings.Of(Met with { WholeLifeColonist = true, Grown = false }));
    }

    [Fact]
    public void A_grown_body_that_lived_its_whole_life_as_a_colonist_was_made()
    {
        // a creation station's android starts at age 0 with an adult's life stage, whatever the scope says
        Assert.Equal(ColonyBeginning.Made, ColonyBeginnings.Of(Met with { WholeLifeColonist = true, Grown = true }));
    }

    [Fact]
    public void A_fresh_colonist_nothing_brought_onto_a_home_map_was_made()
    {
        var unframed = Met with { Framed = false };
        Assert.Equal(ColonyBeginning.Made, ColonyBeginnings.Of(unframed));
        Assert.Equal(ColonyBeginning.None, ColonyBeginnings.Of(Met));
        Assert.Equal(ColonyBeginning.None, ColonyBeginnings.Of(unframed with { Founder = true }));
        Assert.Equal(ColonyBeginning.None, ColonyBeginnings.Of(unframed with { OnHomeMap = false }));
        Assert.Equal(ColonyBeginning.None, ColonyBeginnings.Of(unframed with { JustJoined = false }));
        Assert.Equal(ColonyBeginning.None, ColonyBeginnings.Of(unframed with { FreeColonist = false }));
    }

    [Fact]
    public void A_made_pawns_encounter_says_so_instead_of_a_meeting()
    {
        var made = new PawnEncounter(new EncounterWhere(EncounterPlace.Home, "Oakhaven", null, "temperate forest"), new EncounterHow(EncounterCause.Created), "New Hope", "android", 10);
        Assert.Equal("where: the colony's home, Oakhaven (temperate forest); how: made in the colony, not met, as an android of New Hope", made.Render());
        Assert.Equal(EncounterCause.Created, PawnEncounter.FromJson(made.ToJson())!.How.Cause);
    }
}
