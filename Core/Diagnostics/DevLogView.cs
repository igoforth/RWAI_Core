using System.Globalization;

namespace AICore.Diagnostics;

// One line of the feed as the window shows it: the record, how deep it sits in the span tree, and for a span's
// start the end record once it is retained (the duration and outcome ride on the start row when folded).
public sealed record DevLogRow(TraceRecord Record, int Depth, TraceRecord? End, bool Folded);

// What the window shows, with no drawing: the records the view has pulled from the ring (its own copy, so a
// paused view keeps rows the ring has since lapped), the filter (view level, hidden categories, search), the
// folded spans, and the visible rows that follow from them. Refresh pulls what is new while following; a
// paused view counts what it is missing instead. A filter or fold change rebuilds the rows from the retained
// records; new records only pass through the filter.
public sealed class DevLogView(TraceRing ring)
{
    public const int MaxDepth = 8;
    public const string SpanToken = "span:";

    private readonly List<TraceRecord> retained = [];
    private readonly Dictionary<long, long> parents = [];
    private readonly Dictionary<long, TraceRecord> ends = [];
    private readonly Dictionary<long, int> startRows = [];
    private readonly List<DevLogRow> rows = [];
    private readonly TraceRecord[] buffer = new TraceRecord[256];
    private readonly HashSet<string> hidden = new(StringComparer.Ordinal);
    private readonly HashSet<long> folded = [];
    private LogLevel minLevel = LogLevel.Trace;
    private string search = "";
    private string[] tokens = [];
    private long lastSeq;
    private bool follow = true;

    public TraceRing Ring { get; } = ring ?? throw new ArgumentNullException(nameof(ring));

    public IReadOnlyList<DevLogRow> Rows => rows;

    public IReadOnlyList<TraceRecord> Retained => retained;

    // Records the ring wrote while the view was paused.
    public long NewWhilePaused => follow ? 0 : Math.Max(0, Ring.Head - lastSeq);

    public LogLevel MinLevel
    {
        get => minLevel;
        set
        {
            if (minLevel == value) return;
            minLevel = value;
            Rebuild();
        }
    }

    public bool Follow
    {
        get => follow;
        set
        {
            if (follow == value) return;
            follow = value;
            if (follow) Refresh();
        }
    }

    // Plain words match the message and field values, case-insensitive; `key:value` matches one field;
    // `span:<id>` keeps one span's tree. Every token must match.
    public string Search
    {
        get => search;
        set
        {
            value ??= "";
            if (string.Equals(search, value, StringComparison.Ordinal)) return;
            search = value;
            tokens = value.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            Rebuild();
        }
    }

    public IReadOnlyCollection<string> HiddenCategories => hidden;

    public IReadOnlyCollection<long> FoldedSpans => folded;

    public bool IsHidden(string category) => hidden.Contains(category);

    public void ToggleCategory(string category)
    {
        ArgumentNullException.ThrowIfNull(category);
        if (!hidden.Remove(category)) _ = hidden.Add(category);
        Rebuild();
    }

    // Hides every category but this one, out of all the categories named so far.
    public void Only(string category, IEnumerable<string> all)
    {
        ArgumentNullException.ThrowIfNull(category);
        ArgumentNullException.ThrowIfNull(all);
        hidden.Clear();
        foreach (var name in all)
        {
            if (!string.Equals(name, category, StringComparison.Ordinal)) _ = hidden.Add(name);
        }
        Rebuild();
    }

    public void ShowAllCategories()
    {
        if (hidden.Count == 0) return;
        hidden.Clear();
        Rebuild();
    }

    public bool IsFolded(long spanId) => folded.Contains(spanId);

    public void ToggleFold(long spanId)
    {
        if (!folded.Remove(spanId)) _ = folded.Add(spanId);
        Rebuild();
    }

    // Pulls the records written since the last refresh while following. Call once per frame drawn.
    public void Refresh()
    {
        if (!follow) return;
        while (true)
        {
            var count = Ring.ReadSince(lastSeq, buffer);
            if (count == 0) return;
            for (var i = 0; i < count; i++) Retain(buffer[i]);
            lastSeq = buffer[count - 1].Seq;
            Trim();
        }
    }

    // Forgets everything retained; the ring keeps going and the view continues from its head.
    public void Clear()
    {
        retained.Clear();
        parents.Clear();
        ends.Clear();
        startRows.Clear();
        rows.Clear();
        lastSeq = Ring.Head;
    }

    // The ancestors of a span, nearest first, as far as the view knows them.
    public IEnumerable<long> Ancestors(long spanId)
    {
        var id = spanId;
        for (var depth = 0; id != 0 && depth < MaxDepth; depth++)
        {
            yield return id;
            if (!parents.TryGetValue(id, out id)) yield break;
        }
    }

    private void Retain(TraceRecord record)
    {
        retained.Add(record);
        switch (record.Kind)
        {
            case TraceKind.SpanStart:
                parents[record.SpanId] = record.ParentSpanId;
                break;
            case TraceKind.SpanEnd:
            case TraceKind.SpanFail:
                ends[record.SpanId] = record;
                if (startRows.TryGetValue(record.SpanId, out var index) && index < rows.Count && rows[index].Record.SpanId == record.SpanId)
                    rows[index] = rows[index] with { End = record };
                break;
            default:
                break;
        }
        if (Visible(record)) rows.Add(Row(record));
    }

    // The view holds at most as many records as the ring does.
    private void Trim()
    {
        var excess = retained.Count - Ring.Capacity;
        if (excess <= 0) return;
        for (var i = 0; i < excess; i++)
        {
            var record = retained[i];
            if (record.Kind == TraceKind.SpanStart) _ = parents.Remove(record.SpanId);
            if (record.Kind is TraceKind.SpanEnd or TraceKind.SpanFail) _ = ends.Remove(record.SpanId);
        }
        retained.RemoveRange(0, excess);
        Rebuild();
    }

    private void Rebuild()
    {
        rows.Clear();
        startRows.Clear();
        foreach (var record in retained)
        {
            if (Visible(record)) rows.Add(Row(record));
        }
    }

    private DevLogRow Row(TraceRecord record)
    {
        var depth = Math.Min(MaxDepth, Ancestors(record.ParentSpanId).Count());
        if (record.Kind == TraceKind.SpanStart)
        {
            startRows[record.SpanId] = rows.Count;
            return new DevLogRow(record, depth, ends.GetValueOrDefault(record.SpanId), folded.Contains(record.SpanId));
        }
        return new DevLogRow(record, depth, null, false);
    }

    private bool Visible(TraceRecord record)
    {
        if (record.Level < minLevel) return false;
        if (hidden.Contains(record.Category.Name)) return false;
        if (UnderFold(record)) return false;
        foreach (var token in tokens)
        {
            if (!Matches(record, token)) return false;
        }
        return true;
    }

    // A record under a folded span is hidden; the folded span's own start row stays as the fold's header.
    private bool UnderFold(TraceRecord record)
    {
        if (folded.Count == 0) return false;
        var own = record.Kind == TraceKind.SpanStart ? record.ParentSpanId : record.SpanId != 0 ? record.SpanId : record.ParentSpanId;
        foreach (var ancestor in Ancestors(own))
        {
            if (folded.Contains(ancestor)) return true;
        }
        return false;
    }

    private bool Matches(TraceRecord record, string token)
    {
        if (token.StartsWith(SpanToken, StringComparison.OrdinalIgnoreCase))
        {
            if (!long.TryParse(token.AsSpan(SpanToken.Length), NumberStyles.Integer, CultureInfo.InvariantCulture, out var wanted)) return false;
            var own = record.SpanId != 0 ? record.SpanId : record.ParentSpanId;
            return Ancestors(own).Contains(wanted);
        }
        var colon = token.IndexOf(':', StringComparison.Ordinal);
        if (colon > 0 && colon < token.Length - 1 && record.Fields is { } fields)
        {
            var key = token.AsSpan(0, colon);
            var value = token.AsSpan(colon + 1);
            foreach (var field in fields)
            {
                if (key.Equals(field.Key, StringComparison.OrdinalIgnoreCase) && field.Value.AsSpan().Contains(value, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
        }
        if (record.Message.Contains(token, StringComparison.OrdinalIgnoreCase)) return true;
        if (record.Category.Name.Contains(token, StringComparison.OrdinalIgnoreCase)) return true;
        if (record.Fields is { } all)
        {
            foreach (var field in all)
            {
                if (field.Value.Contains(token, StringComparison.OrdinalIgnoreCase)) return true;
            }
        }
        return false;
    }
}
