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
