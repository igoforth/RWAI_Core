using System.Diagnostics;

namespace AICore.Diagnostics;

// One thing a developer can trigger from the Actions tab: a button under a category, an optional status text drawn
// beside it, and an optional enabled check. Run keeps the last outcome so the tab can show it for a moment.
public sealed class DevAction
{
    internal DevAction(long id, string category, string label, Action run, Func<string>? status, Func<bool>? enabled)
    {
        Id = id;
        Category = category;
        Label = label;
        Run = run;
        Status = status;
        Enabled = enabled;
    }

    public long Id { get; }

    public string Category { get; }

    public string Label { get; }

    public Action Run { get; }

    public Func<string>? Status { get; }

    public Func<bool>? Enabled { get; }

    // What the last run reported, with the Stopwatch timestamp it was set at; cleared by the next run.
    public DevActionOutcome? LastOutcome { get; internal set; }

    public bool IsEnabled()
    {
        try
        {
            return Enabled?.Invoke() ?? true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    // The status text, or what went wrong reading it; empty without a status func.
    public string StatusText()
    {
        if (Status is null) return "";
        try
        {
            return Status() ?? "";
        }
        catch (Exception ex)
        {
            return $"status failed: {ex.GetType().Name}";
        }
    }

    public bool Matches(string search)
    {
        if (string.IsNullOrWhiteSpace(search)) return true;
        foreach (var token in search.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!Label.Contains(token, StringComparison.OrdinalIgnoreCase) && !Category.Contains(token, StringComparison.OrdinalIgnoreCase))
                return false;
        }
        return true;
    }
}

public sealed record DevActionOutcome(bool Failed, string Message, long Timestamp)
{
    public TimeSpan Age => Stopwatch.GetElapsedTime(Timestamp);
}

public sealed record DevActionGroup(string Category, IReadOnlyList<DevAction> Actions);

// Unregisters the action when disposed; a feature mod keeps it for the actions it owns.
public sealed class DevActionHandle : IDisposable
{
    private DevAction? action;

    internal DevActionHandle(DevAction action) => this.action = action;

    public DevAction? Action => action;

    public void Dispose()
    {
        if (action is null) return;
        DevActions.Unregister(action);
        action = null;
    }
}

// The registry behind the Actions tab: AICore and any feature mod register what a developer may trigger, grouped
// by category in registration order. Run executes on the calling thread (the tab draws on the game thread) under
// an Info span in the DevActions category, so a failure is a failed span in the feed and an outcome on the button.
public static class DevActions
{
    public static readonly TimeSpan OutcomeVisible = TimeSpan.FromSeconds(5);

    private static readonly Lock gate = new();
    private static readonly List<DevAction> actions = [];
    private static long nextId;
    private static IReadOnlyList<DevActionGroup>? groups;

    public static IReadOnlyList<DevActionGroup> Groups
    {
        get
        {
            lock (gate)
            {
                return groups ??= [.. actions.GroupBy(a => a.Category, StringComparer.Ordinal).Select(g => new DevActionGroup(g.Key, [.. g]))];
            }
        }
    }

    public static DevActionHandle Register(string category, string label, Action run, Func<string>? status = null, Func<bool>? enabled = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(category);
        ArgumentException.ThrowIfNullOrWhiteSpace(label);
        ArgumentNullException.ThrowIfNull(run);
        lock (gate)
        {
            var action = new DevAction(++nextId, category, label, run, status, enabled);
            actions.Add(action);
            groups = null;
            return new DevActionHandle(action);
        }
    }

    internal static void Unregister(DevAction action)
    {
        lock (gate)
        {
            if (actions.Remove(action)) groups = null;
        }
    }

    // Runs the action and records its outcome; a thrown exception is caught, written as a failed span and returned.
    public static DevActionOutcome Run(DevAction action)
    {
        ArgumentNullException.ThrowIfNull(action);
        using var span = DevLog.Actions.Operation($"{action.Category}: {action.Label}");
        DevActionOutcome outcome;
        try
        {
            action.Run();
            outcome = new DevActionOutcome(false, "done", Stopwatch.GetTimestamp());
            _ = span.Return("done");
        }
        catch (Exception ex)
        {
            _ = span.Fail(ex);
            outcome = new DevActionOutcome(true, $"{ex.GetType().Name}: {ex.Message}", Stopwatch.GetTimestamp());
        }
        action.LastOutcome = outcome;
        return outcome;
    }

    // The outcome still worth showing beside the button, or null once it has aged out.
    public static DevActionOutcome? RecentOutcome(DevAction action)
    {
        ArgumentNullException.ThrowIfNull(action);
        var outcome = action.LastOutcome;
        return outcome is not null && outcome.Age < OutcomeVisible ? outcome : null;
    }

    // A status func that recomputes at most once per interval, for a status that reads the ledger or walks the map.
    public static Func<string> Throttled(Func<string> status, TimeSpan every)
    {
        ArgumentNullException.ThrowIfNull(status);
        var last = 0L;
        var cached = "";
        return () =>
        {
            if (last != 0 && Stopwatch.GetElapsedTime(last) < every) return cached;
            cached = status();
            last = Stopwatch.GetTimestamp();
            return cached;
        };
    }
}
