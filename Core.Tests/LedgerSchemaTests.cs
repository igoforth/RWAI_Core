using AICore.Ledger;
using Microsoft.Data.Sqlite;

namespace AICore.Tests;

public class LedgerSchemaTests : LedgerTest
{
    private static string Scalar(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
#pragma warning disable CA2100 // test SQL
        command.CommandText = sql;
#pragma warning restore CA2100
        return Convert.ToString(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture) ?? "";
    }

    [Fact]
    public void Fresh_file_gets_the_current_schema_in_wal_mode()
    {
        var file = OpenFile();
        Assert.False(file.Quarantined);

        using var connection = file.OpenConnection(readOnly: false, LedgerSchema.WriterCacheKib);
        Assert.Equal(LedgerSchema.CurrentVersion, LedgerSchema.UserVersion(connection));
        Assert.Equal("wal", Scalar(connection, "PRAGMA journal_mode;"));
        Assert.Equal("6", Scalar(connection, "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name IN ('timelines', 'save_points', 'events', 'event_pawns', 'state', 'salience');"));
        Assert.Equal("2", Scalar(connection, "SELECT COUNT(*) FROM sqlite_master WHERE type = 'index' AND name IN ('ix_salience_pawn_event', 'ix_salience_timeline_seq');"));
        Assert.Equal("0", Scalar(connection, "SELECT COUNT(*) FROM pragma_table_info('events') WHERE name = 'score';"));
        Assert.Equal("1", Scalar(connection, "SELECT COUNT(*) FROM sqlite_master WHERE type = 'index' AND name = 'ix_state_lookup';"));
        Assert.Equal("1", Scalar(connection, "SELECT COUNT(*) FROM sqlite_master WHERE type = 'index' AND name = 'ix_events_timeline_seq';"));
        Assert.True(LedgerSchema.QuickCheck(connection));
    }

    [Fact]
    public void Reopening_is_idempotent()
    {
        _ = OpenFile();
        var again = OpenFile();
        Assert.False(again.Quarantined);
        using var connection = again.OpenConnection(readOnly: true, LedgerSchema.ReaderCacheKib);
        Assert.Equal(LedgerSchema.CurrentVersion, LedgerSchema.UserVersion(connection));
    }

    [Fact]
    public void Garbage_is_quarantined_and_replaced()
    {
        File.WriteAllText(DbPath(), "this is not a database, not even close, but long enough to have a header");

        var file = OpenFile();

        Assert.True(file.Quarantined);
        Assert.Single(Directory.GetFiles(Dir, "world.db.corrupt-*"));
        using var connection = file.OpenConnection(readOnly: false, LedgerSchema.WriterCacheKib);
        Assert.Equal(LedgerSchema.CurrentVersion, LedgerSchema.UserVersion(connection));
    }

    [Fact]
    public void Newer_schema_is_left_alone()
    {
        var file = OpenFile();
        using (var connection = file.OpenConnection(readOnly: false, LedgerSchema.WriterCacheKib))
        {
            _ = Scalar(connection, "PRAGMA user_version = 99;");
        }

        _ = Assert.Throws<InvalidOperationException>(() => OpenFile());
        Assert.Empty(Directory.GetFiles(Dir, "world.db.corrupt-*"));
    }

    [Fact]
    public void Payload_index_names_and_expressions_follow_the_path()
    {
        Assert.Equal("ix_payload_1_thing_id", LedgerSchema.PayloadIndexName(EventKind.ArtDescribed, "$.thing_id"));
        Assert.Equal("ix_payload_0_outer_inner", LedgerSchema.PayloadIndexName(EventKind.Note, "$.outer.inner"));
        Assert.Equal("json_extract(payload, '$.text')", LedgerSchema.PayloadIndexExpression("$.text"));
        _ = Assert.Throws<ArgumentException>(() => LedgerSchema.PayloadIndexExpression("text"));
        _ = Assert.Throws<ArgumentException>(() => LedgerSchema.PayloadIndexExpression("$.te xt"));
        _ = Assert.Throws<ArgumentException>(() => LedgerSchema.PayloadIndexExpression("$.a'); DROP TABLE events; --"));
    }

    // A file a 0.0.16 or older AICore wrote: version 1, no openness column. The step adds the column, rewrites no row,
    // and the old score reads as not judged; a new row on it carries its word.
    [Fact]
    public async Task A_version_one_file_migrates_and_keeps_its_rows_unjudged()
    {
        Directory.CreateDirectory(Dir);
        using (var v1 = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = DbPath(), Pooling = false }.ToString()))
        {
            v1.Open();
            _ = Scalar(v1, LedgerSchema.CreateV1);
            _ = Scalar(v1, "INSERT INTO timelines VALUES ('T1', NULL, NULL, '2026-10-01T00:00:00Z');");
            _ = Scalar(v1, """INSERT INTO events VALUES (1, 'T1', 100, 1, 3, 1, '{"kind":"note","text":"the old raid"}');""");
            _ = Scalar(v1, "INSERT INTO event_pawns VALUES (7, 1, 0);");
            _ = Scalar(v1, "INSERT INTO salience VALUES (2, 'T1', 7, 1, 9, 3, 'lost an arm');");
            _ = Scalar(v1, "INSERT INTO save_points VALUES ('T1', 2, '2026-10-01T01:00:00Z', 'old');");
            _ = Scalar(v1, "PRAGMA user_version = 1;");
        }

        var file = OpenFile();
        Assert.False(file.Quarantined);
        using (var connection = file.OpenConnection(readOnly: true, LedgerSchema.ReaderCacheKib))
        {
            Assert.Equal(2, LedgerSchema.UserVersion(connection));
            Assert.Equal("1", Scalar(connection, "SELECT COUNT(*) FROM pragma_table_info('salience') WHERE name = 'openness';"));
            Assert.Equal("1|1", Scalar(connection, "SELECT COUNT(*) || '|' || SUM(openness IS NULL) FROM salience;"));
        }

        await using var session = OpenSession(file, new SaveToken("T1", 2));
        var old = session.Query.LatestSalience(7, 1);
        Assert.NotNull(old);
        Assert.Equal((9, "lost an arm", (MemoryOpenness?)null, MemoryOpenness.Close), (old.Score, old.Reason, old.Openness, old.EffectiveOpenness));

        _ = session.SetSalience(7, 1, 9, MemoryDecay.Permanent, "lost an arm", MemoryOpenness.Private);
        await session.FlushAsync();
        Assert.False(session.WriterFaulted, session.WriterFault);
        Assert.Equal(MemoryOpenness.Private, session.Query.LatestSalience(7, 1)!.Openness);
        Assert.Equal(MemoryOpenness.Private, Assert.Single(session.Query.TopMemories(7, 5, 200)).Salience.Openness);
    }

    [Fact]
    public void File_names_are_safe_and_distinct_per_seed()
    {
        var a = LedgerFiles.FileName("Mountain Home / 2026");
        var b = LedgerFiles.FileName("Mountain Home / 2027");
        Assert.StartsWith("MountainHome2026-", a, StringComparison.Ordinal);
        Assert.EndsWith(".db", a, StringComparison.Ordinal);
        Assert.NotEqual(a, b);
        Assert.Equal(a, LedgerFiles.FileName("Mountain Home / 2026"));
        Assert.StartsWith("world-", LedgerFiles.FileName("雕塑"), StringComparison.Ordinal);
    }
}
