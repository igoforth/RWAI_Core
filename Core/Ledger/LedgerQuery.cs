using System.Globalization;
using AICore.Diagnostics;
using Microsoft.Data.Sqlite;

namespace AICore.Ledger;

// Typed reads over one reader connection, scoped to a timeline chain: every query sees the chain's rows and nothing
// from other branches. One connection serves every caller in turn (SQLite's serialized mode allows it; the lock
// keeps readers from interleaving on it), so the game thread, job callbacks and tests share this instance.
public sealed class LedgerQuery : IDisposable
{
    private const string ChainOnEvents = "json_each(@chain) c ON e.timeline_id = json_extract(c.value, '$[0]') AND e.seq <= json_extract(c.value, '$[1]')";
    private const string ChainOnState = "json_each(@chain) c ON s.timeline_id = json_extract(c.value, '$[0]') AND s.seq <= json_extract(c.value, '$[1]')";
    private const string ChainOnSalience = "json_each(@chain) c ON v.timeline_id = json_extract(c.value, '$[0]') AND v.seq <= json_extract(c.value, '$[1]')";
    private const string EventColumns = "e.seq, e.timeline_id, e.tick, e.kind, e.severity, e.fmt, e.payload";
    private const string StateColumns = "s.seq, s.timeline_id, s.kind, s.key, s.payload";
    private const string SalienceColumns = "v.seq, v.timeline_id, v.pawn, v.event_seq, v.score, v.decay, v.reason, v.openness";
    private const int SalienceWidth = 8;

    private readonly SqliteConnection connection;
    private readonly Lock gate = new();

    internal LedgerQuery(SqliteConnection connection, TimelineChain chain)
    {
        ArgumentNullException.ThrowIfNull(chain);
        this.connection = connection;
        Chain = chain;
    }

    public TimelineChain Chain { get; }

    public StateRow? LatestState(string kind, string key)
    {
        using var span = DevLog.Ledger.Method($"{kind} {key}");
        ArgumentNullException.ThrowIfNull(kind);
        ArgumentNullException.ThrowIfNull(key);
        lock (gate)
        {
            using var command = Command(
                $"SELECT {StateColumns} FROM state s CROSS JOIN {ChainOnState} WHERE s.kind = @kind AND s.key = @key ORDER BY s.seq DESC LIMIT 1;");
            _ = command.Parameters.AddWithValue("@kind", kind);
            _ = command.Parameters.AddWithValue("@key", key);
            using var reader = command.ExecuteReader();
            return reader.Read() ? ReadState(reader) : null;
        }
    }

    // The current value of every key of one kind, in key order.
    public IReadOnlyList<StateRow> LatestStates(string kind)
    {
        using var span = DevLog.Ledger.Method($"{kind}");
        ArgumentNullException.ThrowIfNull(kind);
        lock (gate)
        {
            using var command = Command(
                $"SELECT {StateColumns} FROM state s CROSS JOIN {ChainOnState} WHERE s.kind = @kind ORDER BY s.key, s.seq DESC;");
            _ = command.Parameters.AddWithValue("@kind", kind);
            using var reader = command.ExecuteReader();
            var rows = new List<StateRow>();
            string? lastKey = null;
            while (reader.Read())
            {
                var row = ReadState(reader);
                if (string.Equals(row.Key, lastKey, StringComparison.Ordinal)) continue;
                rows.Add(row);
                lastKey = row.Key;
            }
            return rows;
        }
    }

    // The current value of every (kind, key), in kind then key order: what a snapshot carries.
    public IReadOnlyList<StateRow> AllLatestStates()
    {
        using var span = DevLog.Ledger.Method($"");
        lock (gate)
        {
            using var command = Command($"SELECT {StateColumns} FROM state s CROSS JOIN {ChainOnState} ORDER BY s.kind, s.key, s.seq DESC;");
            using var reader = command.ExecuteReader();
            var rows = new List<StateRow>();
            (string Kind, string Key)? last = null;
            while (reader.Read())
            {
                var row = ReadState(reader);
                if (last == (row.Kind, row.Key)) continue;
                rows.Add(row);
                last = (row.Kind, row.Key);
            }
            return rows;
        }
    }

    public int CountStateKeys(string kind)
    {
        using var span = DevLog.Ledger.Method($"{kind}");
        ArgumentNullException.ThrowIfNull(kind);
        lock (gate)
        {
            using var command = Command($"SELECT COUNT(DISTINCT s.key) FROM state s CROSS JOIN {ChainOnState} WHERE s.kind = @kind;");
            _ = command.Parameters.AddWithValue("@kind", kind);
            return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
        }
    }

    // The hot path: a pawn's latest events from a tick on, newest first. Ordering by the junction's own key lets
    // the planner walk (pawn, seq) backwards and stop at the limit instead of sorting the pawn's whole history.
    public IReadOnlyList<StoredEvent> EventsForPawn(int pawn, long sinceTick, int limit = 50)
    {
        using var span = DevLog.Ledger.Method($"{pawn} since tick {sinceTick} limit {limit}");
        lock (gate)
        {
            using var command = Command(
                $"SELECT {EventColumns} FROM event_pawns p CROSS JOIN events e ON e.seq = p.seq CROSS JOIN {ChainOnEvents} " +
                "WHERE p.pawn = @pawn AND e.tick >= @since ORDER BY p.seq DESC LIMIT @limit;");
            _ = command.Parameters.AddWithValue("@pawn", pawn);
            _ = command.Parameters.AddWithValue("@since", sinceTick);
            _ = command.Parameters.AddWithValue("@limit", limit);
            return WithPawns(ReadEvents(command));
        }
    }

    public IReadOnlyList<StoredEvent> EventsByKind(EventKind kind, int limit = 50) => EventsByKind(kind, 0, limit);

    // The visible events of one kind from a tick on, newest first, with their pawns.
    public IReadOnlyList<StoredEvent> EventsByKind(EventKind kind, long sinceTick, int limit)
    {
        using var span = DevLog.Ledger.Method($"{kind} since tick {sinceTick} limit {limit}");
        lock (gate)
        {
            using var command = Command(
                $"SELECT {EventColumns} FROM events e CROSS JOIN {ChainOnEvents} WHERE e.kind = @kind AND e.tick >= @since ORDER BY e.seq DESC LIMIT @limit;");
            _ = command.Parameters.AddWithValue("@kind", (int)kind);
            _ = command.Parameters.AddWithValue("@since", sinceTick);
            _ = command.Parameters.AddWithValue("@limit", limit);
            return WithPawns(ReadEvents(command));
        }
    }

    // The current value of every kind under one key, in kind order: what a pawn's id resolves to.
    public IReadOnlyList<StateRow> LatestStatesForKey(string key)
    {
        using var span = DevLog.Ledger.Method($"{key}");
        ArgumentNullException.ThrowIfNull(key);
        lock (gate)
        {
            using var command = Command(
                $"SELECT {StateColumns} FROM state s CROSS JOIN {ChainOnState} WHERE s.key = @key ORDER BY s.kind, s.seq DESC;");
            _ = command.Parameters.AddWithValue("@key", key);
            using var reader = command.ExecuteReader();
            var rows = new List<StateRow>();
            string? lastKind = null;
            while (reader.Read())
            {
                var row = ReadState(reader);
                if (string.Equals(row.Kind, lastKind, StringComparison.Ordinal)) continue;
                rows.Add(row);
                lastKind = row.Kind;
            }
            return rows;
        }
    }

    // The pawn's visible events with sinceSeq < seq <= throughSeq, oldest first, with their pawns: the window a
    // consolidation sorts. When there are more than limit, the most severe are kept (ties to the newer event), so a
    // raid that floods the window keeps its deaths and drops its footnotes.
    public IReadOnlyList<StoredEvent> WindowEvents(int pawn, long sinceSeq, long throughSeq, int limit)
    {
        using var span = DevLog.Ledger.Method($"{pawn} {sinceSeq}..{throughSeq} limit {limit}");
        if (limit <= 0 || throughSeq <= sinceSeq) return [];
        lock (gate)
        {
            using var command = Command(
                $"SELECT {EventColumns} FROM event_pawns p CROSS JOIN events e ON e.seq = p.seq CROSS JOIN {ChainOnEvents} " +
                "WHERE p.pawn = @pawn AND p.seq > @since AND p.seq <= @through ORDER BY e.severity DESC, p.seq DESC LIMIT @limit;");
            _ = command.Parameters.AddWithValue("@pawn", pawn);
            _ = command.Parameters.AddWithValue("@since", sinceSeq);
            _ = command.Parameters.AddWithValue("@through", throughSeq);
            _ = command.Parameters.AddWithValue("@limit", limit);
            return WithPawns([.. ReadEvents(command).OrderBy(e => e.Seq)]);
        }
    }

    // The pawn's visible events nearest seq on either side (up to before earlier and after later, the event at seq
    // itself left out), oldest first, with their pawns: the context of one moment.
    public IReadOnlyList<StoredEvent> EventsAround(int pawn, long seq, int before, int after)
    {
        using var span = DevLog.Ledger.Method($"{pawn} around {seq} -{before} +{after}");
        lock (gate)
        {
            var found = new List<StoredEvent>();
            using (var earlier = Command(
                $"SELECT {EventColumns} FROM event_pawns p CROSS JOIN events e ON e.seq = p.seq CROSS JOIN {ChainOnEvents} " +
                "WHERE p.pawn = @pawn AND p.seq < @seq ORDER BY p.seq DESC LIMIT @limit;"))
            {
                _ = earlier.Parameters.AddWithValue("@pawn", pawn);
                _ = earlier.Parameters.AddWithValue("@seq", seq);
                _ = earlier.Parameters.AddWithValue("@limit", Math.Max(0, before));
                found.AddRange(ReadEvents(earlier));
            }
            using (var later = Command(
                $"SELECT {EventColumns} FROM event_pawns p CROSS JOIN events e ON e.seq = p.seq CROSS JOIN {ChainOnEvents} " +
                "WHERE p.pawn = @pawn AND p.seq > @seq ORDER BY p.seq LIMIT @limit;"))
            {
                _ = later.Parameters.AddWithValue("@pawn", pawn);
                _ = later.Parameters.AddWithValue("@seq", seq);
                _ = later.Parameters.AddWithValue("@limit", Math.Max(0, after));
                found.AddRange(ReadEvents(later));
            }
            return WithPawns([.. found.OrderBy(e => e.Seq)]);
        }
    }

    // The pawn's own death as the chain sees it, the newest when several were recorded, with its pawns; null when the
    // ledger holds none. Deaths the pawn only caused or saw are left out.
    public StoredEvent? DeathOf(int pawn)
    {
        using var span = DevLog.Ledger.Method($"{pawn}");
        lock (gate)
        {
            using var command = Command(
                $"SELECT {EventColumns} FROM event_pawns p CROSS JOIN events e ON e.seq = p.seq CROSS JOIN {ChainOnEvents} " +
                "WHERE p.pawn = @pawn AND e.kind = @kind ORDER BY p.seq DESC LIMIT 20;");
            _ = command.Parameters.AddWithValue("@pawn", pawn);
            _ = command.Parameters.AddWithValue("@kind", (int)EventKind.Death);
            foreach (var stored in ReadEvents(command))
            {
                if (stored.DecodePayload() is EventPayload.Death death && death.Pawn.Id == pawn)
                    return WithPawns([stored])[0];
            }
            return null;
        }
    }

    // The newest visible events with their pawns, newest first. Each chain entry is read through its own bounded
    // index walk and the results merged, so the cost is depth times limit rather than a sort of the whole history.
    public IReadOnlyList<StoredEvent> RecentEvents(int limit)
    {
        using var span = DevLog.Ledger.Method($"limit {limit}");
        lock (gate)
        {
            var merged = new List<StoredEvent>();
            foreach (var (timelineId, upToSeq) in Chain.Entries)
            {
                using var command = Command(
                    $"SELECT {EventColumns} FROM events e WHERE e.timeline_id = @timeline AND e.seq <= @upto ORDER BY e.seq DESC LIMIT @limit;");
                _ = command.Parameters.AddWithValue("@timeline", timelineId);
                _ = command.Parameters.AddWithValue("@upto", upToSeq);
                _ = command.Parameters.AddWithValue("@limit", limit);
                merged.AddRange(ReadEvents(command));
            }
            var events = merged.OrderByDescending(e => e.Seq).Take(limit).ToList();
            return AttachPawns(events);
        }
    }

    public IReadOnlyDictionary<EventKind, long> CountByKind()
    {
        using var span = DevLog.Ledger.Method($"");
        lock (gate)
        {
            using var command = Command($"SELECT e.kind, COUNT(*) FROM json_each(@chain) c CROSS JOIN events e ON e.timeline_id = json_extract(c.value, '$[0]') AND e.seq <= json_extract(c.value, '$[1]') GROUP BY e.kind;");
            using var reader = command.ExecuteReader();
            var counts = new Dictionary<EventKind, long>();
            while (reader.Read())
                counts[(EventKind)reader.GetInt32(0)] = reader.GetInt64(1);
            return counts;
        }
    }

    // Every event the chain can see: the ancestry predicate on its own.
    public long CountVisibleEvents()
    {
        using var span = DevLog.Ledger.Method($"");
        lock (gate)
        {
            using var command = Command("SELECT COUNT(*) FROM json_each(@chain) c CROSS JOIN events e ON e.timeline_id = json_extract(c.value, '$[0]') AND e.seq <= json_extract(c.value, '$[1]');");
            return Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture);
        }
    }

    // Events of one kind whose payload field equals the value, newest first, through the payload index that
    // LedgerSession.EnsurePayloadIndexAsync built for (kind, path). The index is named outright: without table
    // statistics the planner would take the (kind, tick) index for the ORDER BY and test every row of the kind.
    public IReadOnlyList<StoredEvent> EventsWhere(EventKind kind, string jsonPath, string value, int limit = 50)
    {
        using var span = DevLog.Ledger.Method($"{kind} {jsonPath} = {value} limit {limit}");
        ArgumentNullException.ThrowIfNull(value);
        var index = LedgerSchema.PayloadIndexName(kind, jsonPath);
        var expression = LedgerSchema.PayloadIndexExpression(jsonPath);
        lock (gate)
        {
            using var command = connection.CreateCommand();
#pragma warning disable CA2100 // the index name and expression derive from a validated path and the kind from an enum number; the value is a parameter
            command.CommandText =
                $"SELECT {EventColumns} FROM events e INDEXED BY {index} CROSS JOIN {ChainOnEvents} WHERE e.kind = {(int)kind} AND {expression} = @value ORDER BY e.tick DESC LIMIT @limit;";
#pragma warning restore CA2100
            _ = command.Parameters.AddWithValue("@chain", Chain.Json);
            _ = command.Parameters.AddWithValue("@value", value);
            _ = command.Parameters.AddWithValue("@limit", limit);
            return WithPawns(ReadEvents(command));
        }
    }

    // The visible salience of one event for one pawn: the latest row along the chain, so a re-score on this branch
    // wins over its ancestors' and a score written on a sibling branch is never seen.
    public SalienceRow? LatestSalience(int pawn, long eventSeq)
    {
        using var span = DevLog.Ledger.Method($"{pawn} event {eventSeq}");
        lock (gate)
        {
            using var command = Command(
                $"SELECT {SalienceColumns} FROM salience v CROSS JOIN {ChainOnSalience} WHERE v.pawn = @pawn AND v.event_seq = @event ORDER BY v.seq DESC LIMIT 1;");
            _ = command.Parameters.AddWithValue("@pawn", pawn);
            _ = command.Parameters.AddWithValue("@event", eventSeq);
            using var reader = command.ExecuteReader();
            return reader.Read() ? ReadSalience(reader, 0) : null;
        }
    }

    // The visible salience of every event after sinceSeq that the pawn has a score for, one row per event, newest
    // event first. Passing the seq a consolidation went through resumes exactly after it.
    public IReadOnlyList<SalienceRow> SalienceForPawn(int pawn, long sinceSeq = 0)
    {
        using var span = DevLog.Ledger.Method($"{pawn} since {sinceSeq}");
        lock (gate)
        {
            using var command = Command(
                $"SELECT {SalienceColumns} FROM salience v CROSS JOIN {ChainOnSalience} WHERE v.pawn = @pawn AND v.event_seq > @since ORDER BY v.event_seq DESC, v.seq DESC;");
            _ = command.Parameters.AddWithValue("@pawn", pawn);
            _ = command.Parameters.AddWithValue("@since", sinceSeq);
            using var reader = command.ExecuteReader();
            var rows = new List<SalienceRow>();
            while (reader.Read())
            {
                var row = ReadSalience(reader, 0);
                if (rows.Count > 0 && rows[^1].EventSeq == row.EventSeq) continue;
                rows.Add(row);
            }
            return rows;
        }
    }

    // The visible salience of every (pawn, event), in pawn then event order: what a snapshot carries.
    public IReadOnlyList<SalienceRow> AllLatestSalience()
    {
        using var span = DevLog.Ledger.Method($"");
        lock (gate)
        {
            using var command = Command($"SELECT {SalienceColumns} FROM salience v CROSS JOIN {ChainOnSalience} ORDER BY v.pawn, v.event_seq, v.seq DESC;");
            using var reader = command.ExecuteReader();
            var rows = new List<SalienceRow>();
            while (reader.Read())
            {
                var row = ReadSalience(reader, 0);
                if (rows.Count > 0 && rows[^1].Pawn == row.Pawn && rows[^1].EventSeq == row.EventSeq) continue;
                rows.Add(row);
            }
            return rows;
        }
    }

    // A pawn's top memories: the visible salience of each event the pawn has a score for, weighted by
    // PawnMemory.Decay (score halved every half-life of the event's age, the half-life taken from the policy for the
    // row's decay class, a Permanent row keeping its score), heaviest first, ties to the newer event.
    // The weight is computed here rather than in SQL because SQLite's pow/exp exist only in builds compiled with
    // SQLITE_ENABLE_MATH_FUNCTIONS, which the server's system SQLite need not be, and both sides must rank alike.
    // The fetch is one walk of the pawn's (pawn, event_seq, seq) index range, so it is bounded by how many events
    // the pawn has been scored on, not by the size of the ledger; a score of 0 never ranks. throughSeq keeps only
    // events at or before that seq (a rebuild window's anchors, as the server's top_memories ranks them).
    public IReadOnlyList<PawnMemory> TopMemories(int pawn, int limit, long nowTick, DecayPolicy? policy = null, long? throughSeq = null)
    {
        using var span = DevLog.Ledger.Method($"{pawn} limit {limit} tick {nowTick} through {throughSeq}");
        policy ??= DecayPolicy.Default;
        if (limit <= 0) return [];
        lock (gate)
        {
            using var command = Command(
                $"SELECT {SalienceColumns}, {EventColumns} FROM salience v CROSS JOIN {ChainOnSalience} CROSS JOIN events e ON e.seq = v.event_seq " +
                "WHERE v.pawn = @pawn ORDER BY v.event_seq DESC, v.seq DESC;");
            _ = command.Parameters.AddWithValue("@pawn", pawn);
            var candidates = new List<PawnMemory>();
            using (var reader = command.ExecuteReader())
            {
                long lastEvent = 0;
                while (reader.Read())
                {
                    var salience = ReadSalience(reader, 0);
                    if (salience.EventSeq == lastEvent) continue;
                    lastEvent = salience.EventSeq;
                    if (salience.Score == 0 || salience.EventSeq > throughSeq) continue;
                    var stored = ReadEvent(reader, SalienceWidth);
                    candidates.Add(new PawnMemory(stored, salience, PawnMemory.Decay(salience.Score, salience.Decay, stored.Tick, nowTick, policy)));
                }
            }
            var top = candidates.OrderByDescending(m => m.Weight).ThenByDescending(m => m.Event.Seq).Take(limit).ToList();
            var pawns = PawnsOf(top.Select(m => m.Event.Seq));
            return [.. top.Select(m => m with { Event = m.Event with { Pawns = pawns[m.Event.Seq] } })];
        }
    }

    // How many visible events concern the pawn after sinceSeq, and the newest of them: the bounds of the window a
    // consolidation sorts. Walks the pawn's (pawn, seq) range once.
    public PawnWindow PawnWindow(int pawn, long sinceSeq)
    {
        using var span = DevLog.Ledger.Method($"{pawn} since {sinceSeq}");
        lock (gate)
        {
            using var command = Command(
                $"SELECT COUNT(*), COALESCE(MAX(p.seq), 0) FROM event_pawns p CROSS JOIN events e ON e.seq = p.seq CROSS JOIN {ChainOnEvents} " +
                "WHERE p.pawn = @pawn AND p.seq > @since;");
            _ = command.Parameters.AddWithValue("@pawn", pawn);
            _ = command.Parameters.AddWithValue("@since", sinceSeq);
            using var reader = command.ExecuteReader();
            _ = reader.Read();
            return new PawnWindow(sinceSeq, Math.Max(sinceSeq, reader.GetInt64(1)), reader.GetInt32(0));
        }
    }

    // The seqs of the pawn's visible events after a seq, oldest first: the windows of a consolidation that re-sorts
    // the pawn's history from the start.
    public IReadOnlyList<long> PawnEventSeqs(int pawn, long sinceSeq)
    {
        using var span = DevLog.Ledger.Method($"{pawn} since {sinceSeq}");
        lock (gate)
        {
            using var command = Command(
                $"SELECT p.seq FROM event_pawns p CROSS JOIN events e ON e.seq = p.seq CROSS JOIN {ChainOnEvents} " +
                "WHERE p.pawn = @pawn AND p.seq > @since ORDER BY p.seq;");
            _ = command.Parameters.AddWithValue("@pawn", pawn);
            _ = command.Parameters.AddWithValue("@since", sinceSeq);
            using var reader = command.ExecuteReader();
            var seqs = new List<long>();
            while (reader.Read()) seqs.Add(reader.GetInt64(0));
            return seqs;
        }
    }

    // The visible events with the given seqs, with their pawns, oldest first.
    public IReadOnlyList<StoredEvent> EventsBySeq(IEnumerable<long> seqs)
    {
        using var span = DevLog.Ledger.Method($"");
        ArgumentNullException.ThrowIfNull(seqs);
        var json = SeqJson(seqs);
        lock (gate)
        {
            using var command = Command(
                $"SELECT {EventColumns} FROM events e CROSS JOIN {ChainOnEvents} WHERE e.seq IN (SELECT value FROM json_each(@seqs)) ORDER BY e.seq;");
            _ = command.Parameters.AddWithValue("@seqs", json);
            return WithPawns(ReadEvents(command));
        }
    }

    // Every caller passes SQL assembled from this file's constants; values travel as parameters.
    private SqliteCommand Command(string sql)
    {
        var command = connection.CreateCommand();
#pragma warning disable CA2100 // constant SQL from the callers above
        command.CommandText = sql;
#pragma warning restore CA2100
        _ = command.Parameters.AddWithValue("@chain", Chain.Json);
        return command;
    }

    private static List<StoredEvent> ReadEvents(SqliteCommand command)
    {
        using var reader = command.ExecuteReader();
        var events = new List<StoredEvent>();
        while (reader.Read())
            events.Add(ReadEvent(reader, 0));
        return events;
    }

    private static StoredEvent ReadEvent(SqliteDataReader reader, int at) =>
        new(reader.GetInt64(at),
            reader.GetString(at + 1),
            reader.GetInt64(at + 2),
            (EventKind)reader.GetInt32(at + 3),
            reader.GetInt32(at + 4),
            reader.GetInt32(at + 5),
            reader.GetString(at + 6));

    private static SalienceRow ReadSalience(SqliteDataReader reader, int at) =>
        new(reader.GetInt64(at),
            reader.GetString(at + 1),
            reader.GetInt32(at + 2),
            reader.GetInt64(at + 3),
            reader.GetInt32(at + 4),
            (MemoryDecay)reader.GetInt32(at + 5),
            reader.IsDBNull(at + 6) ? null : reader.GetString(at + 6),
            reader.IsDBNull(at + 7) ? null : (MemoryOpenness)reader.GetInt32(at + 7));

    private static string SeqJson(IEnumerable<long> seqs) =>
        "[" + string.Join(',', seqs.Select(seq => seq.ToString(CultureInfo.InvariantCulture))) + "]";

    // Scattered events with their pawns, which live in event_pawns rather than on the event row.
    private List<StoredEvent> WithPawns(List<StoredEvent> events)
    {
        var pawns = PawnsOf(events.Select(e => e.Seq));
        return [.. events.Select(e => e with { Pawns = pawns[e.Seq] })];
    }

    // The pawns of scattered events, looked up through (seq) one event at a time rather than as a seq range.
    private Dictionary<long, IReadOnlyList<EventPawn>> PawnsOf(IEnumerable<long> seqs)
    {
        var bySeq = seqs.Distinct().ToDictionary(seq => seq, _ => new List<EventPawn>());
        if (bySeq.Count > 0)
        {
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT seq, pawn, role FROM event_pawns WHERE seq IN (SELECT value FROM json_each(@seqs)) ORDER BY seq, pawn;";
            _ = command.Parameters.AddWithValue("@seqs", SeqJson(bySeq.Keys));
            using var reader = command.ExecuteReader();
            while (reader.Read())
                bySeq[reader.GetInt64(0)].Add(new EventPawn(reader.GetInt32(1), (PawnRole)reader.GetInt32(2)));
        }
        return bySeq.ToDictionary(pair => pair.Key, pair => (IReadOnlyList<EventPawn>)pair.Value);
    }

    private static StateRow ReadState(SqliteDataReader reader) =>
        new(reader.GetInt64(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetString(4));

    private List<StoredEvent> AttachPawns(List<StoredEvent> events)
    {
        if (events.Count == 0) return events;
        var bySeq = events.ToDictionary(e => e.Seq, _ => new List<EventPawn>());
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT seq, pawn, role FROM event_pawns WHERE seq BETWEEN @min AND @max;";
        _ = command.Parameters.AddWithValue("@min", events.Min(e => e.Seq));
        _ = command.Parameters.AddWithValue("@max", events.Max(e => e.Seq));
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            if (bySeq.TryGetValue(reader.GetInt64(0), out var pawns))
                pawns.Add(new EventPawn(reader.GetInt32(1), (PawnRole)reader.GetInt32(2)));
        }
        return [.. events.Select(e => e with { Pawns = bySeq[e.Seq] })];
    }

    public void Dispose() => connection.Dispose();
}
