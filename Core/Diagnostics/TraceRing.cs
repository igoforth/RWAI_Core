using System.Diagnostics;
using System.Numerics;

namespace AICore.Diagnostics;

// The feed's store: a fixed ring of immutable records. A writer on any thread claims the next seq with one
// interlocked increment and publishes its record with one volatile store, so it never blocks and never waits on a
// reader; the oldest record is overwritten once the ring is full, and that overwrite is the only backpressure.
// A reader walks the seqs it has not seen and skips a slot whose record carries another seq: a later record has
// replaced it, or a writer has claimed it and not published yet. Tick and MainThreadId are the environment every
// record is stamped with; the mod publishes them, tests set them.
public sealed class TraceRing
{
    public const int DefaultCapacity = 16384;

    private readonly TraceRecord?[] slots;
    private readonly int mask;
    private long next;
    private volatile int tick = -1;
    private volatile int mainThreadId = -1;

    public TraceRing(int capacity = DefaultCapacity)
    {
        if (capacity <= 0 || !BitOperations.IsPow2(capacity))
            throw new ArgumentOutOfRangeException(nameof(capacity), capacity, "the capacity is a power of two");
        slots = new TraceRecord?[capacity];
        mask = capacity - 1;
    }

    public int Capacity => slots.Length;

    // The newest seq a writer has claimed; 0 before the first write.
    public long Head => Volatile.Read(ref next);

    // How many records the ring has overwritten.
    public long Dropped => Math.Max(0, Head - Capacity);

    // The game tick records are stamped with; -1 outside a game.
    public int Tick
    {
        get => tick;
        set => tick = value;
    }

    // The managed id of the game thread, so a record can say whether it was written there.
    public int MainThreadId
    {
        get => mainThreadId;
        set => mainThreadId = value;
    }

    public long Write(
        TraceCategory category,
        LogLevel level,
        TraceKind kind,
        string message,
        long spanId = 0,
        long parentSpanId = 0,
        long durationTicks = 0,
        IReadOnlyList<TraceField>? fields = null)
    {
        ArgumentNullException.ThrowIfNull(category);
        ArgumentNullException.ThrowIfNull(message);
        var seq = Interlocked.Increment(ref next);
        var threadId = Environment.CurrentManagedThreadId;
        var record = new TraceRecord(
            seq, Stopwatch.GetTimestamp(), DateTime.UtcNow, tick, threadId, threadId == mainThreadId,
            category, level, kind, message, spanId, parentSpanId, durationTicks, fields);
        Volatile.Write(ref slots[(int)(seq & mask)], record);
        return seq;
    }

    // Fills `into` with the records newer than sinceSeq that the ring still holds, oldest first, and returns how
    // many it wrote. When the ring holds more than fit, the caller continues from the last record's Seq.
    public int ReadSince(long sinceSeq, Span<TraceRecord> into)
    {
        var head = Head;
        var first = Math.Max(Math.Max(sinceSeq, 0) + 1, head - Capacity + 1);
        var count = 0;
        for (var seq = first; seq <= head && count < into.Length; seq++)
        {
            var record = Volatile.Read(ref slots[(int)(seq & mask)]);
            if (record is null || record.Seq != seq) continue;
            into[count++] = record;
        }
        return count;
    }

    // Every record newer than sinceSeq the ring still holds, oldest first.
    public IReadOnlyList<TraceRecord> ReadSince(long sinceSeq)
    {
        var result = new List<TraceRecord>();
        var buffer = new TraceRecord[Math.Min(Capacity, 1024)];
        var from = sinceSeq;
        while (true)
        {
            var count = ReadSince(from, buffer);
            if (count == 0) return result;
            result.AddRange(new ArraySegment<TraceRecord>(buffer, 0, count));
            from = buffer[count - 1].Seq;
        }
    }
}
