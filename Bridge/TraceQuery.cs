using System.Globalization;
using AICore.Diagnostics;

namespace AICore.Bridge;

// The feed as the bridge reads it: a fresh view over the ring with the window's own filters, the records after a
// seq (so an agent reads incrementally), and one flat shape per record.
public static class TraceQuery
{
    public static LogLevel? ParseLevel(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        return Enum.TryParse<LogLevel>(text.Trim(), ignoreCase: true, out var level) ? level : null;
    }

    public static DevLogView Configure(TraceRing ring, string? level, string? category, string? search, IEnumerable<string> categories)
    {
        ArgumentNullException.ThrowIfNull(ring);
        ArgumentNullException.ThrowIfNull(categories);
        var view = new DevLogView(ring);
        if (ParseLevel(level) is { } min) view.MinLevel = min;
        if (!string.IsNullOrWhiteSpace(category)) view.Only(category.Trim(), categories);
        if (!string.IsNullOrWhiteSpace(search)) view.Search = search;
        view.Refresh();
        return view;
    }

    public static IReadOnlyList<TraceRecord> After(DevLogView view, long sinceSeq)
    {
        ArgumentNullException.ThrowIfNull(view);
        return [.. view.Rows.Select(r => r.Record).Where(r => r.Seq > sinceSeq)];
    }

    public static object Shape(TraceRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        return new
        {
            seq = record.Seq,
            utc = record.UtcTime.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture),
            tick = record.Tick,
            thread = record.ThreadId,
            mainThread = record.MainThread,
            category = record.Category.Name,
            level = record.Level.ToString(),
            kind = record.Kind.ToString(),
            message = record.Message,
            spanId = record.SpanId == 0 ? (long?)null : record.SpanId,
            parentSpanId = record.ParentSpanId == 0 ? (long?)null : record.ParentSpanId,
            durationMs = record.DurationTicks == 0 ? (double?)null : Math.Round(record.Duration.TotalMilliseconds, 1),
            fields = record.Fields is { Count: > 0 } fields ? fields.ToDictionary(f => f.Key, f => f.Value, StringComparer.Ordinal) : null,
        };
    }
}
