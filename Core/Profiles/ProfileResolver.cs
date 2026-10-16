namespace AICore.Profiles;

public enum PawnGender
{
    None,
    Male,
    Female,
}

public enum FactionStance
{
    Player,
    Hostile,
    Neutral,
    Ally,
}

// Where the subject stands at the moment of the reflection; everything but Colonist adds a status line.
public enum SubjectStatus
{
    Colonist,
    Kidnapped,
    Prisoner,
    Slave,
    Guest,
    Stranger,
    Dead,
}

public enum DefKind
{
    Need,
    Job,
    Gene,
    Xenotype,
    Color,
    Beard,
    Tattoo,
    PawnKind,
    MentalState,
    Inspiration,
    Title,
    Quality,
}

// The subject's facts the XML lacks or hides, read from the live pawn: GameTick is the game's clock; the ages in
// the XML stop at StatusTick for the dead and at MothballedTick for a mothballed world pawn. Relations are every
// relation the game computes from the subject's point of view (PawnRelationUtility.GetRelations), including the
// derived ones the XML never stores, each as the other pawn, the gendered label ("brother", "mother") and the
// relation's def name.
// IncapableOf carries the work the backstories and traits disable, labelled the way the bio does.
public sealed record ProfileSubject(
    string LoadId,
    string FullName,
    string ShortName,
    PawnGender Gender,
    long GameTick,
    long TicksAbs,
    string Colony,
    SubjectStatus Status,
    string? CaptorFaction,
    long? StatusTick,
    bool Mothballed,
    long? MothballedTick,
    IReadOnlyList<string> IncapableOf,
    IReadOnlyList<SubjectRelation> Relations)
{
    // The clock the XML's ages count down from.
    public long NowTick => Status == SubjectStatus.Dead && StatusTick is { } death ? death
        : Mothballed && MothballedTick is { } mothballed ? mothballed
        : GameTick;

    public bool Dead => Status == SubjectStatus.Dead;
}

public sealed record SubjectRelation(string LoadId, string Label, string? Def = null);

// Another pawn the subject's data names, as the game knows it now. Colonist means of the player's faction and with
// the colony (on a player home map, in a player caravan or transport pod) or dead; WorldPawn means kept by the
// world away from the colony, which is where the backstory family the game generates with a pawn lives even when
// it carries the player's faction. Relation is the gendered label of what this pawn is to the subject, or null.
public sealed record ResolvedPawn(
    string LoadId,
    string FullName,
    string ShortName,
    PawnGender Gender,
    bool Humanlike,
    string? Race,
    bool Dead,
    bool Colonist,
    bool ColonyAnimal,
    bool WorldPawn,
    ResolvedFaction? Faction,
    string? KidnappedBy,
    string? Relation);

public sealed record ResolvedFaction(string Name, string Kind, FactionStance Stance);

public sealed record ResolvedIdeo(string Name, IReadOnlyList<string> Memes);

// A RelationshipRecord: someone the pawn is related to who exists only as a name and a gender.
public sealed record ResolvedRecord(string Name, PawnGender Gender);

// Title and the description rendered for the subject, as BackstoryDef.FullDescriptionFor renders it without its skill lines.
public sealed record ResolvedBackstory(string Title, string Description);

public sealed record ResolvedTrait(string Label, string Description);

// Label plus the stage the severity selects, and whether the def is a long-term condition rather than damage.
public sealed record ResolvedHediff(string Label, string? Stage, bool Chronic);

// The current stage's label (with {0} where the other pawn's name goes), its description, and its base mood effect.
public sealed record ResolvedThought(string Label, string? Description, double BaseMoodEffect);

public sealed record ResolvedSkill(string Label, bool Disabled);

public sealed record ResolvedRecordDef(string Def, string Label, bool IsTime);

// An item's label with its stuff ("cloth tribalwear") and the hit points it has when whole.
public sealed record ResolvedItem(string Label, int MaxHitPoints);

// A gene's label and whether it only colours the pawn (skin, hair, eyes), which the clean pass leaves out.
public sealed record ResolvedGene(string Label, bool Cosmetic);

// What the clean pass asks the game. The mod implements it over the live pawn, defs and world; tests implement it
// over fixture tables. Every answer is null for something the game does not know, and the pass then keeps the raw
// value.
public interface IProfileResolver
{
    ProfileSubject Subject { get; }

    ResolvedPawn? Pawn(string loadId);

    // The pawn inside a corpse, by the corpse's thingIDNumber (a memory's targetThingID).
    ResolvedPawn? CorpseOf(int thingIdNumber);

    // The attacker of a battle log entry a hediff points at (its initiator), when the entry still exists.
    ResolvedPawn? Attacker(string logEntryId);

    ResolvedFaction? Faction(string loadId);

    ResolvedIdeo? Ideo(string loadId);

    // "<issue label>: <precept label>", for example "drug use: prohibited".
    string? Precept(string loadId);

    ResolvedRecord? RelationshipRecord(string loadId);

    string? Label(DefKind kind, string defName);

    // The gendered label of a relation def for the other pawn ("mother" for Parent when the other is female).
    string? Relation(string defName, PawnGender otherGender);

    ResolvedBackstory? Backstory(string defName);

    ResolvedTrait? Trait(string defName, int degree);

    ResolvedHediff? Hediff(string defName, double severity);

    string? BodyPart(string bodyDef, int index);

    ResolvedThought? Thought(string defName);

    ResolvedSkill? Skill(string defName);

    // Record defs in the order the records tracker's vals list uses (DefDatabase order).
    IReadOnlyList<ResolvedRecordDef> RecordDefs { get; }

    ResolvedItem? Item(string defName, string? stuffDef);

    ResolvedGene? Gene(string defName);
}
