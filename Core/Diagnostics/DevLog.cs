using System.Collections.Concurrent;

namespace AICore.Diagnostics;

// The feed: one ring for the process, the categories the mods write under, and the environment stamped on every
// record. The mod publishes the game tick each frame and the game thread's id once; AIItems registers its own
// category through Category.
public static class DevLog
{
    private static readonly ConcurrentDictionary<string, TraceCategory> categories = new(StringComparer.Ordinal);

    public static TraceRing Ring { get; } = new();

    public static TraceCategory Runtime { get; } = Category("Runtime");
    public static TraceCategory Process { get; } = Category("Process");
    public static TraceCategory Rpc { get; } = Category("Rpc");
    public static TraceCategory Ledger { get; } = Category("Ledger");
    public static TraceCategory Perception { get; } = Category("Perception");
    public static TraceCategory UI { get; } = Category("UI");
    public static TraceCategory Server { get; } = Category("Server");
    public static TraceCategory Harmony { get; } = Category("Harmony");
    public static TraceCategory Actions { get; } = Category("DevActions");

    // Every category registered so far, for the window's filter row.
    public static IReadOnlyCollection<TraceCategory> Categories => [.. categories.Values];

    // The game tick records are stamped with; the mod sets it each frame, -1 outside a game.
    public static int Tick
    {
        get => Ring.Tick;
        set => Ring.Tick = value;
    }

    // The game thread's managed id; the mod sets it from the first frame.
    public static int MainThreadId
    {
        get => Ring.MainThreadId;
        set => Ring.MainThreadId = value;
    }

    // The category of that name, created on first use; the same instance every time after.
    public static TraceCategory Category(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return categories.GetOrAdd(name, static n => new TraceCategory(n, Ring));
    }
}
