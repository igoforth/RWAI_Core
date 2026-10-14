using AICore.Ledger;

namespace AICore.Tests;

public class EnvelopeProjectionTests : LedgerTest
{
    [Fact]
    public void Answers_per_pawn_newest_first_from_memory()
    {
        var projection = new EnvelopeProjection();
        projection.Add(1, Note(10, "a", 7));
        projection.Add(2, Note(20, "b", 7, 8));
        projection.Add(3, Note(30, "c", 8));
        projection.Add(4, new EventEnvelope(40, 2, new EventPayload.Note("d"), [new EventPawn(7, PawnRole.Doer), new EventPawn(7, PawnRole.Witness)], Score: 5));

        Assert.Equal(4, projection.Count);
        Assert.Equal([4L, 2L, 1L], projection.EventsForPawn(7, 0).Select(e => e.Seq));
        Assert.Equal([4L, 2L], projection.EventsForPawn(7, 15).Select(e => e.Seq));
        Assert.Equal([4L], projection.EventsForPawn(7, 0, limit: 1).Select(e => e.Seq));
        Assert.Equal([3L, 2L], projection.EventsForPawn(8, 0).Select(e => e.Seq));
        Assert.Empty(projection.EventsForPawn(9, 0));
        Assert.Equal(5, projection.EventsForPawn(7, 0)[0].Score);
        _ = Assert.Throws<InvalidOperationException>(() => projection.Add(4, Note(50, "out of order")));
    }

    [Fact]
    public async Task Loads_the_visible_chain_and_stays_current()
    {
        await using var session = OpenSession(OpenFile());
        for (var i = 1; i <= 5; i++)
            _ = session.Append(Note(i, $"e{i}", i % 2));
        await session.FlushAsync();

        var loaded = EnvelopeProjection.Load(session.Query, capacity: 3);
        Assert.Equal(3, loaded.Count);
        Assert.Equal([5L, 3L], loaded.EventsForPawn(1, 0).Select(e => e.Seq));

        Assert.Equal(5, session.Projection.Count);
        _ = session.Append(Note(6, "e6", 0));
        Assert.Equal([6L, 4L, 2L], session.Projection.EventsForPawn(0, 0).Select(e => e.Seq));
    }
}
