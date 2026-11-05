using System.Globalization;
using AICore.Diagnostics;

namespace AICore.Tests.Diagnostics;

public class TraceCategoryTests
{
    private sealed class Counted
    {
        public int Formatted { get; private set; }

        public override string ToString()
        {
            Formatted++;
            return "counted";
        }
    }

    [Fact]
    public void Every_level_writes_at_or_above_the_capture_level()
    {
        var ring = new TraceRing(16);
        var category = new TraceCategory("Test", ring, LogLevel.Trace);

        category.Trace($"t");
        category.Debug($"d");
        category.Info($"i");
        category.Warning($"w");
        category.Error($"e");

        Assert.Equal(
            [(LogLevel.Trace, "t"), (LogLevel.Debug, "d"), (LogLevel.Info, "i"), (LogLevel.Warning, "w"), (LogLevel.Error, "e")],
            ring.ReadSince(0).Select(r => (r.Level, r.Message)));
    }

    [Fact]
    public void Below_the_capture_level_nothing_is_written()
    {
        var ring = new TraceRing(16);
        var category = new TraceCategory("Test", ring, LogLevel.Warning);

        category.Trace($"t");
        category.Debug($"d");
        category.Info($"i");
        category.Warning($"w");
        Assert.Equal(0, category.Write(LogLevel.Info, "formatted"));
        category.MinLevel = LogLevel.Info;
        category.Info($"i2");

        Assert.Equal(["w", "i2"], ring.ReadSince(0).Select(r => r.Message));
        Assert.True(category.IsEnabled(LogLevel.Info));
        Assert.False(category.IsEnabled(LogLevel.Debug));
    }

    [Fact]
    public void A_disabled_message_never_formats_its_arguments()
    {
        var ring = new TraceRing(16);
        var category = new TraceCategory("Test", ring, LogLevel.Error);
        var value = new Counted();

        category.Debug($"value {value}");
        category.Info($"value {value} {value}");
        Assert.Equal(0, value.Formatted);

        category.Error($"value {value}");
        Assert.Equal(1, value.Formatted);
        Assert.Equal("value counted", ring.ReadSince(0).Single().Message);
    }

    [Fact]
    public void A_disabled_message_allocates_nothing()
    {
        var ring = new TraceRing(16);
        var category = new TraceCategory("Test", ring, LogLevel.Error);
        var value = new Counted();
        var number = 42;
        for (var i = 0; i < 100; i++) category.Debug($"warm {number} {value} {1.5}");

        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 10_000; i++)
        {
            category.Trace($"loop {i} {value}");
            category.Debug($"loop {number} {value} {1.5}");
            category.Info($"loop {number:x} {value}");
        }
        var after = GC.GetAllocatedBytesForCurrentThread();

        Assert.Equal(0, after - before);
        Assert.Equal(0, ring.Head);
    }

    [Fact]
    public void Formatting_is_invariant_and_honours_the_format()
    {
        var ring = new TraceRing(16);
        var category = new TraceCategory("Test", ring, LogLevel.Trace);
        var culture = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
        try
        {
            category.Info($"{1.5} {255:x} {new DateTime(2026, 10, 15, 8, 30, 0, DateTimeKind.Utc):O} {LogLevel.Debug} {true} {(string?)null} {"text"}");
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
        }

        Assert.Equal("1.5 ff 2026-10-15T08:30:00.0000000Z Debug true null text", ring.ReadSince(0).Single().Message);
    }

    [Fact]
    public void Fields_travel_with_the_record_and_credentials_are_redacted()
    {
        var ring = new TraceRing(16);
        var category = new TraceCategory("Test", ring, LogLevel.Trace);

        category.Info($"job sent", new TraceField("job", "12"), new TraceField("api_token", "hunter2"));
        _ = category.Write(LogLevel.Warning, "plain", [new TraceField("thing", "Sculpture123")]);
        _ = category.Write(LogLevel.Warning, "none", []);

        var records = ring.ReadSince(0);
        Assert.Equal([new TraceField("job", "12"), new TraceField("api_token", "«redacted:7 chars»")], records[0].Fields);
        Assert.Equal([new TraceField("thing", "Sculpture123")], records[1].Fields);
        Assert.Null(records[2].Fields);
    }

    [Fact]
    public void Write_takes_a_formatted_line_and_a_kind()
    {
        var ring = new TraceRing(16);
        var category = new TraceCategory("Test", ring, LogLevel.Trace);

        var seq = category.Write(LogLevel.Info, "from the server", kind: TraceKind.Server);

        var record = ring.ReadSince(0).Single();
        Assert.Equal(seq, record.Seq);
        Assert.Equal(TraceKind.Server, record.Kind);
        Assert.Equal("from the server", record.Message);
    }

    [Fact]
    public void The_registry_interns_categories_by_name()
    {
        var a = DevLog.Category("TraceCategoryTests");
        var b = DevLog.Category("TraceCategoryTests");

        Assert.Same(a, b);
        Assert.Same(DevLog.Enable(), a.Ring);
        Assert.Contains(a, DevLog.Categories);
        Assert.Contains(DevLog.Provider, DevLog.Categories);
        Assert.Equal("Provider", DevLog.Provider.Name);
        Assert.Equal("TraceCategoryTests", a.ToString());
    }

    // The library defines DEVLOG in its Debug configuration, the one these tests build in when DEBUG is set.
    [Fact]
    public void The_default_capture_level_follows_the_build()
    {
#if DEBUG
        Assert.Equal(LogLevel.Trace, TraceCategory.DefaultMinLevel);
#else
        Assert.Equal(LogLevel.Info, TraceCategory.DefaultMinLevel);
#endif
        Assert.Equal(TraceCategory.DefaultMinLevel, new TraceCategory("Fresh", new TraceRing(8)).MinLevel);
    }
}
