using System.Globalization;

namespace AICore.Profiles;

// The clean representation: the serializer's tree with ids, defs and ticks resolved, defaults restored and the
// engine's bookkeeping dropped (the lab's "clean" variant, 63% fewer tokens than the raw conversion). It is a
// structured model so the digest and the draft can be built from it without parsing text; ToTree gives the
// serializer-shaped key/value form.
public sealed record CleanPawn(
    ProfileSubject Subject,
    ResolvedFaction? Faction,
    string? StatusLine,
    IReadOnlyList<CleanPerson> People,
    string? MentalState,
    string? Inspiration,
    string? Job,
    IReadOnlyList<CleanItem> Apparel,
    IReadOnlyList<CleanItem> Equipment,
    IReadOnlyList<CleanItem> Inventory,
    IReadOnlyList<CleanTrait> Traits,
    string? FavoriteColor,
    string? BirthLastName,
    CleanBackstory? Childhood,
    CleanBackstory? Adulthood,
    string Age,
    string? ChronologicalAge,
    string? HealthState,
    IReadOnlyList<CleanHediff> Hediffs,
    IReadOnlyList<CleanRecord> Records,
    IReadOnlyList<CleanNeed> Needs,
    IReadOnlyList<CleanMemory> Memories,
    IReadOnlyList<CleanRelation> Relations,
    IReadOnlyList<CleanSkill> Skills,
    CleanBelief? Belief,
    IReadOnlyList<string> Titles,
    IReadOnlyList<CleanStyle> Style,
    string? Xenotype,
    IReadOnlyList<string> Genes,
    IReadOnlyList<ReflectedNode> Extras)
{
    public CleanPerson? Person(string? loadId) => loadId is null ? null : People.FirstOrDefault(p => string.Equals(p.LoadId, loadId, StringComparison.Ordinal));

    // The serializer-shaped tree: top-level sections keep the serializer's names, values are the resolved ones.
    public ReflectedNode ToTree()
    {
        var sections = new List<ReflectedNode>
        {
            ReflectedNode.Leaf("name", Subject.FullName + " (called " + Subject.ShortName + ")"),
            ReflectedNode.Leaf("gender", Pronouns.GenderLabel(Subject.Gender)),
        };
        if (Faction is { } faction) sections.Add(ReflectedNode.Leaf("faction", PeopleText.Describe(faction)));
        if (StatusLine is { } status) sections.Add(ReflectedNode.Leaf("status", status));
        if (People.Count > 0) sections.Add(ReflectedNode.Branch("people", People.Select(p => ReflectedNode.Item(p.Line()))));
        if (MentalState is not null || Inspiration is not null)
        {
            var mind = new List<ReflectedNode>();
            if (MentalState is { } state) mind.Add(ReflectedNode.Leaf("mentalState", state));
            if (Inspiration is { } inspiration) mind.Add(ReflectedNode.Leaf("inspiration", inspiration));
            sections.Add(ReflectedNode.Branch("mindState", mind));
        }
        if (Job is { } job) sections.Add(ReflectedNode.Leaf("job", job));
        AddItems(sections, "apparel", Apparel);
        AddItems(sections, "equipment", Equipment);
        AddItems(sections, "inventory", Inventory);
        sections.Add(StoryNode());
        sections.Add(AgeNode());
        sections.Add(HealthNode());
        if (Records.Count > 0) sections.Add(ReflectedNode.Branch("records", Records.Select(r => ReflectedNode.Leaf(r.Label, r.Value))));
        sections.Add(NeedsNode());
        if (Relations.Count > 0) sections.Add(ReflectedNode.Branch("social", ReflectedNode.Branch("relations", Relations.Select(r => ReflectedNode.Item(r.Line())))));
        sections.Add(SkillsNode());
        if (Belief is { } belief)
        {
            sections.Add(ReflectedNode.Branch("ideo",
                ReflectedNode.Leaf("ideoligion", belief.Line()),
                ReflectedNode.Leaf("certainty", Percent(belief.CertaintyPercent))));
        }
        if (Titles.Count > 0) sections.Add(ReflectedNode.Branch("royalty", ReflectedNode.Branch("titles", Titles.Select(ReflectedNode.Item))));
        if (Style.Count > 0) sections.Add(ReflectedNode.Branch("style", Style.Select(s => ReflectedNode.Leaf(s.Slot, s.Label))));
        if (Xenotype is not null || Genes.Count > 0)
        {
            var genes = new List<ReflectedNode>();
            if (Xenotype is { } xenotype) genes.Add(ReflectedNode.Leaf("xenotype", xenotype));
            if (Genes.Count > 0) genes.Add(ReflectedNode.Branch("genes", Genes.Select(ReflectedNode.Item)));
            sections.Add(ReflectedNode.Branch("genes", genes));
        }
        sections.AddRange(Extras);
        return ReflectedNode.Branch("pawn", sections);
    }

    private static void AddItems(List<ReflectedNode> sections, string name, IReadOnlyList<CleanItem> items)
    {
        if (items.Count == 0) return;
        sections.Add(ReflectedNode.Branch(name, items.Select(i => ReflectedNode.Item(
            ReflectedNode.Leaf("item", i.Headline),
            ReflectedNode.Leaf("hitPoints", i.HitPointsLine())))));
    }

    private ReflectedNode StoryNode()
    {
        var story = new List<ReflectedNode>();
        if (Traits.Count > 0) story.Add(ReflectedNode.Branch("traits", Traits.Select(t => ReflectedNode.Item(t.Label + ": " + t.Description))));
        if (BirthLastName is { } birth) story.Add(ReflectedNode.Leaf("birthLastName", birth));
        if (FavoriteColor is { } color) story.Add(ReflectedNode.Leaf("favoriteColor", color));
        if (Childhood is { } childhood) story.Add(ReflectedNode.Leaf("childhood", childhood.Line()));
        if (Adulthood is { } adulthood) story.Add(ReflectedNode.Leaf("adulthood", adulthood.Line()));
        return ReflectedNode.Branch("story", story);
    }

    private ReflectedNode AgeNode()
    {
        var age = new List<ReflectedNode> { ReflectedNode.Leaf("age", Age) };
        if (ChronologicalAge is { } chronological) age.Add(ReflectedNode.Leaf("chronologicalAge", chronological));
        return ReflectedNode.Branch("ageTracker", age);
    }

    private ReflectedNode HealthNode()
    {
        var health = new List<ReflectedNode>();
        if (HealthState is { } state) health.Add(ReflectedNode.Leaf("healthState", state));
        if (Hediffs.Count > 0) health.Add(ReflectedNode.Branch("hediffs", Hediffs.Select(h => ReflectedNode.Item(h.Lines()))));
        return ReflectedNode.Branch("healthTracker", health);
    }

    private ReflectedNode NeedsNode()
    {
        var needs = new List<ReflectedNode>();
        foreach (var need in Needs)
        {
            if (need.Mood && Memories.Count > 0)
            {
                needs.Add(ReflectedNode.Branch(need.Label,
                    ReflectedNode.Leaf("level", Percent(need.Percent)),
                    ReflectedNode.Branch("memories", Memories.Select(m => ReflectedNode.Item(m.Lines())))));
            }
            else
            {
                needs.Add(ReflectedNode.Leaf(need.Label, Percent(need.Percent)));
            }
        }
        return ReflectedNode.Branch("needs", needs);
    }

    private ReflectedNode SkillsNode()
    {
        var skills = new List<ReflectedNode>();
        foreach (var skill in Skills) skills.Add(ReflectedNode.Item(skill.Line()));
        return ReflectedNode.Branch("skills", skills);
    }

    internal static string Percent(int percent) => percent.ToString(CultureInfo.InvariantCulture) + "%";
}

// Someone the subject's data names, once: the name the body refers to, who they are to the subject, and where
// they stand now. Kin is the relation's def name when it is close family (FamilyRelations), else null.
public sealed record CleanPerson(string LoadId, ResolvedPawn Pawn, string? Relation, string Status, string? Kin = null)
{
    public string Name => Pawn.FullName;

    public string ShortName => Pawn.ShortName;

    public PawnGender Gender => Pawn.Gender;

    public string Line() => Relation is { } relation ? Name + " (" + relation + "): " + Status : Name + ": " + Status;

    // The status as a predicate: "was kidnapped by Filth Army and is alive", "is a fellow colonist, dead",
    // "lives elsewhere".
    public string Predicate() => Pawn.KidnappedBy is { } captor ? "was kidnapped by " + captor + " and is " + (Pawn.Dead ? "dead" : "alive")
        : Status.StartsWith(PeopleText.LivesElsewhere, StringComparison.Ordinal) ? Status
        : "is " + Status;
}

public sealed record CleanItem(string Label, string? Quality, int HitPoints, int MaxHitPoints)
{
    public string Headline => Quality is { } quality ? Label + " (" + quality + ")" : Label;

    public string HitPointsLine() => HitPoints.ToString(CultureInfo.InvariantCulture) + "/" + MaxHitPoints.ToString(CultureInfo.InvariantCulture) + " (the item's durability)";

    // "cloth tribalwear (normal, 86/100)": the quality and, when worn down, the hit points.
    public string Describe()
    {
        var notes = new List<string>();
        if (Quality is { } quality) notes.Add(quality);
        if (HitPoints < MaxHitPoints) notes.Add(HitPoints.ToString(CultureInfo.InvariantCulture) + "/" + MaxHitPoints.ToString(CultureInfo.InvariantCulture));
        return notes.Count == 0 ? Label : Label + " (" + string.Join(", ", notes) + ")";
    }
}

public sealed record CleanTrait(string Label, string Description);

public sealed record CleanBackstory(string Title, string Description)
{
    public string Line() => Title + ": " + Description;
}

// A hediff: label with its stage ("asthma (major)"), the part, when it was gained (null for a condition carried
// since the pawn was made), the game's own combat text and who caused it.
public sealed record CleanHediff(string Label, string? Part, bool Injury, string? When, long AgeTicks, string? Text, string? ByLoadId, string? ByName, string? Source)
{
    public string Headline => Part is { } part ? Label + " on " + part : Label;

    public IEnumerable<ReflectedNode> Lines()
    {
        yield return ReflectedNode.Leaf("hediff", Headline);
        if (When is { } when) yield return ReflectedNode.Leaf("gained", when);
        if (Text is { } text) yield return ReflectedNode.Leaf("text", text);
        if (ByName is { } by) yield return ReflectedNode.Leaf("by", by);
        else if (Source is { } source) yield return ReflectedNode.Leaf("by", source);
    }
}

public sealed record CleanRecord(string Def, string Label, string Value, double Raw);

public static class HediffText
{
    // Hediffs by label with their parts gathered: "bruise on left leg, right shoulder; crack on right clavicle".
    public static string List(IEnumerable<CleanHediff> hediffs)
    {
        ArgumentNullException.ThrowIfNull(hediffs);
        var byLabel = new List<(string Label, List<string> Parts)>();
        foreach (var hediff in hediffs)
        {
            var index = byLabel.FindIndex(e => string.Equals(e.Label, hediff.Label, StringComparison.Ordinal));
            if (index < 0)
            {
                byLabel.Add((hediff.Label, []));
                index = byLabel.Count - 1;
            }
            if (hediff.Part is { } part && !byLabel[index].Parts.Contains(part, StringComparer.Ordinal)) byLabel[index].Parts.Add(part);
        }
        return string.Join("; ", byLabel.Select(e => e.Parts.Count == 0 ? e.Label : e.Label + " on " + string.Join(", ", e.Parts)));
    }
}

public sealed record CleanNeed(string Label, int Percent, bool Mood);

// A memory: the stage label with the other pawn's name filled in, who it is about, its mood and opinion effects
// as whole points, when (null for a cumulative memory, whose age resets daily), and whether it is one of the game's
// death or loss memories.
public sealed record CleanMemory(string Def, string Label, string? AboutLoadId, string? AboutName, int Mood, int Opinion, string? When, long AgeTicks, bool Cumulative, bool Loss, string? Precept)
{
    public IEnumerable<ReflectedNode> Lines()
    {
        yield return ReflectedNode.Leaf("memory", Label);
        if (AboutName is { } about) yield return ReflectedNode.Leaf("about", about);
        if (Mood != 0) yield return ReflectedNode.Leaf("mood", WithSign(Mood));
        if (Opinion != 0) yield return ReflectedNode.Leaf("opinion", WithSign(Opinion));
        if (Precept is { } precept) yield return ReflectedNode.Leaf("precept", precept);
        if (When is { } when) yield return ReflectedNode.Leaf("when", when);
    }

    public static string WithSign(int value) => value > 0 ? "+" + value.ToString(CultureInfo.InvariantCulture) : value.ToString(CultureInfo.InvariantCulture);
}

// A relation from the subject's point of view: "mother: Basil 'BB' Batter", or a name-only record. Kin as on
// CleanPerson.
public sealed record CleanRelation(string Label, string Name, string? LoadId, bool KnownOnlyByName, string? Kin = null)
{
    public string Line() => KnownOnlyByName ? Label + ": " + Name + " (known only by name)" : Label + ": " + Name;
}

// The close family the origin draft names, by relation def, in the order it names them: parents, siblings, the
// spouse, children. Other relations (cousins, lovers, bonds) stay in the full draft's people block.
public static class FamilyRelations
{
    private static readonly string[] Order = ["Parent", "Sibling", "HalfSibling", "Spouse", "Child"];

    // The def name when the relation is close family, else null.
    public static string? Kin(string? def) => def is not null && Array.IndexOf(Order, def) >= 0 ? def : null;

    public static int Rank(string? kin) => kin is not null && Array.IndexOf(Order, kin) is >= 0 and var index ? index : Order.Length;
}

public sealed record CleanSkill(string Label, int Level, string? Passion, bool Disabled)
{
    public string Line()
    {
        var line = Label + ": " + Level.ToString(CultureInfo.InvariantCulture);
        if (Passion is { } passion) line += " (" + passion + " passion)";
        if (Disabled) line += " (disabled)";
        return line;
    }
}

public sealed record CleanBelief(string Name, IReadOnlyList<string> Memes, int CertaintyPercent)
{
    public string Line() => Memes.Count == 0 ? Name : Name + " (" + string.Join(", ", Memes) + ")";
}

public sealed record CleanStyle(string Slot, string Label);

public static class Pronouns
{
    public static string Subject(PawnGender gender) => gender switch { PawnGender.Male => "he", PawnGender.Female => "she", _ => "they" };

    public static string Objective(PawnGender gender) => gender switch { PawnGender.Male => "him", PawnGender.Female => "her", _ => "them" };

    public static string Possessive(PawnGender gender) => gender switch { PawnGender.Male => "his", PawnGender.Female => "her", _ => "their" };

    public static string GenderLabel(PawnGender gender) => gender switch { PawnGender.Male => "male", PawnGender.Female => "female", _ => "none" };

    public static string Noun(PawnGender gender) => gender switch { PawnGender.Male => "man", PawnGender.Female => "woman", _ => "person" };

    public static string Capitalize(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];
    }
}

// The sentences that describe factions and other pawns from the colony's point of view.
public static class PeopleText
{
    public static string Describe(ResolvedFaction faction)
    {
        ArgumentNullException.ThrowIfNull(faction);
        return faction.Stance == FactionStance.Player ? faction.Name + " (the player's faction)" : faction.Name + " (" + faction.Kind + ", " + Stance(faction.Stance) + " to the colony)";
    }

    public static string Article(string noun)
    {
        ArgumentNullException.ThrowIfNull(noun);
        return noun.Length > 0 && "aeiou".Contains(char.ToLowerInvariant(noun[0]), StringComparison.Ordinal) ? "an " : "a ";
    }

    public static string Stance(FactionStance stance) => stance switch
    {
        FactionStance.Hostile => "hostile",
        FactionStance.Ally => "allied",
        FactionStance.Neutral => "neutral",
        _ => "the player's own",
    };

    // A pawn the world keeps away from the colony; the status reads as a verb phrase, so it takes no "is".
    public const string LivesElsewhere = "lives elsewhere";

    // One of the status forms the profile lab settled on, from the subject's side of the colony line.
    public static string Status(ResolvedPawn pawn, bool subjectIsColonist)
    {
        ArgumentNullException.ThrowIfNull(pawn);
        if (!pawn.Humanlike)
        {
            var animal = pawn.Race is { } race ? Article(race) + race : "an animal";
            if (pawn.ColonyAnimal) animal += ", a colony animal";
            return pawn.Dead ? animal + ", dead" : animal;
        }
        if (pawn.KidnappedBy is { } captor) return "kidnapped by " + captor + ", alive";
        if (pawn.Colonist)
        {
            var colonist = subjectIsColonist ? "a fellow colonist" : "a colonist";
            return pawn.Dead ? colonist + ", dead" : colonist + ", alive";
        }
        if (pawn.WorldPawn && !pawn.Dead)
        {
            return pawn.Faction switch
            {
                { Stance: FactionStance.Player } => LivesElsewhere,
                { } other => LivesElsewhere + ", a member of " + other.Name + " (" + other.Kind + ", " + Stance(other.Stance) + " to the colony)",
                null => "alive, whereabouts unknown",
            };
        }
        if (pawn.Faction is { } faction)
        {
            return pawn.Dead
                ? "dead, was a member of " + faction.Name + " (" + faction.Kind + ")"
                : "alive, a member of " + faction.Name + " (" + faction.Kind + ", " + Stance(faction.Stance) + " to the colony)";
        }
        return pawn.Dead ? "dead" : "alive";
    }
}
