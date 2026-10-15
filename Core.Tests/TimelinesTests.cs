using AICore.Ledger;

namespace AICore.Tests;

public class TimelinesTests : LedgerTest
{
    [Theory]
    [InlineData(false, false, 0, 0, false, TimelineOutcome.Created)]
    [InlineData(false, true, 50, 10, true, TimelineOutcome.Created)]
    [InlineData(true, false, 0, 10, false, TimelineOutcome.Created)]
    [InlineData(true, false, 0, 10, true, TimelineOutcome.Imported)]
    [InlineData(true, true, 10, 10, false, TimelineOutcome.Continued)]
    [InlineData(true, true, 10, 10, true, TimelineOutcome.Continued)]
    [InlineData(true, true, 5, 10, false, TimelineOutcome.Continued)]
    [InlineData(true, true, 11, 10, false, TimelineOutcome.Forked)]
    [InlineData(true, true, 11, 10, true, TimelineOutcome.Forked)]
    public void Decision_table(bool hasToken, bool known, long head, long watermark, bool hasSnapshot, TimelineOutcome expected)
    {
        Assert.Equal(expected, Timelines.Decide(hasToken, known, head, watermark, hasSnapshot));
    }

    [Fact]
    public void Ids_are_version_7_guids()
    {
        var id = Timelines.NewId();
        Assert.Equal(36, id.Length);
        Assert.Equal(7, Guid.Parse(id).Version);
    }

    [Fact]
    public async Task No_token_creates_and_a_matching_token_continues()
    {
        var file = OpenFile();
        string id;
        long watermark;
        await using (var created = OpenSession(file))
        {
            Assert.Equal(TimelineOutcome.Created, created.Resolution.Outcome);
            Assert.Equal(1, created.Chain.Depth);
            id = created.TimelineId;
            _ = created.Append(Note(1, "a"));
            watermark = created.SavePoint("s", DateTime.UtcNow, TimeSpan.FromSeconds(10));
        }

        await using var continued = OpenSession(file, new SaveToken(id, watermark));
        Assert.Equal(TimelineOutcome.Continued, continued.Resolution.Outcome);
        Assert.Equal(id, continued.TimelineId);
        Assert.Equal(watermark, continued.Resolution.Head);
        Assert.Equal(1, continued.Chain.Depth);
    }

    [Fact]
    public async Task Unknown_token_without_a_snapshot_starts_fresh()
    {
        await using var session = OpenSession(OpenFile(), new SaveToken("not-in-this-ledger", 42));
        Assert.Equal(TimelineOutcome.Created, session.Resolution.Outcome);
        Assert.NotEqual("not-in-this-ledger", session.TimelineId);
        Assert.Equal(0, session.Resolution.Head);
    }

    [Fact]
    public async Task Head_past_the_watermark_forks_and_the_chain_hides_the_other_branch()
    {
        var file = OpenFile();
        string t1;
        long w1;
        await using (var first = OpenSession(file))
        {
            t1 = first.TimelineId;
            _ = first.SetState("art", "S1", "A1");
            _ = first.Append(Note(10, "before the save", 7));
            w1 = first.SavePoint("save 1", DateTime.UtcNow, TimeSpan.FromSeconds(10));
            _ = first.SetState("art", "S1", "A2");
            _ = first.Append(Note(20, "played on without saving", 7));
        }

        string t2;
        long w2;
        await using (var second = OpenSession(file, new SaveToken(t1, w1)))
        {
            Assert.Equal(TimelineOutcome.Forked, second.Resolution.Outcome);
            Assert.Equal(t1, second.Resolution.ParentId);
            Assert.Equal(w1, second.Resolution.ForkSeq);
            Assert.Equal(w1, second.Resolution.Head);
            Assert.Equal([(second.TimelineId, long.MaxValue), (t1, w1)], second.Chain.Entries);
            t2 = second.TimelineId;

            Assert.Equal("A1", second.LatestState("art", "S1")!.PayloadJson);
            Assert.Equal([10L], second.EventsForPawn(7, 0).Select(e => e.Tick));
            Assert.Equal(1, second.Query.CountVisibleEvents());
            Assert.Equal(1, second.Projection.Count);

            _ = second.SetState("art", "S1", "B1");
            _ = second.SetState("art", "S2", "B2");
            _ = second.Append(Note(30, "on the second branch", 7, 8));
            w2 = second.SavePoint("save 2", DateTime.UtcNow, TimeSpan.FromSeconds(10));
            _ = second.Append(Note(40, "second branch, past its save", 8));
        }

        await using (var third = OpenSession(file, new SaveToken(t2, w2)))
        {
            Assert.Equal(TimelineOutcome.Forked, third.Resolution.Outcome);
            Assert.Equal(3, third.Chain.Depth);
            Assert.Equal([(third.TimelineId, long.MaxValue), (t2, w2), (t1, w1)], third.Chain.Entries);

            Assert.Equal("B1", third.LatestState("art", "S1")!.PayloadJson);
            Assert.Equal("B2", third.LatestState("art", "S2")!.PayloadJson);
            Assert.Equal(2, third.CountStateKeys("art"));
            Assert.Equal([30L, 10L], third.EventsForPawn(7, 0).Select(e => e.Tick));
            Assert.Equal([30L], third.EventsForPawn(8, 0).Select(e => e.Tick));
            Assert.Equal(2, third.Query.CountVisibleEvents());
            Assert.Equal([30L, 10L], third.Query.RecentEvents(10).Select(e => e.Tick));
        }

        // reloading the first save again forks a sibling that still sees only what the first save saw
        await using var fourth = OpenSession(file, new SaveToken(t1, w1));
        Assert.Equal(TimelineOutcome.Forked, fourth.Resolution.Outcome);
        Assert.Equal(t1, fourth.Resolution.ParentId);
        Assert.NotEqual(t2, fourth.TimelineId);
        Assert.Equal("A1", fourth.LatestState("art", "S1")!.PayloadJson);
        Assert.Null(fourth.LatestState("art", "S2"));
        Assert.Equal(1, fourth.CountStateKeys("art"));
        Assert.Equal([10L], fourth.EventsForPawn(7, 0).Select(e => e.Tick));
        Assert.Empty(fourth.EventsForPawn(8, 0));
    }

    [Fact]
    public async Task Head_behind_the_watermark_continues()
    {
        var file = OpenFile();
        string id;
        await using (var session = OpenSession(file))
        {
            id = session.TimelineId;
            _ = session.Append(Note(1, "a"));
            await session.FlushAsync();
        }

        await using var continued = OpenSession(file, new SaveToken(id, 10));
        Assert.Equal(TimelineOutcome.Continued, continued.Resolution.Outcome);
        Assert.Equal(1, continued.Resolution.Head);
    }

    [Fact]
    public void Chain_json_lists_pairs_in_order()
    {
        var chain = new TimelineChain([("c", long.MaxValue), ("b", 20), ("a", 10)]);
        Assert.Equal("[[\"c\",9223372036854775807],[\"b\",20],[\"a\",10]]", chain.Json);
        Assert.Equal("c", chain.Current);
        Assert.True(chain.Contains("a", 10));
        Assert.False(chain.Contains("a", 11));
        Assert.True(chain.Contains("c", long.MaxValue - 1));
        Assert.False(chain.Contains("d", 1));
        Assert.Equal("[[\"only\",9223372036854775807]]", TimelineChain.Only("only").Json);
    }
}
