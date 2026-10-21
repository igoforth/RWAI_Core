using AICore.Ledger;
using Microsoft.Data.Sqlite;

namespace AICore.Tests;

public class LedgerSalienceTests : LedgerTest
{
    private const long Day = DecayPolicy.TicksPerDay;

    // Every class but Permanent at one half-life, for tests about ranking by score and age alone.
    private static DecayPolicy Uniform(long halfLifeTicks) => new(halfLifeTicks, halfLifeTicks, halfLifeTicks);

    [Fact]
    public async Task The_latest_row_per_pawn_and_event_wins()
    {
        await using var session = OpenSession(OpenFile());
        var first = session.Append(Note(10, "first", 7, 9));
        var second = session.Append(Note(20, "second", 7));
        _ = session.SetSalience(7, first, 3, MemoryDecay.Ordinary, "barely noticed");
        _ = session.SetSalience(7, first, 8, MemoryDecay.Ordinary, "dreamt about it");
        _ = session.SetSalience(7, second, 5, MemoryDecay.Ordinary, null);
        _ = session.SetSalience(9, first, 1, MemoryDecay.Ordinary, "a stranger's business");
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
    public async Task Scores_and_classes_out_of_range_are_refused_by_the_writer_and_the_table()
    {
        var file = OpenFile();
        await using (var session = OpenSession(file))
        {
            var seq = session.Append(Note(1, "x", 7));
            _ = Assert.Throws<ArgumentOutOfRangeException>(() => session.SetSalience(7, seq, 11, MemoryDecay.Ordinary, null));
            _ = Assert.Throws<ArgumentOutOfRangeException>(() => session.SetSalience(7, seq, -1, MemoryDecay.Ordinary, null));
            _ = Assert.Throws<ArgumentOutOfRangeException>(() => session.SetSalience(7, 0, 5, MemoryDecay.Ordinary, null));
            _ = Assert.Throws<ArgumentOutOfRangeException>(() => session.SetSalience(7, seq, 5, (MemoryDecay)4, null));
            _ = Assert.Throws<ArgumentOutOfRangeException>(() => session.SetSalience(7, seq, 5, (MemoryDecay)(-1), null));
            _ = session.SetSalience(7, seq, 10, MemoryDecay.Ordinary, "the edge is allowed");
            await session.FlushAsync();
            Assert.False(session.WriterFaulted, session.WriterFault);
        }

        using var connection = file.OpenConnection(readOnly: false, LedgerSchema.WriterCacheKib);
        using var command = connection.CreateCommand();
        command.CommandText = "INSERT INTO salience(seq, timeline_id, pawn, event_seq, score, reason) VALUES (100, 't', 7, 1, 11, NULL);";
        var error = Assert.Throws<SqliteException>(() => command.ExecuteNonQuery());
        Assert.Contains("CHECK", error.Message, StringComparison.Ordinal);

        command.CommandText = "INSERT INTO salience(seq, timeline_id, pawn, event_seq, score, decay, reason) VALUES (101, 't', 7, 1, 5, 4, NULL);";
        error = Assert.Throws<SqliteException>(() => command.ExecuteNonQuery());
        Assert.Contains("CHECK", error.Message, StringComparison.Ordinal);
        command.CommandText = "INSERT INTO salience(seq, timeline_id, pawn, event_seq, score, decay, reason) VALUES (102, 't', 7, 1, 5, -1, NULL);";
        error = Assert.Throws<SqliteException>(() => command.ExecuteNonQuery());
        Assert.Contains("CHECK", error.Message, StringComparison.Ordinal);

        // a row that names no class is Ordinary
        command.CommandText = "INSERT INTO salience(seq, timeline_id, pawn, event_seq, score, reason) VALUES (103, 't', 7, 1, 5, NULL); SELECT decay FROM salience WHERE seq = 103;";
        Assert.Equal((long)MemoryDecay.Ordinary, command.ExecuteScalar());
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
            _ = first.SetSalience(7, seq, 4, MemoryDecay.Ordinary, "parent");
            saved = first.SavePoint("save", DateTime.UtcNow, TimeSpan.FromSeconds(10));
            // only a salience row past the save: the head moves, so loading the save forks
            _ = first.SetSalience(7, seq, 9, MemoryDecay.Ordinary, "past the save");
        }

        string child;
        long childSaved;
        await using (var second = OpenSession(file, new SaveToken(parent, saved)))
        {
            Assert.Equal(TimelineOutcome.Forked, second.Resolution.Outcome);
            Assert.Equal("parent", second.Query.LatestSalience(7, seq)!.Reason);

            _ = second.SetSalience(7, seq, 6, MemoryDecay.Ordinary, "child re-score");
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
    public void Decay_halves_the_score_every_half_life_of_its_class()
    {
        var policy = new DecayPolicy(100, 500, 2_000);
        Assert.Equal(8, PawnMemory.Decay(8, MemoryDecay.Ordinary, 1_000, 1_000, policy));
        Assert.Equal(4, PawnMemory.Decay(8, MemoryDecay.Ordinary, 0, 500, policy));
        Assert.Equal(1, PawnMemory.Decay(8, MemoryDecay.Ordinary, 0, 1_500, policy));
        Assert.Equal(8, PawnMemory.Decay(8, MemoryDecay.Ordinary, 2_000, 1_000, policy));
        Assert.Equal(2, PawnMemory.Decay(8, MemoryDecay.Fleeting, 0, 200, policy));
        Assert.Equal(4, PawnMemory.Decay(8, MemoryDecay.Lasting, 0, 2_000, policy));
        Assert.Equal(8, PawnMemory.Decay(8, MemoryDecay.Permanent, 0, long.MaxValue, policy));
        _ = Assert.Throws<ArgumentOutOfRangeException>(() => PawnMemory.Decay(8, (MemoryDecay)4, 0, 1, policy));
        _ = Assert.Throws<ArgumentOutOfRangeException>(() => new DecayPolicy(0, 1, 1));

        Assert.Equal((Day, 15 * Day, 60 * Day), (DecayPolicy.Default.FleetingTicks, DecayPolicy.Default.OrdinaryTicks, DecayPolicy.Default.LastingTicks));
        Assert.Null(DecayPolicy.Default.HalfLifeTicks(MemoryDecay.Permanent));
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
        _ = session.SetSalience(7, old, 10, MemoryDecay.Ordinary, "lost an arm");
        _ = session.SetSalience(7, middle, 8, MemoryDecay.Ordinary, "married Ada");
        _ = session.SetSalience(7, recent, 6, MemoryDecay.Ordinary, "fine meal");
        _ = session.SetSalience(7, ignored, 0, MemoryDecay.Ordinary, "nothing");
        await session.FlushAsync();

        // a short half-life favours what is recent
        var fresh = session.Query.TopMemories(7, 10, nowTick: 10_000, Uniform(1_000));
        Assert.Equal([recent, middle, old], fresh.Select(m => m.Event.Seq));
        Assert.Equal(3, fresh[0].Weight, 6);
        Assert.Equal("fine meal", fresh[0].Salience.Reason);
        Assert.Equal(new EventPayload.Note("a fine meal"), fresh[0].Event.DecodePayload());
        Assert.Equal([new EventPawn(7, PawnRole.Subject), new EventPawn(8, PawnRole.Subject)], fresh[2].Event.Pawns);

        // a long one leaves the scores in charge
        var lasting = session.Query.TopMemories(7, 2, nowTick: 10_000, Uniform(1_000_000_000));
        Assert.Equal([old, middle], lasting.Select(m => m.Event.Seq));

        // a re-score to zero drops the event; other pawns see only their own rows
        _ = session.SetSalience(7, old, 0, MemoryDecay.Ordinary, "made peace with it");
        await session.FlushAsync();
        Assert.Equal([middle, recent], session.Query.TopMemories(7, 10, 10_000, Uniform(1_000_000_000)).Select(m => m.Event.Seq));
        Assert.Empty(session.Query.TopMemories(8, 10, 10_000));
        Assert.Empty(session.Query.TopMemories(7, 0, 10_000));
    }

    [Fact]
    public async Task Top_memories_decay_at_their_class_half_life()
    {
        await using var session = OpenSession(OpenFile());
        var ordinary = session.Append(Note(0, "the old raid", 7));
        var permanent = session.Append(Note(0, "first child born", 7));
        var fleeting = session.Append(Note(10 * Day, "a fine meal", 7));
        var lasting = session.Append(Note(10 * Day, "the long winter", 7));
        _ = session.SetSalience(7, ordinary, 9, MemoryDecay.Ordinary, "lost an arm");
        _ = session.SetSalience(7, permanent, 6, MemoryDecay.Permanent, "a daughter");
        _ = session.SetSalience(7, fleeting, 10, MemoryDecay.Fleeting, "the best meal in years");
        _ = session.SetSalience(7, lasting, 5, MemoryDecay.Lasting, "nearly starved");
        await session.FlushAsync();

        // on the day of the meal the fleeting 10 leads; ten days on, the ordinary 9 has lost over a third of its weight
        var sameDay = session.Query.TopMemories(7, 10, 10 * Day);
        Assert.Equal([fleeting, permanent, ordinary, lasting], sameDay.Select(m => m.Event.Seq));
        Assert.Equal(MemoryDecay.Fleeting, sameDay[0].Salience.Decay);
        Assert.Equal(6, sameDay[1].Weight, 6);

        // four days later the fleeting 10 weighs 10/16 and sinks below everything else
        var later = session.Query.TopMemories(7, 10, 14 * Day);
        Assert.Equal(fleeting, later[^1].Event.Seq);
        Assert.Equal(0.625, later[^1].Weight, 6);

        // a season on, the permanent 6 still weighs 6 and outranks the old ordinary 9 and the lasting 5
        var season = session.Query.TopMemories(7, 10, 90 * Day);
        Assert.Equal([permanent, lasting, ordinary, fleeting], season.Select(m => m.Event.Seq));
        Assert.Equal(6, season[0].Weight, 6);

        // the policy is the scale: with every class at a year the scores lead again
        var slow = session.Query.TopMemories(7, 10, 90 * Day, new DecayPolicy(365 * Day, 365 * Day, 365 * Day));
        Assert.Equal([fleeting, ordinary, permanent, lasting], slow.Select(m => m.Event.Seq));
    }

    [Fact]
    public async Task A_re_score_can_change_the_class()
    {
        await using var session = OpenSession(OpenFile());
        var seq = session.Append(Note(0, "the old raid", 7));
        _ = session.SetSalience(7, seq, 9, MemoryDecay.Fleeting, "a scare");
        await session.FlushAsync();
        Assert.Equal(9 / 1024.0, session.Query.TopMemories(7, 1, 10 * Day)[0].Weight, 9);

        _ = session.SetSalience(7, seq, 7, MemoryDecay.Permanent, "it still wakes him at night");
        await session.FlushAsync();
        var latest = session.Query.LatestSalience(7, seq)!;
        Assert.Equal((7, MemoryDecay.Permanent, "it still wakes him at night"), (latest.Score, latest.Decay, latest.Reason));
        Assert.Equal(MemoryDecay.Permanent, Assert.Single(session.Query.SalienceForPawn(7)).Decay);
        Assert.Equal(7, session.Query.TopMemories(7, 1, 10 * Day)[0].Weight, 9);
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
            _ = source.SetSalience(7, cutEvent, 3, MemoryDecay.Ordinary, "first thoughts");
            _ = source.SetSalience(7, cutEvent, 9, MemoryDecay.Permanent, "the scar remains", MemoryOpenness.Private);
            _ = source.SetSalience(8, cutEvent, 2, MemoryDecay.Ordinary, null);
            await source.FlushAsync();

            // a budget too small for any event still keeps the scored one and every salience row
            var built = source.BuildSnapshot("v", "s", source.Head, budgetBytes: 0);
            Assert.Equal([10L], built.Events.Select(e => e.Tick));
            Assert.Equal([(7, cutEvent, 9, "the scar remains"), (8, cutEvent, 2, (string?)null)], built.Salience.Select(v => (v.Pawn, v.EventSeq, v.Score, v.Reason)));
            Assert.Equal([MemoryDecay.Permanent, MemoryDecay.Ordinary], built.Salience.Select(v => v.Decay));
            Assert.Equal([MemoryOpenness.Private, (MemoryOpenness?)null], built.Salience.Select(v => v.Openness));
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
        var memories = imported.Query.TopMemories(7, 5, 100 * Day);
        var memory = Assert.Single(memories);
        Assert.Equal((10L, 9, MemoryDecay.Permanent, "the scar remains"), (memory.Event.Tick, memory.Salience.Score, memory.Salience.Decay, memory.Salience.Reason));
        Assert.Equal(MemoryOpenness.Private, memory.Salience.Openness);
        Assert.Equal(9, memory.Weight);
        Assert.Equal(imported.TimelineId, memory.Salience.TimelineId);
        Assert.Equal((2, MemoryDecay.Ordinary), (imported.Query.LatestSalience(8, memory.Event.Seq)!.Score, imported.Query.LatestSalience(8, memory.Event.Seq)!.Decay));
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
            _ = source.SetSalience(7, seqs[i], scores[i], MemoryDecay.Ordinary, $"r{i}");
        _ = source.SetSalience(8, seqs[0], 5, MemoryDecay.Ordinary, null);
        _ = source.SetSalience(8, seqs[1], 0, MemoryDecay.Ordinary, null);
        await source.FlushAsync();

        var built = LedgerSnapshot.Build(source.Query, "v", "s", source.Head, budgetBytes: 0, memoriesPerPawn: 3, decayPolicy: Uniform(100));
        Assert.Equal([seqs[3], seqs[4], seqs[5]], built.Salience.Where(v => v.Pawn == 7).Select(v => v.EventSeq));
        Assert.Equal([seqs[0]], built.Salience.Where(v => v.Pawn == 8).Select(v => v.EventSeq));
        Assert.Equal([seqs[0], seqs[3], seqs[4], seqs[5]], built.Events.Select(e => e.Seq));
        Assert.Equal(4, built.Manifest.SalienceCount);

        Assert.Empty(LedgerSnapshot.Build(source.Query, "v", "s", source.Head, budgetBytes: 0, memoriesPerPawn: 0).Salience);
    }
}
