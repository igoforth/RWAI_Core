using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AICore.Ledger;

// Stable numbering: the ledger stores the number, so a kind is never renumbered or reused.
public enum EventKind
{
    Note = 0,
    ArtDescribed = 1,
}

public enum PawnRole
{
    Subject = 0,
    Doer = 1,
    Victim = 2,
    Witness = 3,
}

[StructLayout(LayoutKind.Auto)]
public readonly record struct EventPawn(int Pawn, PawnRole Role);

// One record per event kind. The JSON discriminator is the kind's wire name, so a payload read back from the
// ledger or a snapshot deserializes to its case without consulting the envelope.
[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(Note), "note")]
[JsonDerivedType(typeof(ArtDescribed), "art_described")]
public abstract record EventPayload
{
    // Payload layout version written to events.fmt; bump when a case changes shape in a way a reader must know about.
    public const int Format = 1;

    [JsonIgnore]
    public EventKind Kind => this switch
    {
        Note => EventKind.Note,
        ArtDescribed => EventKind.ArtDescribed,
        _ => throw new InvalidOperationException($"unmapped payload {GetType().Name}"),
    };

    public sealed record Note(string Text) : EventPayload;

    public sealed record ArtDescribed(string ThingId, string Title) : EventPayload;

    public string ToJson() => JsonSerializer.Serialize(this, LedgerJsonContext.Default.EventPayload);

    public static EventPayload? FromJson(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        return JsonSerializer.Deserialize(json, LedgerJsonContext.Default.EventPayload);
    }
}

// What a producer hands to the writer: the fixed envelope plus the payload and the pawns it concerns.
public sealed record EventEnvelope(long Tick, int Severity, EventPayload Payload, IReadOnlyList<EventPawn> Pawns)
{
    public EventEnvelope(long tick, int severity, EventPayload payload, params EventPawn[] pawns)
        : this(tick, severity, payload, (IReadOnlyList<EventPawn>)pawns)
    {
    }

    public EventKind Kind => Payload.Kind;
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
public sealed record SalienceRow(long Seq, string TimelineId, int Pawn, long EventSeq, int Score, MemoryDecay Decay, string? Reason)
{
    public const int MinScore = 0;
    public const int MaxScore = 10;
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

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(EventPayload))]
[JsonSerializable(typeof(SnapshotManifest))]
[JsonSerializable(typeof(SnapshotRecord))]
[JsonSerializable(typeof(SnapshotState))]
[JsonSerializable(typeof(SnapshotEvent))]
[JsonSerializable(typeof(SnapshotSalience))]
public sealed partial class LedgerJsonContext : JsonSerializerContext;
