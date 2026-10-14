using System.Runtime.InteropServices;

namespace AICore.Ledger;

// The envelopes of the visible chain in memory, ordered by seq, with a per-pawn index: the hot path's answer
// without a database round trip. Loaded from the newest events at open and kept current by the session as rows
// are appended; payloads stay in the ledger.
public sealed class EnvelopeProjection
{
    [StructLayout(LayoutKind.Auto)]
    public readonly record struct Entry(long Seq, long Tick, EventKind Kind, int Severity, int? Score);

    public const int DefaultCapacity = 100_000;

    private readonly Lock gate = new();
    private readonly List<Entry> entries = [];
    private readonly Dictionary<int, List<int>> byPawn = [];

    public int Count
    {
        get
        {
            lock (gate) return entries.Count;
        }
    }

    public static EnvelopeProjection Load(LedgerQuery query, int capacity = DefaultCapacity)
    {
        ArgumentNullException.ThrowIfNull(query);
        var projection = new EnvelopeProjection();
        var recent = query.RecentEvents(capacity);
        for (var i = recent.Count - 1; i >= 0; i--)
        {
            var e = recent[i];
            projection.Add(new Entry(e.Seq, e.Tick, e.Kind, e.Severity, e.Score), e.Pawns);
        }
        return projection;
    }

    public void Add(long seq, EventEnvelope envelope)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        Add(new Entry(seq, envelope.Tick, envelope.Kind, envelope.Severity, envelope.Score), envelope.Pawns);
    }

    // Newest first.
    public IReadOnlyList<Entry> EventsForPawn(int pawn, long sinceTick, int limit = 50)
    {
        lock (gate)
        {
            if (!byPawn.TryGetValue(pawn, out var indexes)) return [];
            var result = new List<Entry>();
            for (var i = indexes.Count - 1; i >= 0 && result.Count < limit; i--)
            {
                var entry = entries[indexes[i]];
                if (entry.Tick >= sinceTick) result.Add(entry);
            }
            return result;
        }
    }

    private void Add(Entry entry, IReadOnlyList<EventPawn> pawns)
    {
        lock (gate)
        {
            if (entries.Count > 0 && entries[^1].Seq >= entry.Seq)
                throw new InvalidOperationException($"projection entries arrive in seq order; {entry.Seq} after {entries[^1].Seq}");
            entries.Add(entry);
            var index = entries.Count - 1;
            foreach (var pawn in pawns)
            {
                if (!byPawn.TryGetValue(pawn.Pawn, out var indexes))
                {
                    indexes = [];
                    byPawn[pawn.Pawn] = indexes;
                }
                if (indexes.Count == 0 || indexes[^1] != index) indexes.Add(index);
            }
        }
    }
}
