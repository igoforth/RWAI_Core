using AICore.Ledger;

namespace AICore.Tests;

public class LedgerWriterQueryTests : LedgerTest
{
    [Fact]
    public async Task Events_round_trip_with_pawns_and_payloads()
    {
        await using var session = OpenSession(OpenFile());
        var first = session.Append(Note(10, "alpha", 7, 8));
        var second = session.Append(Note(20, "beta", 7));
        var third = session.Append(Art(30, "SculptureGrand1", "Weight of Dawn"));
        Assert.Equal([1L, 2L, 3L], [first, second, third]);
        Assert.Equal(3, session.Head);

        await session.FlushAsync();
        Assert.False(session.WriterFaulted, session.WriterFault);
        var forSeven = session.EventsForPawn(7, sinceTick: 0);
        Assert.Equal([20L, 10L], forSeven.Select(e => e.Tick));
        Assert.Equal(new EventPayload.Note("beta"), forSeven[0].DecodePayload());
        Assert.Equal(EventPayload.Format, forSeven[0].Fmt);
        Assert.Equal(session.TimelineId, forSeven[0].TimelineId);
        Assert.Equal([new EventPawn(7, PawnRole.Subject)], forSeven[0].Pawns);
        Assert.Equal([new EventPawn(7, PawnRole.Subject), new EventPawn(8, PawnRole.Subject)], forSeven[1].Pawns);

        Assert.Single(session.EventsForPawn(7, sinceTick: 15));
        Assert.Single(session.EventsForPawn(8, sinceTick: 0));
        Assert.Empty(session.EventsForPawn(9, sinceTick: 0));

        var art = session.Query.EventsByKind(EventKind.ArtDescribed);
        Assert.Single(art);
        Assert.Equal(new EventPayload.ArtDescribed("SculptureGrand1", "Weight of Dawn"), art[0].DecodePayload());
        Assert.Empty(art[0].Pawns);
        Assert.Equal([new EventPawn(7, PawnRole.Subject), new EventPawn(8, PawnRole.Subject)], session.Query.EventsByKind(EventKind.Note)[1].Pawns);

        var counts = session.Query.CountByKind();
        Assert.Equal(2, counts[EventKind.Note]);
        Assert.Equal(1, counts[EventKind.ArtDescribed]);
        Assert.Equal(3, session.Query.CountVisibleEvents());

        var recent = session.Query.RecentEvents(2);
        Assert.Equal([3L, 2L], recent.Select(e => e.Seq));
        Assert.Equal([new EventPawn(7, PawnRole.Subject)], recent[1].Pawns);
        Assert.Empty(recent[0].Pawns);
    }

    [Fact]
    public async Task State_reads_the_latest_version_and_counts_keys()
    {
        await using var session = OpenSession(OpenFile());
        _ = session.SetState("art", "S1", "{\"v\":1}");
        _ = session.SetState("art", "S2", "{\"v\":2}");
        _ = session.SetState("art", "S1", "{\"v\":3}");
        _ = session.SetState("memory", "P1", "{\"v\":4}");

        // through the session's write-through cache
        Assert.Equal("{\"v\":3}", session.LatestState("art", "S1")!.PayloadJson);
        Assert.Equal("{\"v\":2}", session.LatestState("art", "S2")!.PayloadJson);
        Assert.Null(session.LatestState("art", "S3"));
        Assert.Equal(2, session.CountStateKeys("art"));
        Assert.Equal(1, session.CountStateKeys("memory"));
        Assert.Equal(0, session.CountStateKeys("none"));

        // and from the database once the writer has committed
        await session.FlushAsync();
        Assert.Equal("{\"v\":3}", session.Query.LatestState("art", "S1")!.PayloadJson);
        Assert.Equal(3, session.Query.LatestState("art", "S1")!.Seq);
        Assert.Equal(["S1", "S2"], session.Query.LatestStates("art").Select(s => s.Key));
        Assert.Equal(["{\"v\":3}", "{\"v\":2}"], session.Query.LatestStates("art").Select(s => s.PayloadJson));
        Assert.Equal(3, session.Query.AllLatestStates().Count);
        Assert.Equal(2, session.Query.CountStateKeys("art"));
    }

    [Fact]
    public async Task Save_point_records_the_head_and_flushes()
    {
        var file = OpenFile();
        long watermark;
        await using (var session = OpenSession(file))
        {
            _ = session.Append(Note(1, "a"));
            _ = session.SetState("art", "S1", "{}");
            watermark = session.SavePoint("Colony 1", new DateTime(2026, 10, 13, 12, 0, 0, DateTimeKind.Utc), TimeSpan.FromSeconds(10));
            Assert.Equal(2, watermark);
            Assert.Equal(watermark, session.SavePoint("Colony 1 again", DateTime.UtcNow, TimeSpan.FromSeconds(10)));
            _ = session.Append(Note(2, "b"));
        }

        using var connection = file.OpenConnection(readOnly: true, LedgerSchema.ReaderCacheKib);
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT seq, save_name FROM save_points ORDER BY rowid;";
        using var reader = command.ExecuteReader();
        Assert.True(reader.Read());
        Assert.Equal((2L, "Colony 1"), (reader.GetInt64(0), reader.GetString(1)));
        Assert.True(reader.Read());
        Assert.Equal((2L, "Colony 1 again"), (reader.GetInt64(0), reader.GetString(1)));
        Assert.False(reader.Read());
    }

    [Fact]
    public async Task Payload_index_serves_a_field_query()
    {
        await using var session = OpenSession(OpenFile());
        for (var i = 0; i < 20; i++)
            _ = session.Append(Art(i, $"Sculpture{i % 4}", $"Title {i}"));
        await session.FlushAsync();

        await session.EnsurePayloadIndexAsync(EventKind.ArtDescribed, "$.thing_id");
        await session.EnsurePayloadIndexAsync(EventKind.ArtDescribed, "$.thing_id");
        Assert.False(session.WriterFaulted);

        var hits = session.Query.EventsWhere(EventKind.ArtDescribed, "$.thing_id", "Sculpture2");
        Assert.Equal([18L, 14L, 10L, 6L, 2L], hits.Select(e => e.Tick));
        _ = Assert.Throws<Microsoft.Data.Sqlite.SqliteException>(() => session.Query.EventsWhere(EventKind.Note, "$.thing_id", "Sculpture2"));
    }

    [Fact]
    public async Task A_pawn_listed_twice_keeps_one_row_with_its_first_role()
    {
        await using var session = OpenSession(OpenFile());
        _ = session.Append(new EventEnvelope(1, 0, new EventPayload.Note("both"), [new EventPawn(7, PawnRole.Doer), new EventPawn(7, PawnRole.Witness)]));
        await session.FlushAsync();
        Assert.False(session.WriterFaulted, session.WriterFault);

        var recent = session.Query.RecentEvents(1);
        Assert.Equal([new EventPawn(7, PawnRole.Doer)], recent[0].Pawns);
        Assert.Single(session.EventsForPawn(7, 0));
    }

    [Fact]
    public async Task Rows_survive_reopening_the_file()
    {
        var file = OpenFile();
        string timelineId;
        long watermark;
        await using (var session = OpenSession(file))
        {
            timelineId = session.TimelineId;
            _ = session.Append(Note(5, "kept", 3));
            _ = session.SetState("art", "S1", "{\"kept\":true}");
            watermark = session.SavePoint(null, DateTime.UtcNow, TimeSpan.FromSeconds(10));
        }

        await using var reopened = OpenSession(OpenFile(), new SaveToken(timelineId, watermark));
        Assert.Equal(TimelineOutcome.Continued, reopened.Resolution.Outcome);
        Assert.Equal(timelineId, reopened.TimelineId);
        Assert.Equal(2, reopened.Head);
        Assert.Equal("{\"kept\":true}", reopened.LatestState("art", "S1")!.PayloadJson);
        Assert.Single(reopened.EventsForPawn(3, 0));
        Assert.Equal(1, reopened.Projection.Count);
    }
}
