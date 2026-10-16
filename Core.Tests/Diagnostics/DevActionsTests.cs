using AICore.Diagnostics;

namespace AICore.Tests.Diagnostics;

// The registry is process-wide; each test registers under its own category names and disposes its handles.
public class DevActionsTests
{
    private static DevActionGroup? Group(string category) => DevActions.Groups.SingleOrDefault(g => g.Category == category);

    [Fact]
    public void Actions_group_by_category_in_registration_order()
    {
        using var a = DevActions.Register("Order A", "first", () => { });
        using var b = DevActions.Register("Order B", "second", () => { });
        using var c = DevActions.Register("Order A", "third", () => { });

        var groups = DevActions.Groups.Where(g => g.Category.StartsWith("Order ", StringComparison.Ordinal)).ToList();

        Assert.Equal(["Order A", "Order B"], groups.Select(g => g.Category));
        Assert.Equal(["first", "third"], groups[0].Actions.Select(x => x.Label));
        Assert.Equal(["second"], groups[1].Actions.Select(x => x.Label));
        Assert.Same(a.Action, groups[0].Actions[0]);
    }

    [Fact]
    public void Disposing_the_handle_unregisters_once()
    {
        var handle = DevActions.Register("Unregister", "gone", () => { });
        Assert.NotNull(Group("Unregister"));

        handle.Dispose();
        handle.Dispose();

        Assert.Null(Group("Unregister"));
        Assert.Null(handle.Action);
    }

    [Fact]
    public void Status_and_enabled_funcs_are_read_and_their_failures_contained()
    {
        var count = 3;
        using var live = DevActions.Register("Funcs", "live", () => { }, () => $"{count} waiting", () => count > 0);
        using var broken = DevActions.Register("Funcs", "broken", () => { }, () => throw new InvalidOperationException("no"), () => throw new InvalidOperationException("no"));
        using var plain = DevActions.Register("Funcs", "plain", () => { });

        Assert.Equal("3 waiting", live.Action!.StatusText());
        Assert.True(live.Action.IsEnabled());
        count = 0;
        Assert.False(live.Action.IsEnabled());
        Assert.Equal("status failed: InvalidOperationException", broken.Action!.StatusText());
        Assert.False(broken.Action.IsEnabled());
        Assert.Equal("", plain.Action!.StatusText());
        Assert.True(plain.Action.IsEnabled());
    }

    [Fact]
    public void Run_executes_records_the_outcome_and_writes_a_span()
    {
        DevLog.Actions.MinLevel = LogLevel.Trace;
        var ran = 0;
        using var handle = DevActions.Register("Run", "count", () => ran++);
        var since = DevLog.Enable().Head;

        var outcome = DevActions.Run(handle.Action!);

        Assert.Equal(1, ran);
        Assert.False(outcome.Failed);
        Assert.Equal("done", outcome.Message);
        Assert.Same(outcome, DevActions.RecentOutcome(handle.Action!));
        Assert.True(outcome.Age < DevActions.OutcomeVisible);
        var records = DevLog.Enable().ReadSince(since).Where(r => ReferenceEquals(r.Category, DevLog.Actions)).ToList();
        Assert.Equal([TraceKind.SpanStart, TraceKind.SpanEnd], records.Select(r => r.Kind));
        Assert.Contains("Run: count", records[0].Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_throwing_action_is_a_failed_span_and_a_failed_outcome()
    {
        DevLog.Actions.MinLevel = LogLevel.Trace;
        using var handle = DevActions.Register("Fail", "boom", () => throw new InvalidOperationException("bad"));
        var since = DevLog.Enable().Head;

        var outcome = DevActions.Run(handle.Action!);

        Assert.True(outcome.Failed);
        Assert.Equal("InvalidOperationException: bad", outcome.Message);
        var fail = DevLog.Enable().ReadSince(since).Single(r => ReferenceEquals(r.Category, DevLog.Actions) && r.Kind == TraceKind.SpanFail);
        Assert.Contains("Fail: boom", fail.Message, StringComparison.Ordinal);
        Assert.Contains("InvalidOperationException: bad", fail.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Search_matches_label_and_category_words()
    {
        using var handle = DevActions.Register("Perception", "Consolidate selected pawn now", () => { });
        var action = handle.Action!;

        Assert.True(action.Matches(""));
        Assert.True(action.Matches("pawn"));
        Assert.True(action.Matches("percep consol"));
        Assert.False(action.Matches("ledger"));
    }

    [Fact]
    public void A_throttled_status_recomputes_once_per_interval()
    {
        var calls = 0;
        var status = DevActions.Throttled(() => (++calls).ToString(System.Globalization.CultureInfo.InvariantCulture), TimeSpan.FromMinutes(1));

        Assert.Equal("1", status());
        Assert.Equal("1", status());
        Assert.Equal(1, calls);
    }

    [Fact]
    public void Registration_validates_its_arguments()
    {
        Assert.Throws<ArgumentException>(() => DevActions.Register("", "x", () => { }));
        Assert.Throws<ArgumentException>(() => DevActions.Register("x", " ", () => { }));
        Assert.Throws<ArgumentNullException>(() => DevActions.Register("x", "x", null!));
    }
}
