using AICore.Diagnostics;

namespace AICore.Tests.Diagnostics;

public class TraceSpanTests
{
    private static (TraceRing Ring, TraceCategory Category) Arrange(LogLevel minLevel = LogLevel.Trace)
    {
        var ring = new TraceRing(64);
        return (ring, new TraceCategory("Test", ring, minLevel));
    }

    private static int Work(TraceCategory category, int value)
    {
        using var span = category.Method($"{value}");
        return span.Return(value * 2);
    }

    [Fact]
    public void A_span_writes_start_and_end_named_after_the_caller()
    {
        var (ring, category) = Arrange();

        Assert.Equal(14, Work(category, 7));

        var records = ring.ReadSince(0);
        Assert.Equal([TraceKind.SpanStart, TraceKind.SpanEnd], records.Select(r => r.Kind));
        Assert.Equal("TraceSpanTests.Work(7)", records[0].Message);
        Assert.Equal("TraceSpanTests.Work(7) = 14", records[1].Message);
        Assert.Equal(LogLevel.Debug, records[0].Level);
        Assert.NotEqual(0, records[0].SpanId);
        Assert.Equal(records[0].SpanId, records[1].SpanId);
        Assert.Equal(0, records[0].ParentSpanId);
        Assert.Equal(0, records[0].DurationTicks);
        Assert.True(records[1].DurationTicks >= 0);
        Assert.Equal(0, TraceSpan.Current);
    }

    [Fact]
    public void Dispose_without_a_result_ends_the_span_once()
    {
        var (ring, category) = Arrange();

        var span = category.Operation($"start");
        span.Dispose();
        span.Dispose();
        _ = span.Return(1);

        var records = ring.ReadSince(0);
        Assert.Equal(2, records.Count);
        Assert.Equal(LogLevel.Info, records[0].Level);
        Assert.Equal("TraceSpanTests.Dispose_without_a_result_ends_the_span_once(start)", records[1].Message);
    }

    [Fact]
    public void Below_the_capture_level_a_span_is_default_and_free()
    {
        var (ring, category) = Arrange(LogLevel.Info);

        using var span = category.Method($"{new object()}");

        Assert.False(span.Enabled);
        Assert.Equal(default, span);
        Assert.Equal(0, span.Id);
        Assert.Equal(5, span.Return(5));
        Assert.False(span.Fail(new InvalidOperationException()));
        Assert.Equal(0, ring.Head);
    }

    [Fact]
    public async Task Spans_nest_across_await()
    {
        var (ring, category) = Arrange();

        async Task<long> InnerAsync()
        {
            await Task.Yield();
            using var inner = category.Method($"inner");
            await Task.Delay(1);
            return inner.Return(TraceSpan.Current);
        }

        long outerId;
        long innerSeen;
        using (var outer = category.Method($"outer"))
        {
            outerId = outer.Id;
            await Task.Yield();
            Assert.Equal(outerId, TraceSpan.Current);
            innerSeen = await InnerAsync();
            Assert.Equal(outerId, TraceSpan.Current);
        }

        var records = ring.ReadSince(0);
        var innerStart = records.Single(r => r.Kind == TraceKind.SpanStart && r.Message.Contains("inner", StringComparison.Ordinal));
        Assert.Equal(outerId, innerStart.ParentSpanId);
        Assert.Equal(innerStart.SpanId, innerSeen);
        Assert.Equal(0, TraceSpan.Current);
        Assert.Equal(
            ["outer", "inner", "inner", "outer"],
            records.Select(r => r.Message.Contains("inner", StringComparison.Ordinal) ? "inner" : "outer"));
    }

    [Fact]
    public void The_filter_records_the_exception_without_catching_it()
    {
        var (ring, category) = Arrange();
        var caughtOutside = false;

        void Throws()
        {
            using var span = category.Method($"boom");
            try
            {
                throw new InvalidOperationException("bad");
            }
            catch (Exception ex) when (span.Fail(ex))
            {
                throw new InvalidOperationException("the filter caught");
            }
        }

        try
        {
            Throws();
        }
        catch (InvalidOperationException ex)
        {
            caughtOutside = true;
            Assert.Equal("bad", ex.Message);
        }

        Assert.True(caughtOutside);
        var records = ring.ReadSince(0);
        Assert.Equal([TraceKind.SpanStart, TraceKind.SpanFail], records.Select(r => r.Kind));
        Assert.StartsWith("TraceSpanTests.The_filter_records_the_exception_without_catching_it(boom) ! InvalidOperationException: bad", records[1].Message, StringComparison.Ordinal);
        Assert.Equal(0, TraceSpan.Current);
    }

    [Fact]
    public async Task Durations_are_monotonic_and_measure_the_whole_call()
    {
        var (ring, category) = Arrange();

        using (category.Method($"outer"))
        {
            using (category.Method($"inner"))
            {
                await Task.Delay(20);
            }
            await Task.Delay(5);
        }

        var ends = ring.ReadSince(0).Where(r => r.Kind == TraceKind.SpanEnd).ToList();
        var inner = ends.Single(r => r.Message.Contains("inner", StringComparison.Ordinal));
        var outer = ends.Single(r => r.Message.Contains("outer", StringComparison.Ordinal));
        Assert.True(inner.Duration >= TimeSpan.FromMilliseconds(15), inner.Duration.ToString());
        Assert.True(outer.Duration > inner.Duration);
        Assert.True(outer.Timestamp >= inner.Timestamp);
    }

    [Fact]
    public void Spans_from_the_facade_write_to_the_shared_ring()
    {
        DevLog.Provider.MinLevel = LogLevel.Trace;
        var since = DevLog.Enable().Head;

        using (var span = DevLog.Provider.Method($"facade"))
        {
            Assert.True(span.Enabled);
        }

        Assert.Contains(DevLog.Enable().ReadSince(since), r => ReferenceEquals(r.Category, DevLog.Provider) && r.Kind == TraceKind.SpanStart);
    }
}
