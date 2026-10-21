using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace AICore.Ledger;

public sealed record SnapshotManifest(int Version, string ModVersion, string TimelineId, long Watermark, string WorldSeed, int StateCount, int EventCount, int SalienceCount);

// One line of the snapshot body: what it is, which layout version it uses, and the record itself.
public sealed record SnapshotRecord(string Kind, int Version, JsonElement Payload);

public sealed record SnapshotState(string Kind, string Key, JsonElement Payload);

public sealed record SnapshotPawn(int Pawn, int Role);

// Seq is the event's seq in the ledger the snapshot was built from: salience records name their event by it, and an
// import maps it to the seq the event gets there.
public sealed record SnapshotEvent(long Seq, long Tick, int Kind, int Severity, int Fmt, JsonElement Payload, IReadOnlyList<SnapshotPawn> Pawns);

// Openness is null for a row nobody judged, and in a snapshot written before openness existed.
public sealed record SnapshotSalience(int Pawn, long EventSeq, int Score, MemoryDecay Decay, string? Reason, MemoryOpenness? Openness = null);

// The portable part of a timeline, carried in the save for the case where its ledger is not at hand (another
// machine, cloud sync): every current state row, every visible salience row with the events it scores, and a
// bounded window of recent events. Versioned and self-describing: gzip over JSON lines, a manifest first, then
// (kind, version, payload) records, base64 in one Scribe string. Salience is bounded per pawn: each pawn's top
// memories by decayed weight and the events they score; the full scoring history stays in the local ledger. The
// byte budget then bounds the recent window; state and the kept memories are never cut.
public sealed class LedgerSnapshot
{
    public const int Version = 1;
    public const int DefaultBudgetBytes = 2 * 1024 * 1024;
    public const int DefaultMemoriesPerPawn = 50;
    public const int DefaultEventWindow = 20_000;
    private const string StateKind = "state";
    private const string EventKind = "event";
    private const string SalienceKind = "salience";

    public LedgerSnapshot(SnapshotManifest manifest, IReadOnlyList<SnapshotState> states, IReadOnlyList<SnapshotEvent> events, IReadOnlyList<SnapshotSalience> salience, int rawBytes)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(states);
        ArgumentNullException.ThrowIfNull(events);
        ArgumentNullException.ThrowIfNull(salience);
        Manifest = manifest;
        States = states;
        Events = events;
        Salience = salience;
        RawBytes = rawBytes;
    }

    public SnapshotManifest Manifest { get; }

    public IReadOnlyList<SnapshotState> States { get; }

    // Oldest first.
    public IReadOnlyList<SnapshotEvent> Events { get; }

    // In pawn then event order.
    public IReadOnlyList<SnapshotSalience> Salience { get; }

    // Each pawn's latest visible salience rows ranked by decayed weight under the policy (as LedgerQuery.TopMemories
    // ranks them), the top memoriesPerPawn kept, plus the events they score. "Now" is the newest visible event's
    // tick. A zero score never ranks.
    private static (List<SnapshotSalience> Salience, List<SnapshotEvent> Scored) TopMemories(
        LedgerQuery query, IReadOnlyList<StoredEvent> recent, int memoriesPerPawn, DecayPolicy policy)
    {
        if (memoriesPerPawn <= 0) return ([], []);
        var rows = query.AllLatestSalience().Where(v => v.Score > 0).ToList();
        var events = query.EventsBySeq(rows.Select(v => v.EventSeq).Distinct()).ToDictionary(e => e.Seq);
        var nowTick = Math.Max(recent.Count > 0 ? recent.Max(e => e.Tick) : 0, events.Count > 0 ? events.Values.Max(e => e.Tick) : 0);
        var kept = rows
            .Where(v => events.ContainsKey(v.EventSeq))
            .GroupBy(v => v.Pawn)
            .SelectMany(pawn => pawn
                .OrderByDescending(v => PawnMemory.Decay(v.Score, v.Decay, events[v.EventSeq].Tick, nowTick, policy))
                .ThenByDescending(v => v.EventSeq)
                .Take(memoriesPerPawn))
            .OrderBy(v => v.Pawn).ThenBy(v => v.EventSeq)
            .ToList();
        var salience = kept.Select(v => new SnapshotSalience(v.Pawn, v.EventSeq, v.Score, v.Decay, v.Reason, v.Openness)).ToList();
        var scored = kept.Select(v => v.EventSeq).Distinct().Order().Select(seq => ToSnapshot(events[seq])).ToList();
        return (salience, scored);
    }

    // Size of the JSON lines before compression; what the budget was measured against.
    public int RawBytes { get; }

    // Every current state row, each pawn's top memories (latest visible salience ranked by decayed weight, at most
    // memoriesPerPawn) with the events they score, then the remaining events newest first while they fit the budget;
    // the manifest counts what made it.
    public static LedgerSnapshot Build(
        LedgerQuery query,
        string modVersion,
        string worldSeed,
        long watermark,
        int budgetBytes = DefaultBudgetBytes,
        int eventWindow = DefaultEventWindow,
        int memoriesPerPawn = DefaultMemoriesPerPawn,
        DecayPolicy? decayPolicy = null)
    {
        ArgumentNullException.ThrowIfNull(query);
        var states = query.AllLatestStates().Select(s => new SnapshotState(s.Kind, s.Key, ParseElement(s.PayloadJson))).ToList();
        var recent = query.RecentEvents(eventWindow);
        var (salience, scored) = TopMemories(query, recent, memoriesPerPawn, decayPolicy ?? DecayPolicy.Default);

        // the manifest is measured with the widest event count it can end up with, so the budget holds whatever is kept
        var widest = scored.Count + eventWindow;
        var manifest = new SnapshotManifest(Version, modVersion, query.Chain.Current, watermark, worldSeed, states.Count, widest, salience.Count);
        var bytes = LineBytes(manifest);
        foreach (var state in states)
            bytes += LineBytes(new SnapshotRecord(StateKind, Version, Element(state, LedgerJsonContext.Default.SnapshotState)));
        foreach (var row in salience)
            bytes += LineBytes(new SnapshotRecord(SalienceKind, Version, Element(row, LedgerJsonContext.Default.SnapshotSalience)));
        foreach (var e in scored)
            bytes += LineBytes(new SnapshotRecord(EventKind, Version, Element(e, LedgerJsonContext.Default.SnapshotEvent)));

        var kept = scored.Select(e => e.Seq).ToHashSet();
        var events = new List<SnapshotEvent>(scored);
        foreach (var stored in recent)
        {
            if (kept.Contains(stored.Seq)) continue;
            var snapshotEvent = ToSnapshot(stored);
            var line = LineBytes(new SnapshotRecord(EventKind, Version, Element(snapshotEvent, LedgerJsonContext.Default.SnapshotEvent)));
            if (bytes + line > budgetBytes) break;
            bytes += line;
            events.Add(snapshotEvent);
        }
        events.Sort((a, b) => a.Seq.CompareTo(b.Seq));
        manifest = manifest with { EventCount = events.Count };
        return new LedgerSnapshot(manifest, states, events, salience, bytes - LineBytes(manifest with { EventCount = widest }) + LineBytes(manifest));
    }

    private static SnapshotEvent ToSnapshot(StoredEvent stored) =>
        new(stored.Seq, stored.Tick, (int)stored.Kind, stored.Severity, stored.Fmt, ParseElement(stored.PayloadJson),
            [.. stored.Pawns.Select(p => new SnapshotPawn(p.Pawn, (int)p.Role))]);

    public string Encode()
    {
        using var buffer = new MemoryStream();
        using (var gzip = new GZipStream(buffer, CompressionLevel.Optimal, leaveOpen: true))
        using (var writer = new StreamWriter(gzip, new UTF8Encoding(false)))
        {
            writer.NewLine = "\n";
            writer.WriteLine(JsonSerializer.Serialize(Manifest, LedgerJsonContext.Default.SnapshotManifest));
            foreach (var state in States)
                writer.WriteLine(JsonSerializer.Serialize(new SnapshotRecord(StateKind, Version, Element(state, LedgerJsonContext.Default.SnapshotState)), LedgerJsonContext.Default.SnapshotRecord));
            foreach (var e in Events)
                writer.WriteLine(JsonSerializer.Serialize(new SnapshotRecord(EventKind, Version, Element(e, LedgerJsonContext.Default.SnapshotEvent)), LedgerJsonContext.Default.SnapshotRecord));
            foreach (var row in Salience)
                writer.WriteLine(JsonSerializer.Serialize(new SnapshotRecord(SalienceKind, Version, Element(row, LedgerJsonContext.Default.SnapshotSalience)), LedgerJsonContext.Default.SnapshotRecord));
        }
        return Convert.ToBase64String(buffer.GetBuffer(), 0, (int)buffer.Length);
    }

    // Null when the text is not a snapshot this build can read; a record of an unknown kind is skipped, one of a
    // newer version than this build's is skipped too, so a newer mod's snapshot still yields what is understood.
    public static LedgerSnapshot? Decode(string base64)
    {
        ArgumentNullException.ThrowIfNull(base64);
        try
        {
            using var buffer = new MemoryStream(Convert.FromBase64String(base64));
            using var gzip = new GZipStream(buffer, CompressionMode.Decompress);
            using var reader = new StreamReader(gzip, Encoding.UTF8);
            var first = reader.ReadLine();
            if (first is null) return null;
            var manifest = JsonSerializer.Deserialize(first, LedgerJsonContext.Default.SnapshotManifest);
            if (manifest is null || manifest.Version > Version)
            {
                LogTool.Warning($"Save snapshot version {manifest?.Version} is newer than this build's {Version}; ignoring it");
                return null;
            }

            var states = new List<SnapshotState>();
            var events = new List<SnapshotEvent>();
            var salience = new List<SnapshotSalience>();
            var bytes = Encoding.UTF8.GetByteCount(first) + 1;
            while (reader.ReadLine() is { } line)
            {
                bytes += Encoding.UTF8.GetByteCount(line) + 1;
                var record = JsonSerializer.Deserialize(line, LedgerJsonContext.Default.SnapshotRecord);
                if (record is null || record.Version > Version) continue;
                switch (record.Kind)
                {
                    case StateKind:
                        if (record.Payload.Deserialize(LedgerJsonContext.Default.SnapshotState) is { } state) states.Add(state);
                        break;
                    case EventKind:
                        if (record.Payload.Deserialize(LedgerJsonContext.Default.SnapshotEvent) is { } e) events.Add(e);
                        break;
                    case SalienceKind:
                        if (record.Payload.Deserialize(LedgerJsonContext.Default.SnapshotSalience) is { } v) salience.Add(v);
                        break;
                    default:
                        break;
                }
            }
            return new LedgerSnapshot(manifest, states, events, salience, bytes);
        }
        catch (Exception ex) when (ex is FormatException or InvalidDataException or JsonException or IOException)
        {
            LogTool.Warning($"Save snapshot could not be read and is ignored: {ex.Message}");
            return null;
        }
    }

    // Writes the snapshot's rows onto a timeline as that timeline's first content; returns the head afterwards. Events
    // get fresh seqs here, so salience follows them through a map from the source seq; a salience record whose event
    // the snapshot does not carry has nothing to score and is skipped.
    internal long ImportInto(SqliteConnection connection, string timelineId, DateTime now)
    {
        using var transaction = connection.BeginTransaction();
        var seq = Timelines.GlobalHead(connection);

        using (var insert = connection.CreateCommand())
        {
            insert.Transaction = transaction;
            insert.CommandText = "INSERT INTO state(seq, timeline_id, kind, key, payload) VALUES (@seq, @timeline, @kind, @key, @payload);";
            foreach (var state in States)
            {
                insert.Parameters.Clear();
                _ = insert.Parameters.AddWithValue("@seq", ++seq);
                _ = insert.Parameters.AddWithValue("@timeline", timelineId);
                _ = insert.Parameters.AddWithValue("@kind", state.Kind);
                _ = insert.Parameters.AddWithValue("@key", state.Key);
                _ = insert.Parameters.AddWithValue("@payload", state.Payload.GetRawText());
                _ = insert.ExecuteNonQuery();
            }
        }

        var imported = new Dictionary<long, long>();
        using (var insertEvent = connection.CreateCommand())
        using (var insertPawn = connection.CreateCommand())
        {
            insertEvent.Transaction = transaction;
            insertEvent.CommandText = "INSERT INTO events(seq, timeline_id, tick, kind, severity, fmt, payload) VALUES (@seq, @timeline, @tick, @kind, @severity, @fmt, @payload);";
            insertPawn.Transaction = transaction;
            insertPawn.CommandText = "INSERT OR IGNORE INTO event_pawns(pawn, seq, role) VALUES (@pawn, @seq, @role);";
            foreach (var e in Events)
            {
                insertEvent.Parameters.Clear();
                _ = insertEvent.Parameters.AddWithValue("@seq", ++seq);
                _ = insertEvent.Parameters.AddWithValue("@timeline", timelineId);
                _ = insertEvent.Parameters.AddWithValue("@tick", e.Tick);
                _ = insertEvent.Parameters.AddWithValue("@kind", e.Kind);
                _ = insertEvent.Parameters.AddWithValue("@severity", e.Severity);
                _ = insertEvent.Parameters.AddWithValue("@fmt", e.Fmt);
                _ = insertEvent.Parameters.AddWithValue("@payload", e.Payload.GetRawText());
                _ = insertEvent.ExecuteNonQuery();
                imported[e.Seq] = seq;
                foreach (var pawn in e.Pawns)
                {
                    insertPawn.Parameters.Clear();
                    _ = insertPawn.Parameters.AddWithValue("@pawn", pawn.Pawn);
                    _ = insertPawn.Parameters.AddWithValue("@seq", seq);
                    _ = insertPawn.Parameters.AddWithValue("@role", pawn.Role);
                    _ = insertPawn.ExecuteNonQuery();
                }
            }
        }

        using (var insertSalience = connection.CreateCommand())
        {
            insertSalience.Transaction = transaction;
            insertSalience.CommandText = "INSERT INTO salience(seq, timeline_id, pawn, event_seq, score, decay, reason, openness) VALUES (@seq, @timeline, @pawn, @event_seq, @score, @decay, @reason, @openness);";
            foreach (var row in Salience)
            {
                if (!imported.TryGetValue(row.EventSeq, out var eventSeq)) continue;
                insertSalience.Parameters.Clear();
                _ = insertSalience.Parameters.AddWithValue("@seq", ++seq);
                _ = insertSalience.Parameters.AddWithValue("@timeline", timelineId);
                _ = insertSalience.Parameters.AddWithValue("@pawn", row.Pawn);
                _ = insertSalience.Parameters.AddWithValue("@event_seq", eventSeq);
                _ = insertSalience.Parameters.AddWithValue("@score", row.Score);
                _ = insertSalience.Parameters.AddWithValue("@decay", (int)row.Decay);
                _ = insertSalience.Parameters.AddWithValue("@reason", row.Reason is null ? DBNull.Value : row.Reason);
                _ = insertSalience.Parameters.AddWithValue("@openness", row.Openness is { } openness ? (int)openness : (object)DBNull.Value);
                _ = insertSalience.ExecuteNonQuery();
            }
        }

        using (var savePoint = connection.CreateCommand())
        {
            savePoint.Transaction = transaction;
            savePoint.CommandText = "INSERT INTO save_points(timeline_id, seq, saved_at, save_name) VALUES (@timeline, @seq, @saved_at, @save_name);";
            _ = savePoint.Parameters.AddWithValue("@timeline", timelineId);
            _ = savePoint.Parameters.AddWithValue("@seq", seq);
            _ = savePoint.Parameters.AddWithValue("@saved_at", now.ToString("O", CultureInfo.InvariantCulture));
            _ = savePoint.Parameters.AddWithValue("@save_name", $"import {Manifest.TimelineId}@{Manifest.Watermark}");
            _ = savePoint.ExecuteNonQuery();
        }

        transaction.Commit();
        return seq;
    }

    private static JsonElement ParseElement(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    private static JsonElement Element<T>(T value, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> info) =>
        JsonSerializer.SerializeToElement(value, info);

    private static int LineBytes(SnapshotManifest manifest) =>
        JsonSerializer.SerializeToUtf8Bytes(manifest, LedgerJsonContext.Default.SnapshotManifest).Length + 1;

    private static int LineBytes(SnapshotRecord record) =>
        JsonSerializer.SerializeToUtf8Bytes(record, LedgerJsonContext.Default.SnapshotRecord).Length + 1;
}
