namespace AICore.Diagnostics;

// Trace < Debug < Info < Warning < Error < Off. Info is what a ModLog message carries; Trace and Debug stay in the
// feed; Off is the capture level of a category while the feed is not enabled, which no record reaches.
public enum LogLevel
{
    Trace,
    Debug,
    Info,
    Warning,
    Error,
    Off,
}

// A span writes two records: SpanStart with its arguments, SpanEnd or SpanFail with the result and the duration,
// so a call that hangs is visible while it hangs. Server marks a line the Python server wrote.
public enum TraceKind
{
    Message,
    SpanStart,
    SpanEnd,
    SpanFail,
    Server,
}

// A structured key and value beside the message; search and filtering match on the value too.
public readonly record struct TraceField(string Key, string Value);

// One immutable line of the feed, formatted on the thread that wrote it. Seq is the ring's counter and the stable
// row id; Timestamp is Stopwatch ticks for ordering and durations, UtcTime the wall clock for display and export;
// Tick is the game tick snapshot the mod publishes each frame, -1 outside a game. SpanId is 0 for a plain message,
// ParentSpanId the enclosing span when the record was written inside one, DurationTicks is set on SpanEnd and
// SpanFail only.
public sealed record TraceRecord(
    long Seq,
    long Timestamp,
    DateTime UtcTime,
    int Tick,
    int ThreadId,
    bool MainThread,
    TraceCategory Category,
    LogLevel Level,
    TraceKind Kind,
    string Message,
    long SpanId,
    long ParentSpanId,
    long DurationTicks,
    IReadOnlyList<TraceField>? Fields)
{
    public TimeSpan Duration => TimeSpan.FromSeconds(DurationTicks / (double)System.Diagnostics.Stopwatch.Frequency);
}
