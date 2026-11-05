using AICore.Ledger;

namespace AICore.Tests;

// The real SQLite, loaded from the runtimes folder the SQLitePCLRaw.lib.e_sqlite3 package copies into the test output.
internal static class LedgerTestNative
{
    private static readonly Lazy<bool> loaded = new(() => SqliteNative.Initialize(
        Path.Combine(AppContext.BaseDirectory, "runtimes", SqliteNative.RuntimeIdentifier, "native", SqliteNative.LibraryFileName)));

    public static void Ensure() => Assert.True(loaded.Value, SqliteNative.Failure);
}

// A fresh directory per test class with helpers to open ledger files and sessions in it.
public abstract class LedgerTest : IDisposable
{
    protected LedgerTest()
    {
        LedgerTestNative.Ensure();
        Directory.CreateDirectory(Dir);
    }

    protected string Dir { get; } = Path.Combine(Path.GetTempPath(), "rwai-ledger-" + Guid.NewGuid().ToString("N"));

    protected string DbPath(string name = "world") => Path.Combine(Dir, name + ".db");

    protected LedgerFile OpenFile(string name = "world") => LedgerFile.Open(DbPath(name));

    protected static LedgerSession OpenSession(LedgerFile file, SaveToken? token = null, LedgerSnapshot? snapshot = null) =>
        LedgerHost.Open(file, token, snapshot, DateTime.UtcNow);

    protected static EventEnvelope Note(long tick, string text, params int[] pawns) =>
        new(tick, 1, new EventPayload.Note(text), [.. pawns.Select(p => new EventPawn(p, PawnRole.Subject))]);

    protected static EventEnvelope Art(long tick, string thingId, string title) =>
        new(tick, 0, new EventPayload.ArtDescribed(thingId, title));

    public void Dispose()
    {
        if (Directory.Exists(Dir)) Directory.Delete(Dir, recursive: true);
        GC.SuppressFinalize(this);
    }
}

// Rows written straight into a ledger file the way LedgerWriter lays them out (one seq counter shared by events, state
// and salience), for histories that branch across timelines without replaying saves. Query opens a reader on the file.
internal sealed class RawLedger(LedgerFile file) : IDisposable
{
    private readonly Microsoft.Data.Sqlite.SqliteConnection connection = file.OpenConnection(readOnly: false, LedgerSchema.WriterCacheKib);

    public long Seq { get; private set; }

    public void Timeline(string id, string? parentId = null, long? forkSeq = null, string created = "2026-10-13T00:00:00Z") =>
        Run("INSERT INTO timelines VALUES (@id, @parent, @fork, @created);", ("@id", id), ("@parent", parentId), ("@fork", forkSeq), ("@created", created));

    public void SavePoint(string timelineId, long seq, string? saveName, string savedAt = "2026-10-13T01:00:00Z") =>
        Run("INSERT INTO save_points VALUES (@timeline, @seq, @saved, @name);", ("@timeline", timelineId), ("@seq", seq), ("@saved", savedAt), ("@name", saveName));

    public long Event(string timelineId, long tick, EventPayload payload, IReadOnlyList<(int Pawn, PawnRole Role)> pawns, int severity = 1) =>
        Event(timelineId, tick, payload.Kind, payload.ToJson(), pawns, severity);

    public long Event(string timelineId, long tick, EventKind kind, string payloadJson, IReadOnlyList<(int Pawn, PawnRole Role)> pawns, int severity = 1, int fmt = EventPayload.Format)
    {
        var seq = ++Seq;
        Run("INSERT INTO events VALUES (@seq, @timeline, @tick, @kind, @severity, @fmt, @payload);",
            ("@seq", seq), ("@timeline", timelineId), ("@tick", tick), ("@kind", (int)kind), ("@severity", severity), ("@fmt", fmt), ("@payload", payloadJson));
        foreach (var (pawn, role) in pawns)
            Run("INSERT OR IGNORE INTO event_pawns VALUES (@pawn, @seq, @role);", ("@pawn", pawn), ("@seq", seq), ("@role", (int)role));
        return seq;
    }

    public long State(string timelineId, string kind, string key, string payloadJson)
    {
        var seq = ++Seq;
        Run("INSERT INTO state VALUES (@seq, @timeline, @kind, @key, @payload);", ("@seq", seq), ("@timeline", timelineId), ("@kind", kind), ("@key", key), ("@payload", payloadJson));
        return seq;
    }

    public long Salience(string timelineId, int pawn, long eventSeq, int score, string? reason = null, MemoryDecay decay = MemoryDecay.Ordinary, MemoryOpenness? openness = null)
    {
        var seq = ++Seq;
        Run("INSERT INTO salience (seq, timeline_id, pawn, event_seq, score, decay, reason, openness) VALUES (@seq, @timeline, @pawn, @event, @score, @decay, @reason, @openness);",
            ("@seq", seq), ("@timeline", timelineId), ("@pawn", pawn), ("@event", eventSeq), ("@score", score), ("@decay", (int)decay), ("@reason", reason), ("@openness", openness is { } o ? (int)o : null));
        return seq;
    }

    public LedgerQuery Query(TimelineChain chain) => new(file.OpenConnection(readOnly: true, LedgerSchema.ReaderCacheKib), chain);

    public LedgerQuery Query(params (string TimelineId, long UpToSeq)[] chain) => Query(new TimelineChain(chain));

    private void Run(string sql, params (string Name, object? Value)[] parameters)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
            _ = command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        _ = command.ExecuteNonQuery();
    }

    public void Dispose() => connection.Dispose();
}

// Timelines A -> B -> C (the chain under test) and D, a sibling branch off A.
//   1 A note "a1" (pawn 7 subject)         9 B note "b9-past-fork" (pawn 7)
//   2 A state art/Sculpture1 "A"          10 C note "c10" (pawn 7)
//   3 A art_described Sculpture1 (7 doer) 11 C state art/Sculpture1 "C-title"
//   4 A note "a4-past-fork" (pawn 7)      12 C art_described Sculpture1 (pawn 7 doer)
//   5 A state art/Sculpture1 "A-later"    13 D note "d13" (pawn 7)
//   6 B note "b6" (7 witness, 9 subject)  14 D state memories/7
//   7 B state art/Sculpture1 "B-title"    15 C state memories/7
//   8 B note "b8" (pawn 9)                16 C salience pawn 7, event 12: 8 "proud of the piece"
//                                         17 B salience pawn 7, event 6: 4 (past C's fork)
//                                         18 D salience pawn 7, event 1: 9 (sibling branch)
//                                         19 C salience pawn 9, event 8: 5 "lost a friend"
// B forks from A at 3, C from B at 8, D from A at 3. From C the visible events are 1, 3, 6, 8, 10, 12 and the
// visible salience rows 16 and 19.
internal static class SampleHistory
{
    public const int Pawn = 7;
    public const int OtherPawn = 9;

    public static readonly (string, long)[] ChainC = [("C", long.MaxValue), ("B", 8), ("A", 3)];
    public static readonly (string, long)[] ChainB = [("B", long.MaxValue), ("A", 3)];
    public static readonly (string, long)[] ChainA = [("A", long.MaxValue)];

    public static void Write(RawLedger w)
    {
        w.Timeline("A");
        w.Timeline("B", "A", 3, "2026-10-13T02:00:00Z");
        w.Timeline("C", "B", 8, "2026-10-13T03:00:00Z");
        w.Timeline("D", "A", 3, "2026-10-13T04:00:00Z");
        _ = w.Event("A", 100, new EventPayload.Note("a1"), [(Pawn, PawnRole.Subject)]);
        _ = w.State("A", "art", "Sculpture1", """{"title":"A","description":"first"}""");
        _ = w.Event("A", 200, new EventPayload.ArtDescribed("Sculpture1", "A"), [(Pawn, PawnRole.Doer)]);
        w.SavePoint("A", 3, "Autosave-1");
        _ = w.Event("A", 300, new EventPayload.Note("a4-past-fork"), [(Pawn, PawnRole.Subject)]);
        _ = w.State("A", "art", "Sculpture1", """{"title":"A-later","description":"revised"}""");
        _ = w.Event("B", 300, new EventPayload.Note("b6"), [(Pawn, PawnRole.Witness), (OtherPawn, PawnRole.Subject)]);
        _ = w.State("B", "art", "Sculpture1", """{"title":"B-title","description":"branch b"}""");
        _ = w.Event("B", 400, new EventPayload.Note("b8"), [(OtherPawn, PawnRole.Subject)]);
        w.SavePoint("B", 8, "Autosave-2");
        _ = w.Event("B", 500, new EventPayload.Note("b9-past-fork"), [(Pawn, PawnRole.Subject)]);
        _ = w.Event("C", 500, new EventPayload.Note("c10"), [(Pawn, PawnRole.Subject)]);
        _ = w.State("C", "art", "Sculpture1", """{"title":"C-title","description":"branch c"}""");
        _ = w.Event("C", 600, new EventPayload.ArtDescribed("Sculpture1", "C-title"), [(Pawn, PawnRole.Doer)]);
        _ = w.Event("D", 300, new EventPayload.Note("d13"), [(Pawn, PawnRole.Subject)]);
        _ = w.State("D", "memories", "7", """{"mood":"bitter"}""");
        _ = w.State("C", "memories", "7", """{"mood":"content"}""");
        _ = w.Salience("C", Pawn, 12, 8, "proud of the piece");
        _ = w.Salience("B", Pawn, 6, 4, "b-past-fork");
        _ = w.Salience("D", Pawn, 1, 9, "d-sibling");
        _ = w.Salience("C", OtherPawn, 8, 5, "lost a friend");
    }
}
