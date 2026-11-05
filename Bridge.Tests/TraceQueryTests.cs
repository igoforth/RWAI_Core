using AICore.Bridge;
using AICore.Diagnostics;

namespace AICore.Bridge.Tests;

public class TraceQueryTests
{
    private static (TraceRing Ring, TraceCategory Provider, TraceCategory Ledger) Arrange()
    {
        var ring = new TraceRing(64);
        return (ring, new TraceCategory("Provider", ring, LogLevel.Trace), new TraceCategory("Ledger", ring, LogLevel.Trace));
    }

    [Fact]
    public void Levels_parse_by_name_case_insensitively()
    {
        Assert.Equal(LogLevel.Warning, TraceQuery.ParseLevel("warning"));
        Assert.Equal(LogLevel.Trace, TraceQuery.ParseLevel(" TRACE "));
        Assert.Null(TraceQuery.ParseLevel("loud"));
        Assert.Null(TraceQuery.ParseLevel(null));
    }

    [Fact]
    public void The_view_applies_level_category_and_search_and_reads_after_a_seq()
    {
        var (ring, provider, ledger) = Arrange();
        provider.Debug($"sending job 1");
        provider.Warning($"slow job 2");
        ledger.Warning($"commit");
        provider.Error($"job 3 failed");

        var view = TraceQuery.Configure(ring, "warning", "Provider", "job", ["Provider", "Ledger"]);
        var all = TraceQuery.After(view, 0);
        var late = TraceQuery.After(view, all[0].Seq);

        Assert.Equal(["slow job 2", "job 3 failed"], all.Select(r => r.Message));
        Assert.Equal(["job 3 failed"], late.Select(r => r.Message));
    }

    [Fact]
    public void A_record_shapes_into_flat_fields()
    {
        var (ring, provider, _) = Arrange();
        ring.Tick = 77;
        provider.Info($"hello", new TraceField("job", "4"));
        var record = ring.ReadSince(0).Single();

        var shape = TraceQuery.Shape(record);
        var text = System.Text.Json.JsonSerializer.Serialize(shape);

        Assert.Contains("\"seq\":1", text, StringComparison.Ordinal);
        Assert.Contains("\"tick\":77", text, StringComparison.Ordinal);
        Assert.Contains("\"category\":\"Provider\"", text, StringComparison.Ordinal);
        Assert.Contains("\"level\":\"Info\"", text, StringComparison.Ordinal);
        Assert.Contains("\"fields\":{\"job\":\"4\"}", text, StringComparison.Ordinal);
        Assert.Contains("\"spanId\":null", text, StringComparison.Ordinal);
    }
}
