using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AICore.Ledger;

// Stable numbering: the ledger stores the number, so a kind is never renumbered or reused.
public enum EventKind
{
    Note = 0,
    ArtDescribed = 1,
    Letter = 2,
    Message = 3,
    Death = 4,
    Downed = 5,
    MentalState = 6,
    Incident = 7,
    Tale = 8,
    Interaction = 9,
    Thought = 10,
    Conversation = 11,
    CarriedOff = 12,
}

public enum PawnRole
{
    Subject = 0,
    Doer = 1,
    Victim = 2,
    Witness = 3,
    Heard = 4,
}

[StructLayout(LayoutKind.Auto)]
public readonly record struct EventPawn(int Pawn, PawnRole Role);

// One record per event kind. The JSON discriminator is the kind's wire name, so a payload read back from the
// ledger or a snapshot deserializes to its case without consulting the envelope.
[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(Note), "note")]
[JsonDerivedType(typeof(ArtDescribed), "art_described")]
[JsonDerivedType(typeof(Letter), "letter")]
[JsonDerivedType(typeof(Message), "message")]
[JsonDerivedType(typeof(Death), "death")]
[JsonDerivedType(typeof(Downed), "downed")]
[JsonDerivedType(typeof(MentalState), "mental_state")]
[JsonDerivedType(typeof(Incident), "incident")]
[JsonDerivedType(typeof(Tale), "tale")]
[JsonDerivedType(typeof(Interaction), "interaction")]
[JsonDerivedType(typeof(Thought), "thought")]
[JsonDerivedType(typeof(Conversation), "conversation")]
[JsonDerivedType(typeof(CarriedOff), "carried_off")]
public abstract record EventPayload
{
    // Payload layout version written to events.fmt; bump when a case changes shape in a way a reader must know about.
    public const int Format = 1;

    [JsonIgnore]
    public EventKind Kind => this switch
    {
        Note => EventKind.Note,
        ArtDescribed => EventKind.ArtDescribed,
        Letter => EventKind.Letter,
        Message => EventKind.Message,
        Death => EventKind.Death,
        Downed => EventKind.Downed,
        MentalState => EventKind.MentalState,
        Incident => EventKind.Incident,
        Tale => EventKind.Tale,
        Interaction => EventKind.Interaction,
        Thought => EventKind.Thought,
        Conversation => EventKind.Conversation,
        CarriedOff => EventKind.CarriedOff,
        _ => throw new InvalidOperationException($"unmapped payload {GetType().Name}"),
    };

    public sealed record Note(string Text) : EventPayload;

    public sealed record ArtDescribed(string ThingId, string Title) : EventPayload;

    // The cases below are written by the perception hooks (AICore/Source/Perception). They carry def names for
    // matching, the game's own labels for the prompt, and pawns as id plus short name; the full text of a letter is
    // cut to Capture.MaxTextLength.

    // A letter or archived dialog that reached the archive.
    public sealed record Letter(string Def, string Label, string? Text, string? Faction) : EventPayload;

    // A historical message that reached the archive.
    public sealed record Message(string Def, string Text) : EventPayload;

    public sealed record Death(PawnRef Pawn, string PawnKind, string? Cause, PawnRef? Killer) : EventPayload;

    public sealed record Downed(PawnRef Pawn, string PawnKind, string? Cause, PawnRef? Attacker) : EventPayload;

    public sealed record MentalState(PawnRef Pawn, string State, string Label, string? Reason, PawnRef? Other) : EventPayload;

    // An incident that executed; Points is the raid budget rounded, or -1 when the incident has none. LetterLabel and
    // LetterText are the label and opening of the letter the incident sent, folded in rather than written as a row of its own.
    public sealed record Incident(string Def, string Label, string Category, string? Faction, int Points, string? LetterLabel, string? LetterText) : EventPayload;

    // Symbols are the tale's own names for its first two pawns (TaleDef.firstPawnSymbol and secondPawnSymbol: KILLER,
    // VICTIM, ATTENDER, ...), which say who did what better than argument order does.
    public sealed record Tale(string Def, string Label, IReadOnlyList<PawnRef> Pawns, IReadOnlyList<string>? Symbols) : EventPayload;

    // Recipient is null for a speech to many (they are in the event's pawns) or to no one; Outcome names the rule
    // packs the game appended (SocialFightStarted, RomanceAttemptAccepted, ...).
    public sealed record Interaction(string Def, string Label, PawnRef Initiator, PawnRef? Recipient, IReadOnlyList<string>? Outcome) : EventPayload;

    // A pawn carried off by someone not of the colony (a raider hauling a downed colonist toward the edge, a prisoner's
    // own people taking it): the moment the carry starts, which people can see; the game's kidnapping tale and letter
    // come only at the map's edge. Faction is the carrier's, as the game names it.
    public sealed record CarriedOff(PawnRef Pawn, string PawnKind, PawnRef Carrier, string? Faction) : EventPayload;

    // A memory a pawn gained, with its mood effect rounded to whole points.
    public sealed record Thought(PawnRef Pawn, string Def, string Label, int Mood, PawnRef? Other) : EventPayload;

    // What pawns said to each other, written by a conversation feature mod when the reply is applied (the envelope's
    // tick is the apply tick; TriggerTick is when it was said). Trigger names what started it ("interaction", ...),
    // Def the vanilla InteractionDef and LogId its PlayLogEntry when there is one. Speakers lists the voiced pawns,
    // initiator first, and each line's Speaker indexes it; About is a pawn talked about who has no voice. Lines hold
    // name placeholders (NameTokens) and mark a speaker's unspoken thoughts (ConversationLine.Thought); every other
    // field keeps the names as they stood. Sides is the opinion each speaker took of another, Escalation none,
    // cold_shoulder or social_fight. Gist is what they spoke of in a short
    // phrase (name placeholders too) and Topics the drawn items the lines touched (CONVERSATION.md 16.7); both are null
    // in rows written before them. Ending is what the game decided and the words played out
    // (ConversationWords.Of(ConversationEnding): romance_accepted, broke_up, recruited, ...), "void" when it no longer
    // could apply, and null for a talk with no outcome of its own. A row written with a decision field reads as
    // before: the field is ignored.
    public sealed record Conversation(
        string Trigger,
        string? Def,
        int? LogId,
        long TriggerTick,
        PawnRef Initiator,
        IReadOnlyList<PawnRef> Speakers,
        PawnRef? About,
        string Place,
        IReadOnlyList<ConversationLine> Lines,
        IReadOnlyList<ConversationSide>? Sides,
        string Escalation,
        string? Gist = null,
        IReadOnlyList<TopicRef>? Topics = null,
        string? Ending = null) : EventPayload;

    public string ToJson() => JsonSerializer.Serialize(this, LedgerJsonContext.Default.EventPayload);

    public static EventPayload? FromJson(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        return JsonSerializer.Deserialize(json, LedgerJsonContext.Default.EventPayload);
    }
}

// One line of a conversation: the index of its speaker in the conversation's speakers and the words. Thought is true
// for a line the speaker thinks and leaves unsaid, null for a spoken line (rows written before thoughts read as
// spoken, and a spoken line stores no thought field).
public sealed record ConversationLine(int Speaker, string Text, bool? Thought = null);

// How one speaker (From, an index into the speakers) came away about another (To): a thought tag from the fixed set
// (ConversationThoughts) and the opinion it carries, already inside the trigger's bounds.
public sealed record ConversationSide(int From, int To, string Thought, int Opinion);

// A topic a conversation's lines touched: the speaker who raised it (an index into the speakers), its kind and key
// (TopicItem), and whether it was news to the others (Told) rather than a shared recollection.
public sealed record TopicRef(int Speaker, string Kind, string Key, bool Told);

// A pawn as a payload names it: the thingIDNumber that event_pawns and salience key on, the short name, and the
// gender's label in the game's language (null for a pawn without one), so a prompt can refer to the pawn rightly.
// Unnamed is true for a pawn without a name of its own (an animal nobody named), whose Name is its kind's label: no
// name placeholder is made of it. Null for a named pawn and in rows recorded before the flag existed.
public sealed record PawnRef(int Id, string Name, string? Gender = null, bool? Unnamed = null);

// Where an event happened while the game runs: the map's uniqueID and the cell. Live only: the writer stores neither
// it nor anything derived from it, so it reaches listeners of the feed (EventFeed.Listen) and never the ledger or a save.
[StructLayout(LayoutKind.Auto)]
public readonly record struct EventPlace(int Map, int X, int Z);

// What a producer hands to the writer: the fixed envelope plus the payload and the pawns it concerns. Place is where it
// happened, when the hook knows (live only, see EventPlace).
public sealed record EventEnvelope(long Tick, int Severity, EventPayload Payload, IReadOnlyList<EventPawn> Pawns)
{
    public EventEnvelope(long tick, int severity, EventPayload payload, params EventPawn[] pawns)
        : this(tick, severity, payload, (IReadOnlyList<EventPawn>)pawns)
    {
    }

    public EventKind Kind => Payload.Kind;

    public EventPlace? Place { get; init; }

    // Whether anyone saw or heard it besides those it happened to (PawnRole.Witness or Heard).
    public bool Perceived => Pawns.Any(p => p.Role is PawnRole.Witness or PawnRole.Heard);
}

// An event row as the ledger holds it. The payload stays JSON until a reader asks for the typed form.
public sealed record StoredEvent(long Seq, string TimelineId, long Tick, EventKind Kind, int Severity, int Fmt, string PayloadJson)
{
    public IReadOnlyList<EventPawn> Pawns { get; init; } = [];

    public EventPayload? DecodePayload() => EventPayload.FromJson(PayloadJson);
}

// A versioned state row: the latest visible row for (kind, key) along the timeline chain is the current value.
public sealed record StateRow(long Seq, string TimelineId, string Kind, string Key, string PayloadJson);

// How long a memory lasts, chosen by the model when it scores an event for a pawn; DecayPolicy maps each class to a
// half-life, so the scale stays tunable policy. Stable numbering, shortest-lived first: the ledger stores the number
// (salience.decay, CHECK 0 to 3), so a class is never renumbered or reused.
public enum MemoryDecay
{
    Fleeting = 0,
    Ordinary = 1,
    Lasting = 2,
    Permanent = 3,
}

// How much one event matters to one pawn, 0 to 10, how long that lasts, and the model's one-clause reason. Rows are
// append-only: a re-score (which may change the class as well as the score) is another row, and the latest row for
// (pawn, event) along the timeline chain is the visible one.
// Openness is whom the pawn would tell it (null: not judged, a row from before the judgement; see
// MemoryOpennessRules.Effective).
public sealed record SalienceRow(long Seq, string TimelineId, int Pawn, long EventSeq, int Score, MemoryDecay Decay, string? Reason, MemoryOpenness? Openness = null)
{
    public const int MinScore = 0;
    public const int MaxScore = 10;

    public MemoryOpenness EffectiveOpenness => MemoryOpennessRules.Effective(Openness, Score);
}

// Whom a pawn would tell a thing: anyone, only someone close, or nobody unless very close. Judged by the model beside
// a memory's score (consolidation), beside each origin sentence (the split) and beside each persona phrase; the
// ledger stores the number (salience.openness, CHECK 0 to 2), so a word is never renumbered or reused. Never shown
// to the player.
public enum MemoryOpenness
{
    Open = 0,
    Close = 1,
    Private = 2,
}

public static class MemoryOpennessRules
{
    // A memory nobody judged counts as close from this score up.
    public const int CloseScore = 8;

    public static MemoryOpenness Effective(MemoryOpenness? judged, int score) =>
        judged ?? (score >= CloseScore ? MemoryOpenness.Close : MemoryOpenness.Open);

    // The wire words, as the server's replies spell them.
    public static string Word(MemoryOpenness openness) => openness switch
    {
        MemoryOpenness.Close => "close",
        MemoryOpenness.Private => "private",
        _ => "open",
    };

    // The word as an openness, or null for anything else (a reply from an older server, a malformed word).
    public static MemoryOpenness? Parse(string? word) => word switch
    {
        "open" => MemoryOpenness.Open,
        "close" => MemoryOpenness.Close,
        "private" => MemoryOpenness.Private,
        _ => null,
    };
}

// The half-life of each decay class in ticks; Permanent has none and keeps its score. The default scale is a day for
// Fleeting, 15 days for Ordinary and a season (60 days) for Lasting, at 60,000 ticks per in-game day.
public sealed class DecayPolicy
{
    public const long TicksPerDay = 60_000;

    public DecayPolicy(long fleetingTicks, long ordinaryTicks, long lastingTicks)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(fleetingTicks);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(ordinaryTicks);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(lastingTicks);
        FleetingTicks = fleetingTicks;
        OrdinaryTicks = ordinaryTicks;
        LastingTicks = lastingTicks;
    }

    public static DecayPolicy Default { get; } = new(TicksPerDay, 15 * TicksPerDay, 60 * TicksPerDay);

    public long FleetingTicks { get; }

    public long OrdinaryTicks { get; }

    public long LastingTicks { get; }

    // The class's half-life, or null for Permanent.
    public long? HalfLifeTicks(MemoryDecay decay) => decay switch
    {
        MemoryDecay.Fleeting => FleetingTicks,
        MemoryDecay.Ordinary => OrdinaryTicks,
        MemoryDecay.Lasting => LastingTicks,
        MemoryDecay.Permanent => null,
        _ => throw new ArgumentOutOfRangeException(nameof(decay), decay, "unknown decay class"),
    };
}

// One of a pawn's top memories: the event, its visible salience for the pawn, and the score decayed by the
// event's age at its class's half-life, which is what the ranking orders by.
public sealed record PawnMemory(StoredEvent Event, SalienceRow Salience, double Weight)
{
    // score * 2^(-age / halfLife) with the class's half-life from the policy; a Permanent memory keeps its score, and
    // an event from the future (a clock that went back) counts as age 0.
    public static double Decay(int score, MemoryDecay decay, long eventTick, long nowTick, DecayPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(policy);
        if (policy.HalfLifeTicks(decay) is not { } halfLife) return score;
        var age = Math.Max(0, nowTick - eventTick);
        return score * Math.Pow(2, -(double)age / halfLife);
    }
}

// The events of one pawn after a seq along the chain: Count of them, the newest at ThroughSeq (SinceSeq when none).
public sealed record PawnWindow(long SinceSeq, long ThroughSeq, int Count);

// A pawn's condensed memory, the state row of kind "memory" keyed by the pawn's id: the model's text as of
// ConsolidatedThroughSeq, where the next consolidation resumes, and the tick it ran at.
// Language is the one the text was written in (Profiles.TextLanguage; null for a row written before languages were
// recorded). The pawn's score reasons carry no language of their own: they are written beside the row by the same
// consolidation, and a translation of the row carries the reasons the prompts read along with it.
public sealed record PawnMemoryState(string Text, long ConsolidatedThroughSeq, long ConsolidatedTick, int Scored,
    [property: JsonConverter(typeof(JsonStringEnumConverter<SupportedLanguage>))] SupportedLanguage? Language = null)
{
    public const string Kind = "memory";

    public static string Key(int pawn) => pawn.ToString(System.Globalization.CultureInfo.InvariantCulture);

    public string ToJson() => JsonSerializer.Serialize(this, LedgerJsonContext.Default.PawnMemoryState);

    public static PawnMemoryState? FromJson(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        try
        {
            return JsonSerializer.Deserialize(json, LedgerJsonContext.Default.PawnMemoryState);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(EventPayload))]
[JsonSerializable(typeof(PawnMemoryState))]
[JsonSerializable(typeof(SnapshotManifest))]
[JsonSerializable(typeof(SnapshotRecord))]
[JsonSerializable(typeof(SnapshotState))]
[JsonSerializable(typeof(SnapshotEvent))]
[JsonSerializable(typeof(SnapshotSalience))]
public sealed partial class LedgerJsonContext : JsonSerializerContext;
