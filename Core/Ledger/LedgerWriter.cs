using System.Globalization;
using System.Threading.Channels;
using AICore.Diagnostics;
using Microsoft.Data.Sqlite;

namespace AICore.Ledger;

// The single writer for one ledger file. Producers on any thread hand over rows through a bounded channel and get
// the row's seq back at once; one task drains the channel into batched transactions. Sequence numbers are one
// counter for the whole file (events, state and salience share it), assigned under a lock in enqueue order, so a watermark
// taken by SavePoint covers every row enqueued before it. A writer that hits a database error stops writing and
// discards what follows, reporting Faulted, so producers never block on a dead writer.
public sealed class LedgerWriter : IAsyncDisposable
{
    public const int MaxBatch = 500;
    public const int QueueCapacity = 16 * 1024;

    private readonly SqliteConnection connection;
    private readonly SqliteCommand insertEvent;
    private readonly SqliteCommand insertPawn;
    private readonly SqliteCommand insertState;
    private readonly SqliteCommand insertSalience;
    private readonly SqliteCommand insertSavePoint;
    private readonly Channel<Command> queue = Channel.CreateBounded<Command>(new BoundedChannelOptions(QueueCapacity)
    {
        SingleReader = true,
        FullMode = BoundedChannelFullMode.Wait,
    });
    private readonly Lock gate = new();
    private readonly Task drain;
    private long head;
    private volatile bool faulted;
    private bool disposed;

    internal LedgerWriter(SqliteConnection connection, string timelineId, long head)
    {
        ArgumentNullException.ThrowIfNull(timelineId);
        this.connection = connection;
        TimelineId = timelineId;
        this.head = head;
        insertEvent = Prepare("INSERT INTO events(seq, timeline_id, tick, kind, severity, fmt, payload) VALUES (@seq, @timeline, @tick, @kind, @severity, @fmt, @payload);",
            "@seq", "@timeline", "@tick", "@kind", "@severity", "@fmt", "@payload");
        // one row per pawn and event: a pawn listed twice (doer and witness, say) keeps the first role
        insertPawn = Prepare("INSERT OR IGNORE INTO event_pawns(pawn, seq, role) VALUES (@pawn, @seq, @role);", "@pawn", "@seq", "@role");
        insertState = Prepare("INSERT INTO state(seq, timeline_id, kind, key, payload) VALUES (@seq, @timeline, @kind, @key, @payload);",
            "@seq", "@timeline", "@kind", "@key", "@payload");
        insertSalience = Prepare("INSERT INTO salience(seq, timeline_id, pawn, event_seq, score, decay, reason, openness) VALUES (@seq, @timeline, @pawn, @event_seq, @score, @decay, @reason, @openness);",
            "@seq", "@timeline", "@pawn", "@event_seq", "@score", "@decay", "@reason", "@openness");
        insertSavePoint = Prepare("INSERT INTO save_points(timeline_id, seq, saved_at, save_name) VALUES (@timeline, @seq, @saved_at, @save_name);",
            "@timeline", "@seq", "@saved_at", "@save_name");
        drain = Task.Run(DrainAsync);
    }

    public string TimelineId { get; }

    // The last seq handed out; everything up to it is committed once FlushAsync completes.
    public long Head => Volatile.Read(ref head);

    public bool Faulted => faulted;

    public string? FaultMessage { get; private set; }

    public long Append(EventEnvelope envelope)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        return Enqueue(seq => new Command.Event(seq, envelope.Tick, envelope.Kind, envelope.Severity, envelope.Payload.ToJson(), envelope.Pawns));
    }

    public long SetState(string kind, string key, string payloadJson)
    {
        ArgumentNullException.ThrowIfNull(kind);
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(payloadJson);
        return Enqueue(seq => new Command.State(seq, kind, key, payloadJson));
    }

    // How much an event matters to one pawn and how long that lasts; a later call for the same (pawn, event)
    // supersedes this one, class and openness included (a null openness is "not judged").
    public long Salience(int pawn, long eventSeq, int score, MemoryDecay decay, string? reason, MemoryOpenness? openness = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(score, SalienceRow.MinScore);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(score, SalienceRow.MaxScore);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(eventSeq);
        if (!Enum.IsDefined(decay)) throw new ArgumentOutOfRangeException(nameof(decay), decay, "unknown decay class");
        if (openness is { } judged && !Enum.IsDefined(judged)) throw new ArgumentOutOfRangeException(nameof(openness), openness, "unknown openness");
        return Enqueue(seq => new Command.Salience(seq, pawn, eventSeq, score, decay, reason, openness));
    }

    // Records that a save was written at the current head and returns that head: the save's watermark.
    public long SavePoint(string? saveName, DateTime savedAt)
    {
        lock (gate)
        {
            if (faulted) return head;
            Write(new Command.SavePoint(head, savedAt, saveName));
            return head;
        }
    }

    // Builds a partial json_extract index for one payload field of one kind, in line with the rows before it.
    public Task EnsurePayloadIndexAsync(EventKind kind, string jsonPath)
    {
        _ = LedgerSchema.PayloadIndexName(kind, jsonPath);
        var command = new Command.Index(kind, jsonPath);
        lock (gate)
        {
            if (faulted || disposed) return Task.CompletedTask;
            Write(command);
        }
        return command.Completion.Task;
    }

    // Completes once every row enqueued before the call is committed (or discarded, when faulted).
    public Task FlushAsync() => Signal(checkpoint: false);

    // Flush, then fold the WAL back into the main file.
    public Task CheckpointAsync() => Signal(checkpoint: true);

    private Task Signal(bool checkpoint)
    {
        var signal = new Command.Signal(checkpoint);
        lock (gate)
        {
            if (disposed) return Task.CompletedTask;
            Write(signal);
        }
        return signal.Completion.Task;
    }

    private long Enqueue(Func<long, Command> make)
    {
        lock (gate)
        {
            if (faulted || disposed) return 0;
            var seq = ++head;
            Write(make(seq));
            return seq;
        }
    }

    // Blocks the producer only when the queue is full, which means the writer is thousands of rows behind.
    private void Write(Command command)
    {
        if (!queue.Writer.TryWrite(command))
            queue.Writer.WriteAsync(command).AsTask().GetAwaiter().GetResult();
    }

    private async Task DrainAsync()
    {
        var batch = new List<Command>(MaxBatch);
        var signals = new List<Command.Signal>();
        while (await queue.Reader.WaitToReadAsync().ConfigureAwait(false))
        {
            batch.Clear();
            signals.Clear();
            while (batch.Count < MaxBatch && queue.Reader.TryRead(out var command))
            {
                if (command is Command.Signal signal) signals.Add(signal);
                else batch.Add(command);
            }

            if (!faulted && batch.Count > 0)
            {
                try
                {
                    Commit(batch);
                }
                catch (Exception ex) when (ex is SqliteException or InvalidOperationException or IOException)
                {
                    faulted = true;
                    FaultMessage = ex.Message;
                    LogTool.Error($"Ledger writer stopped after a database error; later rows are discarded: {ex.Message}");
                }
            }
            foreach (var index in batch.OfType<Command.Index>())
                _ = index.Completion.TrySetResult();

            foreach (var signal in signals)
            {
                if (signal.Checkpoint && !faulted) TryCheckpoint();
                _ = signal.Completion.TrySetResult();
            }
        }
    }

    private void Commit(List<Command> batch)
    {
        using var span = DevLog.Ledger.Method($"{batch.Count} rows");
        using var transaction = connection.BeginTransaction();
        insertEvent.Transaction = transaction;
        insertPawn.Transaction = transaction;
        insertState.Transaction = transaction;
        insertSalience.Transaction = transaction;
        insertSavePoint.Transaction = transaction;
        foreach (var command in batch)
        {
            switch (command)
            {
                case Command.Event e:
                    insertEvent.Parameters["@seq"].Value = e.Seq;
                    insertEvent.Parameters["@timeline"].Value = TimelineId;
                    insertEvent.Parameters["@tick"].Value = e.Tick;
                    insertEvent.Parameters["@kind"].Value = (int)e.Kind;
                    insertEvent.Parameters["@severity"].Value = e.Severity;
                    insertEvent.Parameters["@fmt"].Value = EventPayload.Format;
                    insertEvent.Parameters["@payload"].Value = e.PayloadJson;
                    _ = insertEvent.ExecuteNonQuery();
                    foreach (var pawn in e.Pawns)
                    {
                        insertPawn.Parameters["@pawn"].Value = pawn.Pawn;
                        insertPawn.Parameters["@seq"].Value = e.Seq;
                        insertPawn.Parameters["@role"].Value = (int)pawn.Role;
                        _ = insertPawn.ExecuteNonQuery();
                    }
                    break;
                case Command.State s:
                    insertState.Parameters["@seq"].Value = s.Seq;
                    insertState.Parameters["@timeline"].Value = TimelineId;
                    insertState.Parameters["@kind"].Value = s.Kind;
                    insertState.Parameters["@key"].Value = s.Key;
                    insertState.Parameters["@payload"].Value = s.PayloadJson;
                    _ = insertState.ExecuteNonQuery();
                    break;
                case Command.Salience v:
                    insertSalience.Parameters["@seq"].Value = v.Seq;
                    insertSalience.Parameters["@timeline"].Value = TimelineId;
                    insertSalience.Parameters["@pawn"].Value = v.Pawn;
                    insertSalience.Parameters["@event_seq"].Value = v.EventSeq;
                    insertSalience.Parameters["@score"].Value = v.Score;
                    insertSalience.Parameters["@decay"].Value = (int)v.Decay;
                    insertSalience.Parameters["@reason"].Value = v.Reason is null ? DBNull.Value : v.Reason;
                    insertSalience.Parameters["@openness"].Value = v.Openness is { } openness ? (int)openness : (object)DBNull.Value;
                    _ = insertSalience.ExecuteNonQuery();
                    break;
                case Command.Index x:
                    LedgerSchema.EnsurePayloadIndex(connection, transaction, x.Kind, x.JsonPath);
                    break;
                case Command.SavePoint p:
                    insertSavePoint.Parameters["@timeline"].Value = TimelineId;
                    insertSavePoint.Parameters["@seq"].Value = p.Seq;
                    insertSavePoint.Parameters["@saved_at"].Value = p.SavedAt.ToString("O", CultureInfo.InvariantCulture);
                    insertSavePoint.Parameters["@save_name"].Value = p.SaveName is null ? DBNull.Value : p.SaveName;
                    _ = insertSavePoint.ExecuteNonQuery();
                    break;
                default:
                    throw new InvalidOperationException($"unexpected ledger command {command.GetType().Name}");
            }
        }
        transaction.Commit();
    }

    private void TryCheckpoint(bool truncate = false)
    {
        try
        {
            var (busy, frames, checkpointed) = LedgerSchema.Checkpoint(connection, truncate);
            if (truncate) LogTool.Debug($"Ledger closing checkpoint: busy {busy}, {frames} frames, {checkpointed} checkpointed");
        }
        catch (SqliteException ex)
        {
            LogTool.Warning($"Ledger checkpoint failed: {ex.Message}");
        }
    }

    // The INSERT statements above, prepared once; values travel as parameters.
    private SqliteCommand Prepare(string sql, params string[] parameters)
    {
        var command = connection.CreateCommand();
#pragma warning disable CA2100 // constant SQL from the constructor
        command.CommandText = sql;
#pragma warning restore CA2100
        foreach (var name in parameters)
            _ = command.Parameters.Add(new SqliteParameter(name, null));
        return command;
    }

    public async ValueTask DisposeAsync()
    {
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            queue.Writer.Complete();
        }
        await drain.ConfigureAwait(false);
        if (!faulted) TryCheckpoint(truncate: true);
        insertEvent.Dispose();
        insertPawn.Dispose();
        insertState.Dispose();
        insertSalience.Dispose();
        insertSavePoint.Dispose();
        connection.Dispose();
    }

    private abstract record Command
    {
        public sealed record Event(long Seq, long Tick, EventKind Kind, int Severity, string PayloadJson, IReadOnlyList<EventPawn> Pawns) : Command;

        public sealed record State(long Seq, string Kind, string Key, string PayloadJson) : Command;

        public sealed record Salience(long Seq, int Pawn, long EventSeq, int Score, MemoryDecay Decay, string? Reason, MemoryOpenness? Openness) : Command;

        public sealed record SavePoint(long Seq, DateTime SavedAt, string? SaveName) : Command;

        public sealed record Index(EventKind Kind, string JsonPath) : Command
        {
            public TaskCompletionSource Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        public sealed record Signal(bool Checkpoint) : Command
        {
            public TaskCompletionSource Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }
    }
}
