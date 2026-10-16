using System.Globalization;
using System.Text;

namespace AICore.Diagnostics;

// The feed as text: one line per record under a header, written to a timestamped file for a bug report. The
// header is the feed's own line (time, tick, ring) and then every registered bundle section; the file goes to the
// registered export folder, the temp directory when none is registered.
public static class DevLogExport
{
    public const string FilePrefix = "devlog-";
    public const string FallbackFolder = "rwai-devlog";

    public static string FileName(DateTime utc) => FilePrefix + utc.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + ".txt";

    // "HH:mm:ss.fff tick thread category LEVEL kind message [key=value]", the thread marked * on the game thread.
    public static string Line(TraceRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        var builder = new StringBuilder(record.Message.Length + 80);
        _ = builder.Append(record.UtcTime.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture))
            .Append(' ').Append(record.Tick < 0 ? "-" : record.Tick.ToString(CultureInfo.InvariantCulture))
            .Append(' ').Append('T').Append(record.ThreadId.ToString(CultureInfo.InvariantCulture)).Append(record.MainThread ? "*" : "")
            .Append(' ').Append(record.Category.Name)
            .Append(' ').Append(record.Level.ToString().ToUpperInvariant());
        if (record.Kind != TraceKind.Message) _ = builder.Append(' ').Append(KindMark(record.Kind));
        if (record.Kind is TraceKind.SpanEnd or TraceKind.SpanFail) _ = builder.Append(' ').Append(Duration(record.Duration));
        _ = builder.Append(' ').Append(record.Message.ReplaceLineEndings("\n    "));
        if (record.Fields is { Count: > 0 } fields)
        {
            foreach (var field in fields) _ = builder.Append(" [").Append(field.Key).Append('=').Append(field.Value).Append(']');
        }
        return builder.ToString();
    }

    public static string KindMark(TraceKind kind) => kind switch
    {
        TraceKind.SpanStart => ">",
        TraceKind.SpanEnd => "<",
        TraceKind.SpanFail => "!",
        TraceKind.Server => "py",
        _ => "",
    };

    public static string Duration(TimeSpan duration) =>
        duration.TotalMilliseconds < 1000
            ? duration.TotalMilliseconds.ToString("0.0", CultureInfo.InvariantCulture) + "ms"
            : duration.TotalSeconds.ToString("0.00", CultureInfo.InvariantCulture) + "s";

    public static string Text(IEnumerable<string> header, IEnumerable<TraceRecord> records)
    {
        ArgumentNullException.ThrowIfNull(header);
        ArgumentNullException.ThrowIfNull(records);
        var builder = new StringBuilder();
        foreach (var line in header) _ = builder.Append(line).Append('\n');
        _ = builder.Append('\n');
        foreach (var record in records) _ = builder.Append(Line(record)).Append('\n');
        return builder.ToString();
    }

    // The feed's line, then each section's title and its lines indented; a section that throws says so in its place.
    public static IReadOnlyList<string> Header(DateTime utc, TraceRing ring, IEnumerable<DevBundleSection> sections)
    {
        ArgumentNullException.ThrowIfNull(ring);
        ArgumentNullException.ThrowIfNull(sections);
        List<string> lines =
        [
            $"Exported {utc.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)}Z, game tick {ring.Tick.ToString(CultureInfo.InvariantCulture)}, ring {ring.Capacity.ToString(CultureInfo.InvariantCulture)} records, {ring.Dropped.ToString(CultureInfo.InvariantCulture)} dropped",
        ];
        foreach (var section in sections)
        {
            lines.Add(section.Title);
            try
            {
                foreach (var line in section.Lines()) lines.Add("  " + line);
            }
#pragma warning disable CA1031 // a section is the registering mod's code; the export keeps going without it
            catch (Exception ex)
#pragma warning restore CA1031
            {
                lines.Add($"  (failed: {ex.GetType().Name}: {ex.Message})");
            }
        }
        return lines;
    }

    // Takes the header and the ring's records on the calling thread (the sections read state that belongs to it)
    // and writes them on the thread pool; the task's result is the file's path.
    public static Task<string> Export(DateTime utc)
    {
        var ring = DevLog.Enable();
        var header = Header(utc, ring, DevLog.BundleSections);
        var records = ring.ReadSince(0);
        var directory = DevLog.ExportFolder?.Invoke() ?? Path.Combine(Path.GetTempPath(), FallbackFolder);
        return Task.Run(() => Write(directory, utc, header, records));
    }

    // Writes the bundle into the directory (created when missing) and returns the file's path.
    public static string Write(string directory, DateTime utc, IEnumerable<string> header, IEnumerable<TraceRecord> records)
    {
        ArgumentNullException.ThrowIfNull(directory);
        _ = Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, FileName(utc));
        File.WriteAllText(path, Text(header, records), new UTF8Encoding(false));
        return path;
    }
}
