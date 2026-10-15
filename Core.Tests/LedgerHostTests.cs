using AICore.Ledger;

namespace AICore.Tests;

public class LedgerHostTests : LedgerTest
{
    [Fact]
    public void Attach_opens_the_world_file_and_close_releases_it()
    {
        var host = new LedgerHost(new LedgerFiles(Path.Combine(Dir, "ledgers")));
        Assert.Null(host.Session);

        var session = host.Attach("Mountain Home", null, null, DateTime.UtcNow);
        Assert.NotNull(session);
        Assert.Same(session, host.Session);
        Assert.Equal(Path.Combine(host.Files.Root, LedgerFiles.FileName("Mountain Home")), session.File.Path);
        Assert.True(File.Exists(session.File.Path));
        Assert.Equal(TimelineOutcome.Created, session.Resolution.Outcome);

        _ = session.SetState("art", "S1", "{}");
        Assert.NotNull(session.LatestState("art", "S1"));
        Assert.Equal(1, session.CountStateKeys("art"));

        host.Close();
        Assert.Null(host.Session);

        var again = host.Attach("Mountain Home", new SaveToken(session.TimelineId, session.Head), null, DateTime.UtcNow);
        Assert.NotNull(again);
        Assert.Equal(TimelineOutcome.Continued, again.Resolution.Outcome);
        Assert.NotNull(again.LatestState("art", "S1"));
        host.Close();
    }

    [Fact]
    public void Attach_replaces_the_previous_session()
    {
        var host = new LedgerHost(new LedgerFiles(Path.Combine(Dir, "ledgers")));
        var first = host.Attach("One", null, null, DateTime.UtcNow);
        var second = host.Attach("Two", null, null, DateTime.UtcNow);
        Assert.NotNull(first);
        Assert.NotNull(second);
        Assert.NotSame(first, second);
        Assert.Same(second, host.Session);
        Assert.NotEqual(first.File.Path, second.File.Path);
        host.Close();
    }

    [Fact]
    public void Unreadable_snapshot_text_still_attaches()
    {
        var host = new LedgerHost(new LedgerFiles(Path.Combine(Dir, "ledgers")));
        var session = host.Attach("World", new SaveToken("unknown", 5), "garbage", DateTime.UtcNow);
        Assert.NotNull(session);
        Assert.Equal(TimelineOutcome.Created, session.Resolution.Outcome);
        host.Close();
    }

    [Fact]
    public void Close_checkpoints_and_leaves_no_wal_or_shm_behind()
    {
        var host = new LedgerHost(new LedgerFiles(Path.Combine(Dir, "ledgers")));
        var session = host.Attach("Quiet Valley", null, null, DateTime.UtcNow);
        Assert.NotNull(session);
        for (var i = 0; i < 200; i++)
            _ = session.Append(Note(i, "event " + i, 7));
        Assert.Null(session.LatestState("art", "none-yet"));
        var path = session.File.Path;

        host.Close();

        Assert.False(File.Exists(path + "-wal"), "-wal remains after close");
        Assert.False(File.Exists(path + "-shm"), "-shm remains after close");
        var file = LedgerFile.Open(path);
        using var reader = file.OpenConnection(readOnly: true, LedgerSchema.ReaderCacheKib);
        using var command = reader.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM events;";
        Assert.Equal(200L, (long)command.ExecuteScalar()!);
    }
}
