using AICore.Ledger;
using Microsoft.Data.Sqlite;

namespace AICore.Tests;

public class LedgerSalienceTests : LedgerTest
{
    [Fact]
    public async Task The_latest_row_per_pawn_and_event_wins()
    {
        await using var session = OpenSession(OpenFile());
        var first = session.Append(Note(10, "first", 7, 9));
        var second = session.Append(Note(20, "second", 7));
        _ = session.SetSalience(7, first, 3, "barely noticed");
        _ = session.SetSalience(7, first, 8, "dreamt about it");
        _ = session.SetSalience(7, second, 5, null);
        _ = session.SetSalience(9, first, 1, "a stranger's business");
        await session.FlushAsync();
        Assert.False(session.WriterFaulted, session.WriterFault);

        var latest = session.Query.LatestSalience(7, first);
        Assert.NotNull(latest);
        Assert.Equal((8, "dreamt about it", session.TimelineId), (latest.Score, latest.Reason, latest.TimelineId));
        Assert.Equal(1, session.Query.LatestSalience(9, first)!.Score);
        Assert.Null(session.Query.LatestSalience(7, 999));
        Assert.Null(session.Query.LatestSalience(8, first));

        var forPawn = session.Query.SalienceForPawn(7);
        Assert.Equal([(second, 5, (string?)null), (first, 8, "dreamt about it")], forPawn.Select(v => (v.EventSeq, v.Score, v.Reason)));
        Assert.Equal([second], session.Query.SalienceForPawn(7, sinceSeq: first).Select(v => v.EventSeq));
        Assert.Equal(3, session.Query.AllLatestSalience().Count);
    }

    [Fact]
    public async Task Scores_outside_zero_to_ten_are_refused_by_the_writer_and_the_table()
    {
        var file = OpenFile();
        await using (var session = OpenSession(file))
        {
            var seq = session.Append(Note(1, "x", 7));
            _ = Assert.Throws<ArgumentOutOfRangeException>(() => session.SetSalience(7, seq, 11, null));
            _ = Assert.Throws<ArgumentOutOfRangeException>(() => session.SetSalience(7, seq, -1, null));
            _ = Assert.Throws<ArgumentOutOfRangeException>(() => session.SetSalience(7, 0, 5, null));
            _ = session.SetSalience(7, seq, 10, "the edge is allowed");
            await session.FlushAsync();
            Assert.False(session.WriterFaulted, session.WriterFault);
        }

        using var connection = file.OpenConnection(readOnly: false, LedgerSchema.WriterCacheKib);
        using var command = connection.CreateCommand();
        command.CommandText = "INSERT INTO salience(seq, timeline_id, pawn, event_seq, score, reason) VALUES (100, 't', 7, 1, 11, NULL);";
        var error = Assert.Throws<SqliteException>(() => command.ExecuteNonQuery());
        Assert.Contains("CHECK", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Salience_follows_the_timeline_chain()
    {
        var file = OpenFile();
        string parent;
        long saved;
        long seq;
        await using (var first = OpenSession(file))
        {
            parent = first.TimelineId;
            seq = first.Append(Note(10, "the fire", 7));
            _ = first.SetSalience(7, seq, 4, "parent");
            saved = first.SavePoint("save", DateTime.UtcNow, TimeSpan.FromSeconds(10));
            // only a salience row past the save: the head moves, so loading the save forks
            _ = first.SetSalience(7, seq, 9, "past the save");
        }

        string child;
        long childSaved;
        await using (var second = OpenSession(file, new SaveToken(parent, saved)))
        {
            Assert.Equal(TimelineOutcome.Forked, second.Resolution.Outcome);
            Assert.Equal("parent", second.Query.LatestSalience(7, seq)!.Reason);

            _ = second.SetSalience(7, seq, 6, "child re-score");
            await second.FlushAsync();
            Assert.Equal((6, "child re-score"), (second.Query.LatestSalience(7, seq)!.Score, second.Query.LatestSalience(7, seq)!.Reason));
            Assert.Equal([6], second.Query.SalienceForPawn(7).Select(v => v.Score));
            child = second.TimelineId;
            childSaved = second.SavePoint("child save", DateTime.UtcNow, TimeSpan.FromSeconds(10));
        }

        await using (var sibling = OpenSession(file, new SaveToken(parent, saved)))
        {
            Assert.Equal(TimelineOutcome.Forked, sibling.Resolution.Outcome);
            Assert.NotEqual(child, sibling.TimelineId);
            Assert.Equal((4, "parent"), (sibling.Query.LatestSalience(7, seq)!.Score, sibling.Query.LatestSalience(7, seq)!.Reason));
            Assert.Single(sibling.Query.AllLatestSalience());
        }

        await using var resumed = OpenSession(file, new SaveToken(child, childSaved));
        Assert.Equal(TimelineOutcome.Continued, resumed.Resolution.Outcome);
        Assert.Equal(6, resumed.Query.LatestSalience(7, seq)!.Score);
    }

    [Fact]
    public void Decay_halves_the_score_every_half_life()
    {
        Assert.Equal(8, PawnMemory.Decay(8, 1_000, 1_000, 500));
        Assert.Equal(4, PawnMemory.Decay(8, 0, 500, 500));
        Assert.Equal(1, PawnMemory.Decay(8, 0, 1_500, 500));
        Assert.Equal(8, PawnMemory.Decay(8, 2_000, 1_000, 500));
        _ = Assert.Throws<ArgumentOutOfRangeException>(() => PawnMemory.Decay(8, 0, 1, 0));
    }

    [Fact]
    public async Task Top_memories_rank_by_decayed_score()
    {
        await using var session = OpenSession(OpenFile());
        var old = session.Append(Note(0, "the old raid", 7, 8));
        var middle = session.Append(Note(5_000, "the wedding", 7));
        var recent = session.Append(Note(9_000, "a fine meal", 7));
        var ignored = session.Append(Note(9_500, "a bird flew by", 7));
        _ = session.Append(Note(9_600, "never scored", 7));
        _ = session.SetSalience(7, old, 10, "lost an arm");
        _ = session.SetSalience(7, middle, 8, "married Ada");
        _ = session.SetSalience(7, recent, 6, "fine meal");
        _ = session.SetSalience(7, ignored, 0, "nothing");
        await session.FlushAsync();

        // a short half-life favours what is recent
        var fresh = session.Query.TopMemories(7, 10, nowTick: 10_000, halfLifeTicks: 1_000);
        Assert.Equal([recent, middle, old], fresh.Select(m => m.Event.Seq));
        Assert.Equal(3, fresh[0].Weight, 6);
        Assert.Equal("fine meal", fresh[0].Salience.Reason);
        Assert.Equal(new EventPayload.Note("a fine meal"), fresh[0].Event.DecodePayload());
        Assert.Equal([new EventPawn(7, PawnRole.Subject), new EventPawn(8, PawnRole.Subject)], fresh[2].Event.Pawns);

        // a long one leaves the scores in charge
        var lasting = session.Query.TopMemories(7, 2, nowTick: 10_000, halfLifeTicks: 1_000_000_000);
        Assert.Equal([old, middle], lasting.Select(m => m.Event.Seq));

        // a re-score to zero drops the event; other pawns see only their own rows
        _ = session.SetSalience(7, old, 0, "made peace with it");
        await session.FlushAsync();
        Assert.Equal([middle, recent], session.Query.TopMemories(7, 10, 10_000, 1_000_000_000).Select(m => m.Event.Seq));
        Assert.Empty(session.Query.TopMemories(8, 10, 10_000, 1_000));
        Assert.Empty(session.Query.TopMemories(7, 0, 10_000, 1_000));
    }

    [Fact]
    public async Task Snapshot_carries_salience_and_the_events_it_scores()
    {
        string blob;
        long cutEvent;
        await using (var source = OpenSession(OpenFile("source")))
        {
            _ = source.SetState("art", "S1", "{}");
            cutEvent = source.Append(Note(10, "scored long ago", 7));
            for (var i = 2; i <= 10; i++)
                _ = source.Append(Note(i * 10, $"event {i}", 7));
            _ = source.SetSalience(7, cutEvent, 3, "first thoughts");
            _ = source.SetSalience(7, cutEvent, 9, "the scar remains");
            _ = source.SetSalience(8, cutEvent, 2, null);
            await source.FlushAsync();

            // a budget too small for any event still keeps the scored one and every salience row
            var built = source.BuildSnapshot("v", "s", source.Head, budgetBytes: 0);
            Assert.Equal([10L], built.Events.Select(e => e.Tick));
            Assert.Equal([(7, cutEvent, 9, "the scar remains"), (8, cutEvent, 2, (string?)null)], built.Salience.Select(v => (v.Pawn, v.EventSeq, v.Score, v.Reason)));
            Assert.Equal((1, 1, 2), (built.Manifest.StateCount, built.Manifest.EventCount, built.Manifest.SalienceCount));

            var full = source.BuildSnapshot("v", "s", source.Head);
            Assert.Equal(Enumerable.Range(1, 10).Select(i => i * 10L), full.Events.Select(e => e.Tick));
            Assert.True(full.RawBytes > built.RawBytes);
            blob = built.Encode();

            var decoded = LedgerSnapshot.Decode(blob);
            Assert.NotNull(decoded);
            Assert.Equal(built.Manifest, decoded.Manifest);
            Assert.Equal(built.Salience, decoded.Salience);
            Assert.Equal(built.Events.Select(e => e.Seq), decoded.Events.Select(e => e.Seq));
            Assert.Equal(built.RawBytes, decoded.RawBytes);
        }

        await using var imported = OpenSession(OpenFile("elsewhere"), new SaveToken("foreign", 99), LedgerSnapshot.Decode(blob));
        Assert.Equal(TimelineOutcome.Imported, imported.Resolution.Outcome);
        Assert.Equal(4, imported.Head);
        var memories = imported.Query.TopMemories(7, 5, 100, 1_000);
        var memory = Assert.Single(memories);
        Assert.Equal((10L, 9, "the scar remains"), (memory.Event.Tick, memory.Salience.Score, memory.Salience.Reason));
        Assert.Equal(imported.TimelineId, memory.Salience.TimelineId);
        Assert.Equal(2, imported.Query.LatestSalience(8, memory.Event.Seq)!.Score);
    }

    [Fact]
    public async Task Snapshot_keeps_each_pawns_top_memories_only()
    {
        await using var source = OpenSession(OpenFile("bounded"));
        var seqs = new List<long>();
        for (var i = 1; i <= 6; i++)
            seqs.Add(source.Append(Note(i * 100, $"event {i}", 7)));
        // at a 100-tick half-life the oldest 10 decays below the newer 8, 3 and 9 (weights 2, 1.5, 9 vs 0.31)
        int[] scores = [10, 2, 6, 8, 3, 9];
        for (var i = 0; i < seqs.Count; i++)
            _ = source.SetSalience(7, seqs[i], scores[i], $"r{i}");
        _ = source.SetSalience(8, seqs[0], 5, null);
        _ = source.SetSalience(8, seqs[1], 0, null);
        await source.FlushAsync();

        var built = LedgerSnapshot.Build(source.Query, "v", "s", source.Head, budgetBytes: 0, memoriesPerPawn: 3, halfLifeTicks: 100);
        Assert.Equal([seqs[3], seqs[4], seqs[5]], built.Salience.Where(v => v.Pawn == 7).Select(v => v.EventSeq));
        Assert.Equal([seqs[0]], built.Salience.Where(v => v.Pawn == 8).Select(v => v.EventSeq));
        Assert.Equal([seqs[0], seqs[3], seqs[4], seqs[5]], built.Events.Select(e => e.Seq));
        Assert.Equal(4, built.Manifest.SalienceCount);

        Assert.Empty(LedgerSnapshot.Build(source.Query, "v", "s", source.Head, budgetBytes: 0, memoriesPerPawn: 0).Salience);
    }
}
