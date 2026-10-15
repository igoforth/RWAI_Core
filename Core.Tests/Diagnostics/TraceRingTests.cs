using AICore.Diagnostics;

namespace AICore.Tests.Diagnostics;

public class TraceRingTests
{
    private static TraceCategory Category(TraceRing ring) => new("Test", ring, LogLevel.Trace);

    [Fact]
    public void Records_come_back_oldest_first_with_increasing_seqs()
    {
        var ring = new TraceRing(8);
        var category = Category(ring);
        for (var i = 0; i < 5; i++) _ = ring.Write(category, LogLevel.Info, TraceKind.Message, $"m{i}");

        var records = ring.ReadSince(0);

        Assert.Equal(["m0", "m1", "m2", "m3", "m4"], records.Select(r => r.Message));
        Assert.Equal([1L, 2, 3, 4, 5], records.Select(r => r.Seq));
        Assert.Equal(5, ring.Head);
        Assert.Equal(0, ring.Dropped);
    }

    [Fact]
    public void A_full_ring_keeps_the_newest_capacity_records()
    {
        var ring = new TraceRing(4);
        var category = Category(ring);
        for (var i = 0; i < 10; i++) _ = ring.Write(category, LogLevel.Info, TraceKind.Message, $"m{i}");

        var records = ring.ReadSince(0);

        Assert.Equal(["m6", "m7", "m8", "m9"], records.Select(r => r.Message));
        Assert.Equal(6, ring.Dropped);
    }

    [Fact]
    public void Reading_since_a_seq_returns_only_what_came_after()
    {
        var ring = new TraceRing(8);
        var category = Category(ring);
        for (var i = 0; i < 6; i++) _ = ring.Write(category, LogLevel.Info, TraceKind.Message, $"m{i}");

        Assert.Equal(["m4", "m5"], ring.ReadSince(4).Select(r => r.Message));
        Assert.Empty(ring.ReadSince(6));
        Assert.Empty(ring.ReadSince(100));
    }

    [Fact]
    public void A_span_buffer_fills_from_the_oldest_retained_record()
    {
        var ring = new TraceRing(4);
        var category = Category(ring);
        for (var i = 0; i < 7; i++) _ = ring.Write(category, LogLevel.Info, TraceKind.Message, $"m{i}");

        var buffer = new TraceRecord[2];
        Assert.Equal(2, ring.ReadSince(0, buffer));
        Assert.Equal(["m3", "m4"], buffer.Select(r => r.Message));
        Assert.Equal(2, ring.ReadSince(buffer[1].Seq, buffer));
        Assert.Equal(["m5", "m6"], buffer.Select(r => r.Message));
        Assert.Equal(0, ring.ReadSince(buffer[1].Seq, buffer));
    }

    [Fact]
    public void Parallel_writers_leave_a_contiguous_newest_window()
    {
        var ring = new TraceRing(256);
        var category = Category(ring);
        const int writers = 8;
        const int each = 500;

        Parallel.For(0, writers, w =>
        {
            for (var i = 0; i < each; i++) _ = ring.Write(category, LogLevel.Info, TraceKind.Message, $"w{w}:{i}");
        });

        var records = ring.ReadSince(0);
        Assert.Equal(writers * each, ring.Head);
        Assert.Equal(256, records.Count);
        Assert.Equal(Enumerable.Range(writers * each - 255, 256).Select(i => (long)i), records.Select(r => r.Seq));
    }

    [Fact]
    public async Task Readers_see_the_ring_move_under_them()
    {
        var ring = new TraceRing(64);
        var category = Category(ring);
        using var stop = new CancellationTokenSource();
        var writer = Task.Run(() =>
        {
            var i = 0;
            while (!stop.IsCancellationRequested) _ = ring.Write(category, LogLevel.Info, TraceKind.Message, $"m{i++}");
        });

        var last = 0L;
        var seen = 0;
        while (seen < 5000)
        {
            foreach (var record in ring.ReadSince(last))
            {
                Assert.True(record.Seq > last);
                Assert.Equal("m" + (record.Seq - 1), record.Message);
                last = record.Seq;
                seen++;
            }
        }
        await stop.CancelAsync();
        await writer;
    }

    [Fact]
    public void Records_are_stamped_with_the_environment()
    {
        var thread = Environment.CurrentManagedThreadId;
        var ring = new TraceRing(8) { Tick = 4200, MainThreadId = thread };
        var category = Category(ring);
        var before = DateTime.UtcNow;

        _ = ring.Write(category, LogLevel.Warning, TraceKind.Message, "here", fields: [new TraceField("job", "7")]);
        var offThread = 0L;
        var worker = new Thread(() => offThread = ring.Write(category, LogLevel.Info, TraceKind.Message, "there"));
        worker.Start();
        worker.Join();

        var records = ring.ReadSince(0);
        var here = records[0];
        Assert.Equal(4200, here.Tick);
        Assert.True(here.MainThread);
        Assert.Equal(thread, here.ThreadId);
        Assert.Same(category, here.Category);
        Assert.Equal(LogLevel.Warning, here.Level);
        Assert.Equal([new TraceField("job", "7")], here.Fields);
        Assert.InRange(here.UtcTime, before, DateTime.UtcNow);
        Assert.Equal(TimeSpan.Zero, here.Duration);
        Assert.Equal(offThread, records[1].Seq);
        Assert.False(records[1].MainThread);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-4)]
    [InlineData(6)]
    [InlineData(1000)]
    public void Capacity_is_a_power_of_two(int capacity) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new TraceRing(capacity));

    [Fact]
    public void The_default_ring_holds_sixteen_thousand_records() =>
        Assert.Equal(16384, new TraceRing().Capacity);
}
