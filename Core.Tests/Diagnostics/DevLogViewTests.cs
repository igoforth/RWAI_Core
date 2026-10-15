using AICore.Diagnostics;

namespace AICore.Tests.Diagnostics;

public class DevLogViewTests
{
    private static (TraceRing Ring, TraceCategory A, TraceCategory B, DevLogView View) Arrange(int capacity = 64)
    {
        var ring = new TraceRing(capacity);
        return (ring, new TraceCategory("A", ring, LogLevel.Trace), new TraceCategory("B", ring, LogLevel.Trace), new DevLogView(ring));
    }

    private static IEnumerable<string> Messages(DevLogView view) => view.Rows.Select(r => r.Record.Message);

    [Fact]
    public void Refresh_pulls_new_records_in_order_and_only_once()
    {
        var (_, a, _, view) = Arrange();
        a.Info($"one");
        a.Info($"two");

        view.Refresh();
        a.Info($"three");
        view.Refresh();
        view.Refresh();

        Assert.Equal(["one", "two", "three"], Messages(view));
        Assert.Equal(3, view.Retained.Count);
    }

    [Fact]
    public void Level_and_category_filters_apply_to_retained_and_new_records()
    {
        var (_, a, b, view) = Arrange();
        a.Debug($"a debug");
        a.Warning($"a warning");
        b.Warning($"b warning");
        view.Refresh();

        view.MinLevel = LogLevel.Warning;
        Assert.Equal(["a warning", "b warning"], Messages(view));

        view.ToggleCategory("B");
        b.Error($"b error");
        a.Error($"a error");
        view.Refresh();
        Assert.Equal(["a warning", "a error"], Messages(view));
        Assert.True(view.IsHidden("B"));

        view.ToggleCategory("B");
        Assert.Equal(["a warning", "b warning", "b error", "a error"], Messages(view));

        view.Only("B", ["A", "B", "C"]);
        Assert.Equal(["b warning", "b error"], Messages(view));
        Assert.Equal(["A", "C"], view.HiddenCategories.Order(StringComparer.Ordinal));

        view.ShowAllCategories();
        view.MinLevel = LogLevel.Trace;
        Assert.Equal(5, view.Rows.Count);
    }

    [Fact]
    public void Search_matches_message_category_and_fields_case_insensitively()
    {
        var (_, a, b, view) = Arrange();
        a.Info($"Sending job", new TraceField("job", "12"), new TraceField("thing", "Sculpture7"));
        b.Info($"idle");
        a.Info($"job 13 done", new TraceField("job", "13"));
        view.Refresh();

        view.Search = "JOB";
        Assert.Equal(["Sending job", "job 13 done"], Messages(view));

        view.Search = "job:12";
        Assert.Equal(["Sending job"], Messages(view));

        view.Search = "sculpture";
        Assert.Equal(["Sending job"], Messages(view));

        view.Search = "job done";
        Assert.Equal(["job 13 done"], Messages(view));

        view.Search = " b ";
        Assert.Equal(["Sending job", "idle", "job 13 done"], Messages(view));

        view.Search = "";
        Assert.Equal(3, view.Rows.Count);
    }

    [Fact]
    public void Spans_give_depth_and_the_start_row_learns_its_end()
    {
        var (_, a, _, view) = Arrange();
        long outerId;
        using (var outer = a.Method($"outer"))
        {
            outerId = outer.Id;
            a.Info($"inside outer");
            view.Refresh();
            Assert.Null(view.Rows[0].End);
            using (a.Method($"inner"))
            {
                a.Info($"inside inner");
            }
        }
        a.Info($"after");
        view.Refresh();

        var rows = view.Rows;
        Assert.Equal([0, 1, 1, 2, 1, 0, 0], rows.Select(r => r.Depth));
        Assert.Same(rows[5].Record, rows[0].End);
        Assert.Equal(TraceKind.SpanEnd, rows[0].End!.Kind);
        Assert.Equal(outerId, rows[0].Record.SpanId);
        Assert.Null(rows[6].End);
    }

    [Fact]
    public void Folding_a_span_hides_its_tree_and_keeps_its_header()
    {
        var (_, a, _, view) = Arrange();
        long outerId;
        using (var outer = a.Method($"outer"))
        {
            outerId = outer.Id;
            a.Info($"inside outer");
            using (a.Method($"inner"))
            {
                a.Info($"inside inner");
            }
        }
        a.Info($"after");
        view.Refresh();

        view.ToggleFold(outerId);
        Assert.Equal(2, view.Rows.Count);
        Assert.Equal(TraceKind.SpanStart, view.Rows[0].Record.Kind);
        Assert.Equal("after", view.Rows[1].Record.Message);
        Assert.True(view.Rows[0].Folded);
        Assert.True(view.IsFolded(outerId));

        a.Info($"late");
        view.Refresh();
        Assert.Equal(3, view.Rows.Count);

        view.ToggleFold(outerId);
        Assert.Equal(8, view.Rows.Count);
        Assert.False(view.Rows[0].Folded);
    }

    [Fact]
    public void A_span_token_keeps_one_tree()
    {
        var (_, a, _, view) = Arrange();
        long innerId;
        using (a.Method($"outer"))
        {
            a.Info($"inside outer");
            using (var inner = a.Method($"inner"))
            {
                innerId = inner.Id;
                a.Info($"inside inner");
            }
        }
        a.Info($"after");
        view.Refresh();

        view.Search = $"span:{innerId}";
        Assert.Equal(3, view.Rows.Count);
        Assert.All(view.Rows, r => Assert.Contains("inner", r.Record.Message, StringComparison.Ordinal));
        Assert.Equal(["inside inner"], view.Rows.Where(r => r.Record.Kind == TraceKind.Message).Select(r => r.Record.Message));

        view.Search = "span:x";
        Assert.Empty(view.Rows);
    }

    [Fact]
    public void Paused_view_counts_what_it_misses_and_catches_up_on_follow()
    {
        var (_, a, _, view) = Arrange();
        a.Info($"one");
        view.Refresh();

        view.Follow = false;
        a.Info($"two");
        a.Info($"three");
        view.Refresh();
        Assert.Equal(["one"], Messages(view));
        Assert.Equal(2, view.NewWhilePaused);

        view.Follow = true;
        Assert.Equal(["one", "two", "three"], Messages(view));
        Assert.Equal(0, view.NewWhilePaused);
    }

    [Fact]
    public void A_paused_view_keeps_rows_the_ring_has_lapped()
    {
        var (ring, a, _, view) = Arrange(capacity: 4);
        a.Info($"kept");
        view.Refresh();
        view.Follow = false;
        for (var i = 0; i < 10; i++) a.Info($"later {i}");

        Assert.Equal(["kept"], Messages(view));
        Assert.DoesNotContain(ring.ReadSince(0), r => r.Message == "kept");
    }

    [Fact]
    public void Clear_forgets_the_retained_rows_and_continues_from_the_head()
    {
        var (_, a, _, view) = Arrange();
        a.Info($"old");
        view.Refresh();

        view.Clear();
        a.Info($"new");
        view.Refresh();

        Assert.Equal(["new"], Messages(view));
    }

    [Fact]
    public void The_view_retains_at_most_the_ring_capacity()
    {
        var (_, a, _, view) = Arrange(capacity: 8);
        for (var i = 0; i < 20; i++)
        {
            a.Info($"m{i}");
            view.Refresh();
        }

        Assert.Equal(8, view.Retained.Count);
        Assert.Equal(["m12", "m13", "m14", "m15", "m16", "m17", "m18", "m19"], Messages(view));
    }
}
