using System.Globalization;
using Microsoft.Data.Sqlite;

namespace AICore.Ledger;

// The ledger's tables, indexes and per-connection pragmas. The layout version lives in PRAGMA user_version and
// moves forward through DataMigrations, one step per release that changes it. Nothing here or anywhere else in the
// mod deletes rows: state changes are new versions and history is kept per timeline.
public static class LedgerSchema
{
    public const int CurrentVersion = 2;

    // Page cache per connection: the writer touches few pages, readers walk indexes.
    public const int WriterCacheKib = 16 * 1024;
    public const int ReaderCacheKib = 32 * 1024;

    internal const string CreateV1 = """
        CREATE TABLE timelines (
            id        TEXT PRIMARY KEY NOT NULL,
            parent_id TEXT,
            fork_seq  INTEGER,
            created   TEXT NOT NULL
        ) STRICT;

        CREATE TABLE save_points (
            timeline_id TEXT NOT NULL,
            seq         INTEGER NOT NULL,
            saved_at    TEXT NOT NULL,
            save_name   TEXT
        ) STRICT;
        CREATE INDEX ix_save_points_timeline_seq ON save_points(timeline_id, seq);

        CREATE TABLE events (
            seq         INTEGER PRIMARY KEY,
            timeline_id TEXT NOT NULL,
            tick        INTEGER NOT NULL,
            kind        INTEGER NOT NULL,
            severity    INTEGER NOT NULL,
            fmt         INTEGER NOT NULL,
            payload     TEXT NOT NULL
        ) STRICT;
        CREATE INDEX ix_events_timeline_seq ON events(timeline_id, seq);
        CREATE INDEX ix_events_kind_tick ON events(kind, tick);

        CREATE TABLE event_pawns (
            pawn INTEGER NOT NULL,
            seq  INTEGER NOT NULL,
            role INTEGER NOT NULL,
            PRIMARY KEY (pawn, seq)
        ) WITHOUT ROWID, STRICT;
        CREATE INDEX ix_pawns_seq ON event_pawns(seq);

        CREATE TABLE state (
            seq         INTEGER PRIMARY KEY,
            timeline_id TEXT NOT NULL,
            kind        TEXT NOT NULL,
            key         TEXT NOT NULL,
            payload     TEXT NOT NULL
        ) STRICT;
        CREATE INDEX ix_state_lookup ON state(kind, key, timeline_id, seq);
        CREATE INDEX ix_state_timeline_seq ON state(timeline_id, seq);

        CREATE TABLE salience (
            seq         INTEGER PRIMARY KEY,
            timeline_id TEXT NOT NULL,
            pawn        INTEGER NOT NULL,
            event_seq   INTEGER NOT NULL,
            score       INTEGER NOT NULL CHECK (score BETWEEN 0 AND 10),
            decay       INTEGER NOT NULL DEFAULT 1 CHECK (decay BETWEEN 0 AND 3),
            reason      TEXT
        ) STRICT;
        CREATE INDEX ix_salience_pawn_event ON salience(pawn, event_seq, seq);
        CREATE INDEX ix_salience_timeline_seq ON salience(timeline_id, seq);
        """;

    // Version 2: whom a pawn would tell a memory (MemoryOpenness), judged at consolidation. Nullable with no default,
    // so the step rewrites no row: NULL means not judged, and readers apply MemoryOpennessRules.Effective.
    internal const string AddOpennessV2 = """
        ALTER TABLE salience ADD COLUMN openness INTEGER CHECK (openness IS NULL OR openness BETWEEN 0 AND 2);
        """;

    private static readonly IDataMigration<SchemaStore>[] migrations = [new CreateTables(), new AddSalienceOpenness()];

    // Journal and durability settings are per connection; WAL is persistent in the file but harmless to repeat.
    internal static void Configure(SqliteConnection connection, int cacheKib)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA journal_mode = WAL; PRAGMA synchronous = NORMAL;";
        _ = command.ExecuteNonQuery();
        SetCacheSize(connection, cacheKib);
    }

    internal static void Migrate(SqliteConnection connection)
    {
        var store = new SchemaStore(connection);
        using var transaction = connection.BeginTransaction();
        store.Transaction = transaction;
        _ = DataMigrations.Run(store, migrations, CurrentVersion);
        transaction.Commit();
    }

    internal static int UserVersion(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA user_version;";
        return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    // True when SQLite finds the file structurally sound; cheap compared with integrity_check and run at every open.
    internal static bool QuickCheck(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA quick_check;";
        return string.Equals(command.ExecuteScalar() as string, "ok", StringComparison.Ordinal);
    }

    // PASSIVE after a save point, so readers are never waited on. TRUNCATE when the writer closes: it waits for
    // readers to finish, copies every frame back and empties the -wal file. The file itself is removed only when the
    // last connection on it closes, so the session closes its read-only reader (which cannot checkpoint) before the
    // writer. Returns SQLite's (busy, wal frames, frames checkpointed) row.
    internal static (bool Busy, long Frames, long Checkpointed) Checkpoint(SqliteConnection connection, bool truncate = false)
    {
        using var command = connection.CreateCommand();
        if (truncate) command.CommandText = "PRAGMA wal_checkpoint(TRUNCATE);";
        else command.CommandText = "PRAGMA wal_checkpoint(PASSIVE);";
        using var reader = command.ExecuteReader();
        return reader.Read() ? (reader.GetInt64(0) != 0, reader.GetInt64(1), reader.GetInt64(2)) : (false, 0, 0);
    }

    // A partial expression index over one JSON path of one kind's payloads, built on demand by a single scan of
    // that kind's rows. Queries use it only when their WHERE repeats the expression text exactly, which
    // PayloadIndexExpression supplies to both sides.
    internal static void EnsurePayloadIndex(SqliteConnection connection, SqliteTransaction? transaction, EventKind kind, string jsonPath)
    {
        ArgumentNullException.ThrowIfNull(jsonPath);
        var name = PayloadIndexName(kind, jsonPath);
        var expression = PayloadIndexExpression(jsonPath);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
#pragma warning disable CA2100 // DDL cannot take parameters; the path is validated to a JSON path of word characters and the kind is an enum number
        command.CommandText = $"CREATE INDEX IF NOT EXISTS {name} ON events({expression}) WHERE kind = {(int)kind};";
#pragma warning restore CA2100
        _ = command.ExecuteNonQuery();
    }

    public static string PayloadIndexName(EventKind kind, string jsonPath)
    {
        ArgumentNullException.ThrowIfNull(jsonPath);
        ValidateJsonPath(jsonPath);
        return $"ix_payload_{(int)kind}_{jsonPath[2..].Replace('.', '_')}";
    }

    public static string PayloadIndexExpression(string jsonPath)
    {
        ArgumentNullException.ThrowIfNull(jsonPath);
        ValidateJsonPath(jsonPath);
        return $"json_extract(payload, '{jsonPath}')";
    }

    // "$.name" or "$.outer.inner": a leading "$." then word characters separated by dots.
    private static void ValidateJsonPath(string jsonPath)
    {
        if (jsonPath.Length < 3 || !jsonPath.StartsWith("$.", StringComparison.Ordinal))
            throw new ArgumentException($"JSON path must start with '$.': {jsonPath}", nameof(jsonPath));
        foreach (var segment in jsonPath[2..].Split('.'))
        {
            if (segment.Length == 0 || !segment.All(c => char.IsAsciiLetterOrDigit(c) || c == '_'))
                throw new ArgumentException($"JSON path segments are word characters: {jsonPath}", nameof(jsonPath));
        }
    }

    private static void SetCacheSize(SqliteConnection connection, int cacheKib)
    {
        using var command = connection.CreateCommand();
#pragma warning disable CA2100 // PRAGMA takes no parameters; the value is an integer formatted invariantly
        command.CommandText = $"PRAGMA cache_size = -{cacheKib.ToString(CultureInfo.InvariantCulture)};";
#pragma warning restore CA2100
        _ = command.ExecuteNonQuery();
    }

    // PRAGMA user_version as the versioned store the migration runner walks.
    private sealed class SchemaStore(SqliteConnection connection) : IVersionedData
    {
        public SqliteConnection Connection { get; } = connection;

        public SqliteTransaction? Transaction { get; set; }

        public int Version
        {
            get
            {
                using var command = Connection.CreateCommand();
                command.Transaction = Transaction;
                command.CommandText = "PRAGMA user_version;";
                return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
            }
            set
            {
                using var command = Connection.CreateCommand();
                command.Transaction = Transaction;
#pragma warning disable CA2100 // PRAGMA takes no parameters; the value is an integer formatted invariantly
                command.CommandText = $"PRAGMA user_version = {value.ToString(CultureInfo.InvariantCulture)};";
#pragma warning restore CA2100
                _ = command.ExecuteNonQuery();
            }
        }
    }

    private sealed class CreateTables : IDataMigration<SchemaStore>
    {
        public int From => 0;

        public int To => 1;

        public void Apply(SchemaStore data)
        {
            using var command = data.Connection.CreateCommand();
            command.Transaction = data.Transaction;
            command.CommandText = CreateV1;
            _ = command.ExecuteNonQuery();
        }
    }

    private sealed class AddSalienceOpenness : IDataMigration<SchemaStore>
    {
        public int From => 1;

        public int To => 2;

        public void Apply(SchemaStore data)
        {
            using var command = data.Connection.CreateCommand();
            command.Transaction = data.Transaction;
            command.CommandText = AddOpennessV2;
            _ = command.ExecuteNonQuery();
        }
    }
}
