using System.Globalization;
using Microsoft.Data.Sqlite;

namespace AICore.Ledger;

// Typed reads over one reader connection, scoped to a timeline chain: every query sees the chain's rows and nothing
// from other branches. One connection serves every caller in turn (SQLite's serialized mode allows it; the lock
// keeps readers from interleaving on it), so the game thread, job callbacks and tests share this instance.
public sealed class LedgerQuery : IDisposable
{
    private const string ChainOnEvents = "json_each(@chain) c ON e.timeline_id = json_extract(c.value, '$[0]') AND e.seq <= json_extract(c.value, '$[1]')";
    private const string ChainOnState = "json_each(@chain) c ON s.timeline_id = json_extract(c.value, '$[0]') AND s.seq <= json_extract(c.value, '$[1]')";
    private const string EventColumns = "e.seq, e.timeline_id, e.tick, e.kind, e.severity, e.score, e.fmt, e.payload";
    private const string StateColumns = "s.seq, s.timeline_id, s.kind, s.key, s.payload";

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
        lock (gate)
        {
            using var command = Command(
                $"SELECT {EventColumns} FROM event_pawns p CROSS JOIN events e ON e.seq = p.seq CROSS JOIN {ChainOnEvents} " +
                "WHERE p.pawn = @pawn AND e.tick >= @since ORDER BY p.seq DESC LIMIT @limit;");
            _ = command.Parameters.AddWithValue("@pawn", pawn);
            _ = command.Parameters.AddWithValue("@since", sinceTick);
            _ = command.Parameters.AddWithValue("@limit", limit);
            return ReadEvents(command);
        }
    }

    public IReadOnlyList<StoredEvent> EventsByKind(EventKind kind, int limit = 50)
    {
        lock (gate)
        {
            using var command = Command(
                $"SELECT {EventColumns} FROM events e CROSS JOIN {ChainOnEvents} WHERE e.kind = @kind ORDER BY e.seq DESC LIMIT @limit;");
            _ = command.Parameters.AddWithValue("@kind", (int)kind);
            _ = command.Parameters.AddWithValue("@limit", limit);
            return ReadEvents(command);
        }
    }

    // The newest visible events with their pawns, newest first. Each chain entry is read through its own bounded
    // index walk and the results merged, so the cost is depth times limit rather than a sort of the whole history.
    public IReadOnlyList<StoredEvent> RecentEvents(int limit)
    {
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
            return ReadEvents(command);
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
        {
            events.Add(new StoredEvent(
                reader.GetInt64(0),
                reader.GetString(1),
                reader.GetInt64(2),
                (EventKind)reader.GetInt32(3),
                reader.GetInt32(4),
                reader.IsDBNull(5) ? null : reader.GetInt32(5),
                reader.GetInt32(6),
                reader.GetString(7)));
        }
        return events;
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
