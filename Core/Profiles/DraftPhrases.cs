namespace AICore.Profiles;

// One frame per gender of the person a sentence is about, so a language writes each as a whole sentence ("Er hat"
// and "Sie hat", "39-jähriger Mann" and "39-jährige Frau") instead of gluing a pronoun or a noun into it. Other is a
// pawn with no gender.
public sealed record Gendered(string Male, string Female, string Other)
{
    public string For(PawnGender gender) => gender switch
    {
        PawnGender.Male => Male,
        PawnGender.Female => Female,
        _ => Other,
    };
}

// The periods GameTime writes, as frames in the game's language: {0} of Hours, Days and Years is the count, Combined
// joins a number of years ({0}) and the days left over ({1}), and Ago frames a period ({0}).
public sealed record TimePhrases
{
    public static TimePhrases English { get; } = new();

    public string LessThanHour { get; init; } = "less than an hour";
    public string LessThanHourAgo { get; init; } = "less than an hour ago";
    public string Hour { get; init; } = "an hour";
    public string Hours { get; init; } = "{0} hours";
    public string Day { get; init; } = "a day";
    public string Days { get; init; } = "{0} days";
    public string Year { get; init; } = "a year";
    public string Years { get; init; } = "{0} years";
    public string Combined { get; init; } = "{0} and {1}";
    public string Ago { get; init; } = "{0} ago";
}

// The sentences of the origin draft (PawnDraft.RenderOrigin), the pawn's record before the colony that the origin
// job reads, so the whole prompt is in the game's language: AICore fills one from its RWAI_Draft* keys and the
// defaults are the English ones. Every frame is a whole sentence or a whole clause; game labels (names, titles,
// traits, skills, relations, factions) arrive already in the game's language and only fill the placeholders.
//
// Article: English sets an indefinite article before a game noun ("a scavenger", "an elder") where a sentence needs
// one, which no frame can carry because the article depends on the noun. The English frames therefore take the noun
// with its article ({n} is "a scavenger"), and Article is the English rule; another language's frames carry whatever
// their grammar puts around a bare noun, and AICore sets Article to leave the noun as it is.
public sealed record DraftPhrases
{
    public static DraftPhrases English { get; } = new();

    public Func<string, string> Article { get; init; } = EnglishArticle;

    public TimePhrases Time { get; init; } = TimePhrases.English;

    // The opening sentence. {0} full name, {1} short name, {2} age in years, then for a colonist {3} the colony and
    // {4} how long ago the pawn joined (Time.Ago), for a member of a faction {3} the faction (Faction or FactionPlayer).
    public Gendered IdentityColonist { get; init; } = new(
        "{0}, called {1}, is a {2}-year-old man who joined {3} {4}.",
        "{0}, called {1}, is a {2}-year-old woman who joined {3} {4}.",
        "{0}, called {1}, is a {2}-year-old person who joined {3} {4}.");

    public Gendered IdentityMember { get; init; } = new(
        "{0}, called {1}, is a {2}-year-old man of {3}.",
        "{0}, called {1}, is a {2}-year-old woman of {3}.",
        "{0}, called {1}, is a {2}-year-old person of {3}.");

    public Gendered Identity { get; init; } = new(
        "{0}, called {1}, is a {2}-year-old man.",
        "{0}, called {1}, is a {2}-year-old woman.",
        "{0}, called {1}, is a {2}-year-old person.");

    // The backstories. ChildhoodJoined: {0} the colony, {1} the childhood's title (with Article), {2} its description,
    // which ends its own sentence. Childhood and Adulthood: {0} the title, {1} the description.
    public Gendered ChildhoodJoined { get; init; } = new(
        "Before he joined {0}, as a child he was {1}: {2}",
        "Before she joined {0}, as a child she was {1}: {2}",
        "Before they joined {0}, as a child they were {1}: {2}");

    public Gendered Childhood { get; init; } = new(
        "As a child he was {0}: {1}",
        "As a child she was {0}: {1}",
        "As a child they were {0}: {1}");

    public Gendered Adulthood { get; init; } = new(
        "As an adult he was {0}: {1}",
        "As an adult she was {0}: {1}",
        "As an adult they were {0}: {1}");

    // A close relative, by the subject's gender. {0} the relation ("mother"), {1} the relative's name, {2} where the
    // relative stands now (one of the Predicate frames).
    public Gendered Family { get; init; } = new("His {0}, {1}, {2}.", "Her {0}, {1}, {2}.", "Their {0}, {1}, {2}.");

    // A relative the game knows only by name. {0} the relation, {1} the name.
    public Gendered FamilyByName { get; init; } = new(
        "His {0}, {1}, is known only by name.",
        "Her {0}, {1}, is known only by name.",
        "Their {0}, {1}, is known only by name.");

    // The relation word when the game gives none.
    public string Relative { get; init; } = "relative";

    // {0} the trait's label, {1} its description, which ends its own sentence.
    public Gendered Trait { get; init; } = new("He has the trait {0}: {1}", "She has the trait {0}: {1}", "They have the trait {0}: {1}");

    public Gendered TraitBare { get; init; } = new("He has the trait {0}.", "She has the trait {0}.", "They have the trait {0}.");

    // {0} the skills, each a Skill frame, joined by ListSeparator.
    public Gendered Skills { get; init; } = new("His skills: {0}.", "Her skills: {0}.", "Their skills: {0}.");

    // One skill: {0} its label, {1} its level.
    public string Skill { get; init; } = "{0} {1}";
    public string SkillMinor { get; init; } = "{0} {1} (minor passion)";
    public string SkillMajor { get; init; } = "{0} {1} (major passion)";
    public string SkillDisabled { get; init; } = "{0} {1} (disabled)";
    public string SkillMinorDisabled { get; init; } = "{0} {1} (minor passion) (disabled)";
    public string SkillMajorDisabled { get; init; } = "{0} {1} (major passion) (disabled)";

    // {0} the kinds of work, joined by ListSeparator.
    public Gendered Incapable { get; init; } = new("He is incapable of {0} work.", "She is incapable of {0} work.", "They are incapable of {0} work.");

    // {0} the belief (Belief's name or BeliefMemes), {1} the certainty (Percent).
    public Gendered Belief { get; init; } = new(
        "He follows the {0} with {1} certainty.",
        "She follows the {0} with {1} certainty.",
        "They follow the {0} with {1} certainty.");

    // {0} the belief's name, {1} its memes joined by ListSeparator.
    public string BeliefMemes { get; init; } = "{0} ({1})";

    public string Percent { get; init; } = "{0}%";

    public string ListSeparator { get; init; } = ", ";

    // A faction: {0} its name, {1} its kind, {2} its stance (a Stance phrase). FactionPlayer: {0} the player's faction.
    public string Faction { get; init; } = "{0} ({1}, {2})";
    public string FactionPlayer { get; init; } = "{0} (the player's faction)";
    public string StanceHostile { get; init; } = "hostile to the colony";
    public string StanceAllied { get; init; } = "allied to the colony";
    public string StanceNeutral { get; init; } = "neutral to the colony";
    public string StancePlayer { get; init; } = "the player's faction";

    // Where a relative stands now, the end of a Family sentence. An animal: {0} its race (with Article) or AnAnimal.
    public string AnAnimal { get; init; } = "an animal";
    public string PredicateAnimal { get; init; } = "is {0}";
    public string PredicateAnimalDead { get; init; } = "is {0}, dead";
    public string PredicateColonyAnimal { get; init; } = "is {0}, a colony animal";
    public string PredicateColonyAnimalDead { get; init; } = "is {0}, a colony animal, dead";

    // {0} the faction that kidnapped the relative.
    public string PredicateKidnappedAlive { get; init; } = "was kidnapped by {0} and is alive";
    public string PredicateKidnappedDead { get; init; } = "was kidnapped by {0} and is dead";

    // Fellow: the subject is a colonist too.
    public string PredicateFellowColonistAlive { get; init; } = "is a fellow colonist, alive";
    public string PredicateFellowColonistDead { get; init; } = "is a fellow colonist, dead";
    public string PredicateColonistAlive { get; init; } = "is a colonist, alive";
    public string PredicateColonistDead { get; init; } = "is a colonist, dead";

    // A relative the world keeps away from the colony; with a faction other than the player's, {0} is that faction
    // (the Faction frame).
    public string PredicateLivesElsewhere { get; init; } = "lives elsewhere";
    public string PredicateLivesElsewhereMember { get; init; } = "lives elsewhere, a member of {0}";
    public string PredicateWhereaboutsUnknown { get; init; } = "is alive, whereabouts unknown";

    // {0} the faction (the Faction frame).
    public string PredicateAliveMember { get; init; } = "is alive, a member of {0}";

    // {0} the faction's name, {1} its kind.
    public string PredicateDeadMember { get; init; } = "is dead, was a member of {0} ({1})";
    public string PredicateAlive { get; init; } = "is alive";
    public string PredicateDead { get; init; } = "is dead";

    public string Stance(FactionStance stance) => stance switch
    {
        FactionStance.Hostile => StanceHostile,
        FactionStance.Ally => StanceAllied,
        FactionStance.Neutral => StanceNeutral,
        _ => StancePlayer,
    };

    public string Describe(ResolvedFaction faction)
    {
        ArgumentNullException.ThrowIfNull(faction);
        return faction.Stance == FactionStance.Player
            ? TextFrame.Format(FactionPlayer, faction.Name)
            : TextFrame.Format(Faction, faction.Name, faction.Kind, Stance(faction.Stance));
    }

    // Where a relative stands now, from the subject's side of the colony line: the forms PeopleText.Status and
    // CleanPerson.Predicate give in English, from the resolved pawn rather than the English text the clean pass stored.
    public string Predicate(ResolvedPawn pawn, bool subjectIsColonist)
    {
        ArgumentNullException.ThrowIfNull(pawn);
        if (pawn.KidnappedBy is { } captor) return TextFrame.Format(pawn.Dead ? PredicateKidnappedDead : PredicateKidnappedAlive, captor);
        if (!pawn.Humanlike)
        {
            var animal = pawn.Race is { } race ? Article(race) : AnAnimal;
            var frame = (pawn.ColonyAnimal, pawn.Dead) switch
            {
                (true, true) => PredicateColonyAnimalDead,
                (true, false) => PredicateColonyAnimal,
                (false, true) => PredicateAnimalDead,
                _ => PredicateAnimal,
            };
            return TextFrame.Format(frame, animal);
        }
        if (pawn.Colonist)
        {
            return (subjectIsColonist, pawn.Dead) switch
            {
                (true, true) => PredicateFellowColonistDead,
                (true, false) => PredicateFellowColonistAlive,
                (false, true) => PredicateColonistDead,
                _ => PredicateColonistAlive,
            };
        }
        if (pawn.WorldPawn && !pawn.Dead)
        {
            return pawn.Faction switch
            {
                { Stance: FactionStance.Player } => PredicateLivesElsewhere,
                { } other => TextFrame.Format(PredicateLivesElsewhereMember, Describe(other)),
                null => PredicateWhereaboutsUnknown,
            };
        }
        if (pawn.Faction is { } faction)
        {
            return pawn.Dead
                ? TextFrame.Format(PredicateDeadMember, faction.Name, faction.Kind)
                : TextFrame.Format(PredicateAliveMember, Describe(faction));
        }
        return pawn.Dead ? PredicateDead : PredicateAlive;
    }

    public string SkillLine(CleanSkill skill)
    {
        ArgumentNullException.ThrowIfNull(skill);
        var frame = (skill.Passion, skill.Disabled) switch
        {
            ("minor", true) => SkillMinorDisabled,
            ("major", true) => SkillMajorDisabled,
            ("minor", false) => SkillMinor,
            ("major", false) => SkillMajor,
            (_, true) => SkillDisabled,
            _ => Skill,
        };
        return TextFrame.Format(frame, skill.Label, skill.Level);
    }

    public string BeliefLine(CleanBelief belief)
    {
        ArgumentNullException.ThrowIfNull(belief);
        return belief.Memes.Count == 0 ? belief.Name : TextFrame.Format(BeliefMemes, belief.Name, string.Join(ListSeparator, belief.Memes));
    }

    // "a scavenger", "an elder": the English article before a noun.
    public static string EnglishArticle(string noun)
    {
        ArgumentNullException.ThrowIfNull(noun);
        return PeopleText.Article(noun) + noun;
    }

    // A noun as it stands, for a language whose frames carry their own articles.
    public static string Bare(string noun) => noun;
}
