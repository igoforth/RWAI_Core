using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace AICore.Ledger;

// What the save carries about the ledger: which timeline it was written on and the seq at that moment.
public sealed record SaveToken(string TimelineId, long Watermark);

public enum TimelineOutcome
{
    // No usable token: a fresh timeline.
    Created,
    // The ledger holds nothing past the token's watermark: writes continue on the same timeline.
    Continued,
    // The ledger holds rows past the watermark, so the player went on from this save elsewhere: a child timeline
    // forked at the watermark keeps both branches intact.
    Forked,
    // The token named a timeline this ledger does not know and the save carried a snapshot: a new timeline rooted
    // at the snapshot's contents.
    Imported,
}

public sealed record TimelineResolution(TimelineOutcome Outcome, string TimelineId, long Head, string? ParentId, long? ForkSeq);

// The ancestry a game can see: its own timeline without bound, then each ancestor up to the seq where the branch
// below it forked. Materialized once at load; queries receive it as a JSON array of [timeline_id, up_to_seq] pairs
// and join it through json_each, so the SQL text stays constant whatever the depth.
public sealed class TimelineChain
{
    public TimelineChain(IReadOnlyList<(string TimelineId, long UpToSeq)> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        if (entries.Count == 0) throw new ArgumentException("a chain has at least its own timeline", nameof(entries));
        Entries = entries;
        Json = ToJson(entries);
    }

    public static TimelineChain Only(string timelineId) => new([(timelineId, long.MaxValue)]);

    public IReadOnlyList<(string TimelineId, long UpToSeq)> Entries { get; }

    public string Current => Entries[0].TimelineId;

    public int Depth => Entries.Count;

    // [["<current>", 9223372036854775807], ["<parent>", <fork_seq>], ...]
    public string Json { get; }

    private static string ToJson(IReadOnlyList<(string TimelineId, long UpToSeq)> entries)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartArray();
            foreach (var (timelineId, upToSeq) in entries)
            {
                writer.WriteStartArray();
                writer.WriteStringValue(timelineId);
                writer.WriteNumberValue(upToSeq);
                writer.WriteEndArray();
            }
            writer.WriteEndArray();
        }
        return Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
    }

    public bool Contains(string timelineId, long seq) => Entries.Any(e => string.Equals(e.TimelineId, timelineId, StringComparison.Ordinal) && seq <= e.UpToSeq);
}

public static class Timelines
{
    public static string NewId() => Guid.CreateVersion7().ToString("D");

    // The decision table, free of the database: see TimelineOutcome for each case. A head below the watermark means
    // rows the save counted on were lost (a crash before the writer committed); the timeline continues from what is
    // there, since nothing diverged.
    public static TimelineOutcome Decide(bool hasToken, bool known, long head, long watermark, bool hasSnapshot)
    {
        if (!hasToken) return TimelineOutcome.Created;
        if (!known) return hasSnapshot ? TimelineOutcome.Imported : TimelineOutcome.Created;
        return head > watermark ? TimelineOutcome.Forked : TimelineOutcome.Continued;
    }

    internal static TimelineResolution Resolve(SqliteConnection connection, SaveToken? token, LedgerSnapshot? snapshot, DateTime now)
    {
        var hasToken = token is { TimelineId.Length: > 0 };
        var known = hasToken && Exists(connection, token!.TimelineId);
        var head = known ? Head(connection, token!.TimelineId) : 0;
        var outcome = Decide(hasToken, known, head, token?.Watermark ?? 0, snapshot is not null);
        switch (outcome)
        {
            case TimelineOutcome.Continued:
                if (head < token!.Watermark)
                    LogTool.Warning($"Ledger timeline {token.TimelineId} ends at {head}, before the save's watermark {token.Watermark}; continuing from what is there");
                return new TimelineResolution(outcome, token.TimelineId, head, null, null);
            case TimelineOutcome.Forked:
                {
                    var id = NewId();
                    Insert(connection, id, token!.TimelineId, token.Watermark, now);
                    return new TimelineResolution(outcome, id, token.Watermark, token.TimelineId, token.Watermark);
                }
            case TimelineOutcome.Imported:
                {
                    var id = NewId();
                    Insert(connection, id, null, null, now);
                    var imported = snapshot!.ImportInto(connection, id, now);
                    return new TimelineResolution(outcome, id, imported, null, null);
                }
            case TimelineOutcome.Created:
            default:
                {
                    var id = NewId();
                    Insert(connection, id, null, null, now);
                    return new TimelineResolution(outcome, id, 0, null, null);
                }
        }
    }

    internal static TimelineChain LoadChain(SqliteConnection connection, string timelineId)
    {
        var entries = new List<(string TimelineId, long UpToSeq)> { (timelineId, long.MaxValue) };
        var seen = new HashSet<string>(StringComparer.Ordinal) { timelineId };
        var current = timelineId;
        while (true)
        {
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT parent_id, fork_seq FROM timelines WHERE id = @id;";
            _ = command.Parameters.AddWithValue("@id", current);
            using var reader = command.ExecuteReader();
            if (!reader.Read() || reader.IsDBNull(0)) break;
            var parent = reader.GetString(0);
            var forkSeq = reader.GetInt64(1);
            if (!seen.Add(parent)) throw new InvalidOperationException($"timeline chain loops at {parent}");
            entries.Add((parent, forkSeq));
            current = parent;
        }
        return new TimelineChain(entries);
    }

    internal static bool Exists(SqliteConnection connection, string timelineId)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT 1 FROM timelines WHERE id = @id;";
        _ = command.Parameters.AddWithValue("@id", timelineId);
        return command.ExecuteScalar() is not null;
    }

    // The last seq written on one timeline, events, state and salience together; 0 for an empty one.
    internal static long Head(SqliteConnection connection, string timelineId)
    {
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT MAX(seq) FROM (
                SELECT MAX(seq) AS seq FROM events WHERE timeline_id = @id
                UNION ALL
                SELECT MAX(seq) AS seq FROM state WHERE timeline_id = @id
                UNION ALL
                SELECT MAX(seq) AS seq FROM salience WHERE timeline_id = @id
            );
            """;
        _ = command.Parameters.AddWithValue("@id", timelineId);
        return command.ExecuteScalar() is long seq ? seq : 0;
    }

    // The last seq in the file, across every timeline: where the writer's counter starts.
    internal static long GlobalHead(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT MAX(seq) FROM (SELECT MAX(seq) AS seq FROM events UNION ALL SELECT MAX(seq) AS seq FROM state UNION ALL SELECT MAX(seq) AS seq FROM salience);";
        return command.ExecuteScalar() is long seq ? seq : 0;
    }

    internal static void Insert(SqliteConnection connection, string id, string? parentId, long? forkSeq, DateTime created)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "INSERT INTO timelines(id, parent_id, fork_seq, created) VALUES (@id, @parent, @fork, @created);";
        _ = command.Parameters.AddWithValue("@id", id);
        _ = command.Parameters.AddWithValue("@parent", parentId is null ? DBNull.Value : parentId);
        _ = command.Parameters.AddWithValue("@fork", forkSeq.HasValue ? forkSeq.Value : DBNull.Value);
        _ = command.Parameters.AddWithValue("@created", created.ToString("O", CultureInfo.InvariantCulture));
        _ = command.ExecuteNonQuery();
    }
}
