namespace AICore.Ledger;

// One game's view of its ledger: the resolved timeline, the chain it can see, the writer for its rows and the
// reader for everything else. State written through the session is readable at once through a write-through
// cache, so a caller never waits on the writer's batch to see its own value. Opened by LedgerHost at FinalizeInit,
// closed when the game is left.
public sealed class LedgerSession : IAsyncDisposable
{
    private static readonly TimeSpan CountFlushTimeout = TimeSpan.FromSeconds(1);

    private readonly LedgerWriter writer;
    private readonly LedgerQuery query;
    private readonly EnvelopeProjection projection;
    private readonly Lock cacheGate = new();
    private readonly Dictionary<(string Kind, string Key), StateRow> stateCache = [];
    private readonly Dictionary<string, int> keyCounts = new(StringComparer.Ordinal);

    internal LedgerSession(LedgerFile file, TimelineResolution resolution, LedgerWriter writer, LedgerQuery query, EnvelopeProjection projection)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(resolution);
        File = file;
        Resolution = resolution;
        this.writer = writer;
        this.query = query;
        this.projection = projection;
    }

    public LedgerFile File { get; }

    public TimelineResolution Resolution { get; }

    public string TimelineId => writer.TimelineId;

    public TimelineChain Chain => query.Chain;

    public long Head => writer.Head;

    public bool WriterFaulted => writer.Faulted;

    public string? WriterFault => writer.FaultMessage;

    public EnvelopeProjection Projection => projection;

    public LedgerQuery Query => query;

    public long Append(EventEnvelope envelope)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        var seq = writer.Append(envelope);
        if (seq > 0) projection.Add(seq, envelope);
        return seq;
    }

    public long SetState(string kind, string key, string payloadJson)
    {
        ArgumentNullException.ThrowIfNull(kind);
        ArgumentNullException.ThrowIfNull(key);
        var seq = writer.SetState(kind, key, payloadJson);
        if (seq <= 0) return seq;
        lock (cacheGate)
        {
            stateCache[(kind, key)] = new StateRow(seq, TimelineId, kind, key, payloadJson);
            _ = keyCounts.Remove(kind);
        }
        return seq;
    }

    // How much an event matters to one pawn (0 to 10), how long that lasts and why; a later call for the same pair
    // supersedes it, class included, on this timeline and its descendants. Readable through Query once the writer commits.
    public long SetSalience(int pawn, long eventSeq, int score, MemoryDecay decay, string? reason, MemoryOpenness? openness = null) =>
        writer.Salience(pawn, eventSeq, score, decay, reason, openness);

    public StateRow? LatestState(string kind, string key)
    {
        ArgumentNullException.ThrowIfNull(kind);
        ArgumentNullException.ThrowIfNull(key);
        lock (cacheGate)
        {
            if (stateCache.TryGetValue((kind, key), out var cached)) return cached;
        }
        var row = query.LatestState(kind, key);
        if (row is null) return null;
        lock (cacheGate)
        {
            // a value written meanwhile is newer than what the database answered
            return stateCache.TryGetValue((kind, key), out var written) ? written : stateCache[(kind, key)] = row;
        }
    }

    // How many keys of a kind have a visible value; counted once per change, since status lines ask every frame.
    public int CountStateKeys(string kind)
    {
        ArgumentNullException.ThrowIfNull(kind);
        lock (cacheGate)
        {
            if (keyCounts.TryGetValue(kind, out var known)) return known;
        }
        // the write that invalidated the count may still be queued; the reader only sees committed rows
        if (!writer.FlushAsync().Wait(CountFlushTimeout))
            LogTool.Warning($"Ledger writer did not commit within {CountFlushTimeout.TotalSeconds:0.#} s; the {kind} count may be short until it does");
        var count = query.CountStateKeys(kind);
        lock (cacheGate)
        {
            return keyCounts.TryGetValue(kind, out var known) ? known : keyCounts[kind] = count;
        }
    }

    public IReadOnlyList<StoredEvent> EventsForPawn(int pawn, long sinceTick, int limit = 50) => query.EventsForPawn(pawn, sinceTick, limit);

    // Completes once every row written so far is committed.
    public Task FlushAsync() => writer.FlushAsync();

    // Flushes, then moves the WAL into the file.
    public Task CheckpointAsync() => writer.CheckpointAsync();

    public Task EnsurePayloadIndexAsync(EventKind kind, string jsonPath) => writer.EnsurePayloadIndexAsync(kind, jsonPath);

    // Records the save at the current head, waits for the rows before it to reach the file (bounded), asks for a
    // checkpoint behind them, and returns the watermark the save carries.
    public long SavePoint(string? saveName, DateTime savedAt, TimeSpan flushTimeout)
    {
        var watermark = writer.SavePoint(saveName, savedAt);
        var flushed = writer.CheckpointAsync();
        if (!flushed.Wait(flushTimeout))
            LogTool.Warning($"Ledger did not finish writing within {flushTimeout.TotalSeconds:0.#} s of the save; the save's watermark {watermark} is ahead of the file until it does");
        return watermark;
    }

    public LedgerSnapshot BuildSnapshot(string modVersion, string worldSeed, long watermark, int budgetBytes = LedgerSnapshot.DefaultBudgetBytes, int memoriesPerPawn = LedgerSnapshot.DefaultMemoriesPerPawn) =>
        LedgerSnapshot.Build(query, modVersion, worldSeed, watermark, budgetBytes, memoriesPerPawn: memoriesPerPawn);

    // The reader goes first so the writer's connection is the last one on the file: its closing checkpoint then
    // leaves no -wal or -shm behind (a read-only connection cannot checkpoint, so closing it last would keep them).
    public async ValueTask DisposeAsync()
    {
        query.Dispose();
        await writer.DisposeAsync().ConfigureAwait(false);
    }
}
