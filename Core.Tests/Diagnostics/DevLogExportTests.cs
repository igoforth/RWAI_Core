using AICore.Diagnostics;

namespace AICore.Tests.Diagnostics;

public class DevLogExportTests
{
    [Fact]
    public void A_line_carries_time_tick_thread_category_level_and_fields()
    {
        var ring = new TraceRing(8) { Tick = 1200, MainThreadId = Environment.CurrentManagedThreadId };
        var category = new TraceCategory("Provider", ring, LogLevel.Trace);
        _ = ring.Write(category, LogLevel.Warning, TraceKind.Message, "slow\nsecond line", fields: [new TraceField("job", "4")]);
        var record = ring.ReadSince(0).Single();

        var line = DevLogExport.Line(record);

        Assert.Equal($"{record.UtcTime:HH:mm:ss.fff} 1200 T{record.ThreadId}* Provider WARNING slow\n    second line [job=4]", line);
    }

    [Fact]
    public void Span_lines_mark_the_kind_and_the_duration()
    {
        var ring = new TraceRing(8);
        var category = new TraceCategory("Provider", ring, LogLevel.Trace);
        using (category.Method($"x"))
        {
        }
        var records = ring.ReadSince(0);

        Assert.Contains(" Provider DEBUG > ", DevLogExport.Line(records[0]), StringComparison.Ordinal);
        Assert.Matches(@" Provider DEBUG < \d+\.\dms ", DevLogExport.Line(records[1]));
        Assert.Equal("-", DevLogExport.Line(records[0]).Split(' ')[1]);
    }

    [Fact]
    public void Duration_reads_in_milliseconds_then_seconds()
    {
        Assert.Equal("0.5ms", DevLogExport.Duration(TimeSpan.FromMilliseconds(0.5)));
        Assert.Equal("1.50s", DevLogExport.Duration(TimeSpan.FromSeconds(1.5)));
    }

    [Fact]
    public void Write_puts_the_header_then_the_records_in_a_stamped_file()
    {
        var directory = Path.Combine(Path.GetTempPath(), "rwai-devlog-" + Guid.NewGuid().ToString("N"));
        try
        {
            var ring = new TraceRing(8);
            var category = new TraceCategory("Core", ring, LogLevel.Trace);
            category.Info($"hello");
            var stamp = new DateTime(2026, 10, 15, 8, 30, 5, DateTimeKind.Utc);

            var path = DevLogExport.Write(Path.Combine(directory, "logs"), stamp, ["RWAI 1.2.3", "Online"], ring.ReadSince(0));

            Assert.Equal("devlog-20261015-083005.txt", Path.GetFileName(path));
            var lines = File.ReadAllLines(path);
            Assert.Equal("RWAI 1.2.3", lines[0]);
            Assert.Equal("Online", lines[1]);
            Assert.Equal("", lines[2]);
            Assert.EndsWith(" Core INFO hello", lines[3], StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }
}
