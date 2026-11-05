using System.Diagnostics;

namespace AICore.Diagnostics;

// A timed call in the feed: `using var span = DevLog.Provider.Method($"{id} {job}");` writes SpanStart with the
// arguments at once and SpanEnd with the result and the duration when the method returns (span.Return(x), or
// Dispose alone when there is no result to show) or SpanFail when it throws (`catch (Exception ex) when
// (span.Fail(ex))`, a filter that records and returns false, so the throw continues untouched). Spans nest across
// await: the current span id travels in an AsyncLocal, a new span takes it as its parent and Dispose restores it.
// A span the category does not capture is `default`: no record, no allocation, every call a no-op.
public readonly struct TraceSpan : IDisposable, IEquatable<TraceSpan>
{
    private static readonly AsyncLocal<long> current = new();
    private static long nextId;

    private readonly State? state;

    private TraceSpan(State state) => this.state = state;

    // The innermost open span on this async flow, 0 outside any.
    public static long Current => current.Value;

    public bool Enabled => state is not null;

    public long Id => state?.Id ?? 0;

    internal static TraceSpan Start(TraceCategory category, TraceRing ring, LogLevel level, string name)
    {
        var opened = new State(category, ring, level, name, Interlocked.Increment(ref nextId), current.Value);
        current.Value = opened.Id;
        _ = ring.Write(category, level, TraceKind.SpanStart, name, opened.Id, opened.Parent);
        return new TraceSpan(opened);
    }

    // Records the result and hands it back, so `return span.Return(value);` is the whole return.
    public T Return<T>(T value)
    {
        state?.End(TraceKind.SpanEnd, TraceFormat.Value(value));
        return value;
    }

    // Records the exception and returns false, for an exception filter that observes without catching.
    public bool Fail(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        state?.End(TraceKind.SpanFail, TraceFormat.Describe(exception));
        return false;
    }

    public void Dispose()
    {
        if (state is null) return;
        state.End(TraceKind.SpanEnd, null);
        if (current.Value == state.Id) current.Value = state.Parent;
    }

    public bool Equals(TraceSpan other) => ReferenceEquals(state, other.state);

    public override bool Equals(object? obj) => obj is TraceSpan other && Equals(other);

    public override int GetHashCode() => state?.GetHashCode() ?? 0;

    public static bool operator ==(TraceSpan left, TraceSpan right) => left.Equals(right);

    public static bool operator !=(TraceSpan left, TraceSpan right) => !left.Equals(right);

    private sealed class State(TraceCategory category, TraceRing ring, LogLevel level, string name, long id, long parent)
    {
        private readonly long start = Stopwatch.GetTimestamp();
        private bool ended;

        public long Id { get; } = id;

        public long Parent { get; } = parent;

        public void End(TraceKind kind, string? outcome)
        {
            if (ended) return;
            ended = true;
            var message = outcome is null ? name : kind == TraceKind.SpanFail ? $"{name} ! {outcome}" : $"{name} = {outcome}";
            _ = ring.Write(category, level, kind, message, Id, Parent, Stopwatch.GetTimestamp() - start);
        }
    }
}
