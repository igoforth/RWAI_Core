using Microsoft.Data.Sqlite;

namespace AICore.Ledger;

// Owns the ledger session of the game that is loaded, if any: GameComponent_RWAI attaches one at FinalizeInit,
// the idle task closes it once the game is gone, the quit path closes it with a bound. Unavailable natives or a
// file that cannot be opened leave Session null and the mod runs without a ledger.
public sealed class LedgerHost(LedgerFiles files)
{
    private readonly Lock gate = new();
    private LedgerSession? session;

    public LedgerFiles Files { get; } = files;

    public static bool Available => SqliteNative.Available;

    public LedgerSession? Session
    {
        get
        {
            lock (gate) return session;
        }
    }

    // The file name of the save being written, set by the SaveGame patch around the write so the save point can
    // carry it; null outside a save.
    public string? PendingSaveName { get; set; }

    // Opens the world's file and resolves the save's timeline on it; closes whatever session came before.
    public LedgerSession? Attach(string worldKey, SaveToken? token, string? snapshotBlob, DateTime now)
    {
        ArgumentNullException.ThrowIfNull(worldKey);
        Close();
        if (!Available)
        {
            LogTool.Warning($"Ledger unavailable: {SqliteNative.Failure ?? "SQLite was not initialized"}");
            return null;
        }
        try
        {
            var snapshot = snapshotBlob is { Length: > 0 } ? LedgerSnapshot.Decode(snapshotBlob) : null;
            var opened = Open(Files.Open(worldKey), token, snapshot, now);
            lock (gate) session = opened;
            return opened;
        }
        catch (Exception ex) when (ex is SqliteException or IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            LogTool.Error($"Ledger could not be opened for world '{worldKey}': {ex.Message}");
            return null;
        }
    }

    internal static LedgerSession Open(LedgerFile file, SaveToken? token, LedgerSnapshot? snapshot, DateTime now)
    {
        var writerConnection = file.OpenConnection(readOnly: false, LedgerSchema.WriterCacheKib);
        TimelineResolution resolution;
        TimelineChain chain;
        long head;
        try
        {
            resolution = Timelines.Resolve(writerConnection, token, snapshot, now);
            chain = Timelines.LoadChain(writerConnection, resolution.TimelineId);
            head = Timelines.GlobalHead(writerConnection);
        }
        catch
        {
            writerConnection.Dispose();
            throw;
        }

        var writer = new LedgerWriter(writerConnection, resolution.TimelineId, head);
        try
        {
            var query = new LedgerQuery(file.OpenConnection(readOnly: true, LedgerSchema.ReaderCacheKib), chain);
            var projection = EnvelopeProjection.Load(query);
            return new LedgerSession(file, resolution, writer, query, projection);
        }
        catch
        {
            writer.DisposeAsync().AsTask().GetAwaiter().GetResult();
            throw;
        }
    }

    // Flushes and closes the session, waiting up to the timeout for the writer to drain.
    public void Close(TimeSpan? timeout = null)
    {
        LedgerSession? closing;
        lock (gate)
        {
            closing = session;
            session = null;
        }
        if (closing is null) return;
        if (!closing.DisposeAsync().AsTask().Wait(timeout ?? TimeSpan.FromSeconds(5)))
        {
            LogTool.Warning("Ledger writer did not drain before the session was closed; the rest commits in the background");
            return;
        }
        LogTool.Debug($"Ledger closed: {closing.File.Path} at seq {closing.Head}, -wal left behind: {File.Exists(closing.File.Path + "-wal")}");
    }
}
