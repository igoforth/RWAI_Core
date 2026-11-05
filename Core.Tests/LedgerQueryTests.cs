using AICore.Ledger;

namespace AICore.Tests;

public class LedgerQueryTests : LedgerTest
{
    private const int Pawn = SampleHistory.Pawn;
    private const int OtherPawn = SampleHistory.OtherPawn;

    private static PawnRef Raider(int i) => new(100 + i, "Raider" + i);

    // One timeline with the pawn in a remembered state and eight events of mixed severity, the last for another pawn.
    private static List<long> RaidLedger(RawLedger w)
    {
        w.Timeline("T");
        var seqs = new List<long>();
        int[] severities = [2, 9, 4, 4, 7, 1, 9];
        for (var i = 0; i < severities.Length; i++)
        {
            var payload = new EventPayload.Death(Raider(i), "raider", "gunshot", null);
            seqs.Add(w.Event("T", 1000 * (i + 1), payload, [(Pawn, i % 2 == 1 ? PawnRole.Witness : PawnRole.Heard), (100 + i, PawnRole.Victim)], severities[i]));
        }
        _ = w.Event("T", 9000, new EventPayload.Thought(new PawnRef(OtherPawn, "Bo"), "X", "x", -10, null), [(OtherPawn, PawnRole.Subject)], 5);
        var earlier = w.Event("T", 500, new EventPayload.Note("the old well collapsed"), [(Pawn, PawnRole.Subject)], 6);
        _ = w.State("T", "memory", "7", """{"text":"Ana misses the old well.","consolidated_through_seq":0,"consolidated_tick":400,"scored":1}""");
        _ = w.Salience("T", Pawn, earlier, 8, "the well was home", MemoryDecay.Lasting);
        return seqs;
    }

    [Fact]
    public void The_window_keeps_the_most_severe_events_oldest_first()
    {
        using var w = new RawLedger(OpenFile());
        var seqs = RaidLedger(w);
        using var query = w.Query(TimelineChain.Only("T"));
        Assert.Equal(seqs, query.WindowEvents(Pawn, 0, seqs[^1], 40).Select(e => e.Seq));
        var bounded = query.WindowEvents(Pawn, 0, seqs[^1], 4);
        // severities 2, 9, 4, 4, 7, 1, 9: the two 9s, the 7, then the newer of the two 4s
        Assert.Equal([seqs[1], seqs[3], seqs[4], seqs[6]], bounded.Select(e => e.Seq));
        Assert.Equal(seqs[5], query.WindowEvents(Pawn, seqs[4], seqs[^1], 40)[0].Seq);
        Assert.Empty(query.WindowEvents(Pawn, 0, 0, 40));
        Assert.Empty(query.WindowEvents(Pawn, 0, seqs[^1], 0));
        Assert.Equal([Pawn, 101], bounded[0].Pawns.Select(p => p.Pawn).Order());
    }

    [Fact]
    public void The_window_reads_through_the_chain()
    {
        using var w = new RawLedger(OpenFile());
        SampleHistory.Write(w);
        using var query = w.Query(SampleHistory.ChainC);
        // pawn 7 on C's chain: A's 1 and 3, B's 6, C's 10 and 12; A's 4, B's 9 and sibling D's 13 are not visible
        Assert.Equal([1L, 3L, 6L, 10L, 12L], query.WindowEvents(Pawn, 0, 100, 40).Select(e => e.Seq));
        Assert.Equal([6L, 10L, 12L], query.WindowEvents(Pawn, 3, 100, 40).Select(e => e.Seq));
    }

    [Fact]
    public void The_events_around_a_moment_are_the_pawn_s_nearest_on_either_side()
    {
        using var w = new RawLedger(OpenFile());
        w.Timeline("T");
        var death = new EventPayload.Death(new PawnRef(OtherPawn, "Morg", "male"), "raider", "a club", new PawnRef(Pawn, "Ana", "female"));
        var seqs = new List<long>();
        for (var i = 0; i < 7; i++)
        {
            if (i == 4)
            {
                var moment = w.Event("T", 4500, death, [(Pawn, PawnRole.Doer), (OtherPawn, PawnRole.Victim)], 9);
                _ = w.Salience("T", Pawn, moment, 10, "she killed the raid leader herself", MemoryDecay.Permanent);
                seqs.Add(moment);
            }
            seqs.Add(w.Event("T", 1000 * (i + 1), new EventPayload.Downed(Raider(i), "raider", "a club", null), [(Pawn, PawnRole.Witness), (100 + i, PawnRole.Victim)], 3));
        }
        seqs.Add(w.Event("T", 9000, death, [(OtherPawn, PawnRole.Victim)], 9));
        using var query = w.Query(TimelineChain.Only("T"));
        // four of the pawn's events before it and two after, in seq order; the stranger's death at the end is not hers
        var context = query.EventsAround(Pawn, seqs[4], 4, 2);
        Assert.Equal([seqs[0], seqs[1], seqs[2], seqs[3], seqs[5], seqs[6]], context.Select(e => e.Seq));
        Assert.Equal([new EventPawn(Pawn, PawnRole.Witness), new EventPawn(100, PawnRole.Victim)], context[0].Pawns);
        Assert.Equal([seqs[3]], query.EventsAround(Pawn, seqs[4], 1, 0).Select(e => e.Seq));
        Assert.Equal([seqs[5], seqs[6], seqs[7]], query.EventsAround(Pawn, seqs[4], 0, 5).Select(e => e.Seq));
        Assert.Empty(query.EventsAround(404, seqs[4], 4, 4));
    }

    [Fact]
    public void The_death_of_a_pawn_is_its_own_and_follows_the_chain()
    {
        const int killer = 9;
        using var w = new RawLedger(OpenFile());
        w.Timeline("T");
        static EventPayload.Death Death(int pawn, string name, int? killerId, string? killerName, string cause) =>
            new(new PawnRef(pawn, name, "female"), "colonist", cause, killerId is { } k ? new PawnRef(k, killerName!, "male") : null);
        _ = w.Event("T", 1000, Death(killer, "Morg", Pawn, "Ana", "a club"), [(Pawn, PawnRole.Doer), (killer, PawnRole.Victim)]);
        _ = w.Event("T", 5000, Death(Pawn, "Ana", killer, "Morg", "a gunshot"), [(Pawn, PawnRole.Victim), (killer, PawnRole.Doer)]);
        _ = w.Event("T", 6000, new EventPayload.Downed(new PawnRef(11, "Bo"), "colonist", null, null), [(Pawn, PawnRole.Witness)]);
        using var query = w.Query(TimelineChain.Only("T"));
        var own = query.DeathOf(Pawn);
        Assert.NotNull(own);
        var payload = Assert.IsType<EventPayload.Death>(own.DecodePayload());
        Assert.Equal((Pawn, "a gunshot", killer), (payload.Pawn.Id, payload.Cause, payload.Killer!.Id));
        Assert.Equal([new EventPawn(Pawn, PawnRole.Victim), new EventPawn(killer, PawnRole.Doer)], own.Pawns);
        Assert.Equal(killer, Assert.IsType<EventPayload.Death>(query.DeathOf(killer)!.DecodePayload()).Pawn.Id);
        Assert.Null(query.DeathOf(11));
        using var before = w.Query(("T", 1));
        Assert.Null(before.DeathOf(Pawn));
    }

    [Fact]
    public void The_states_under_a_key_and_the_events_of_a_kind_since_a_tick_follow_the_chain()
    {
        using var w = new RawLedger(OpenFile());
        SampleHistory.Write(w);
        using var c = w.Query(SampleHistory.ChainC);
        Assert.Equal([(15L, "memories")], c.LatestStatesForKey("7").Select(r => (r.Seq, r.Kind)));
        Assert.Equal([(11L, "art", "C")], c.LatestStatesForKey("Sculpture1").Select(r => (r.Seq, r.Kind, r.TimelineId)));
        Assert.Empty(c.LatestStatesForKey("nothing"));
        using var b = w.Query(SampleHistory.ChainB);
        Assert.Empty(b.LatestStatesForKey("7"));

        Assert.Equal([10L, 8L, 6L, 1L], c.EventsByKind(EventKind.Note).Select(e => e.Seq));
        Assert.Equal([10L, 8L], c.EventsByKind(EventKind.Note, 400, 50).Select(e => e.Seq));
        Assert.Equal([10L], c.EventsByKind(EventKind.Note, 400, 1).Select(e => e.Seq));
        Assert.Equal([12L, 3L], c.EventsByKind(EventKind.ArtDescribed).Select(e => e.Seq));
        Assert.Equal([new EventPawn(Pawn, PawnRole.Doer)], c.EventsByKind(EventKind.ArtDescribed)[0].Pawns);
    }
}
