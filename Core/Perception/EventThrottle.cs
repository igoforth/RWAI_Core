using AICore.Ledger;

namespace AICore.Perception;

// Drops repeats: an event of the same kind about the same subject within the kind's window of the last admitted
// one. The subject is the hook's key for "the same thing happening again" (a letter's label, a pawn and a thought
// def, a mental state over a pack of animals), so a raid that triggers twenty identical messages costs one row.
// A rejected event does not extend the window. Game thread only.
public sealed class EventThrottle(Func<EventKind, long>? window = null)
{
    // Past this many remembered subjects the expired ones are dropped.
    public const int PruneAbove = 4096;

    // A critical alert's own message ("Critical alert: Major break risk") repeats each time the alert re-arms, which
    // on a bad day is every few hours; one row a day per alert text says the condition held.
    public const long CriticalAlertWindow = 60_000;

    // Each admitted subject remembers its own window, so pruning expires it on its own terms.
    private readonly Dictionary<(EventKind Kind, string Subject), (long Tick, long Window)> lastAdmitted = [];
    private readonly Func<EventKind, long> window = window ?? DefaultWindow;

    public int Count => lastAdmitted.Count;

    // In ticks (2,500 to an in-game hour). Deaths are unique per pawn and never repeat, so their window only
    // guards against a hook firing twice for one death.
    public static long DefaultWindow(EventKind kind) => kind switch
    {
        EventKind.Letter => 60,
        EventKind.Message => 600,
        EventKind.Death => 60,
        EventKind.Downed => 2_500,
        // one carry is one event: a carrier who sets the pawn down and picks it up again on the way out is the same
        EventKind.CarriedOff => 7_500,
        EventKind.MentalState => 2_500,
        EventKind.Incident => 60,
        EventKind.Tale => 2_500,
        EventKind.Interaction => 2_500,
        // RimTalk holds a spoken thought back 60,000 to 150,000 ticks; half a day keeps a daily repeat (kibble,
        // a dead relative's thought re-stacking) to at most two rows a day per pawn
        EventKind.Thought => 30_000,
        // a conversation's subject is its own key, so the window only guards against applying one reply twice; the
        // pair throttles live in the conversation scheduler
        EventKind.Conversation => 60,
        _ => 0,
    };

    public bool Admit(EventKind kind, string subject, long tick) => Admit(kind, subject, tick, window(kind));

    // The same subject key with a window of the caller's choosing instead of the kind's.
    public bool Admit(EventKind kind, string subject, long tick, long windowTicks)
    {
        ArgumentNullException.ThrowIfNull(subject);
        var key = (kind, subject);
        if (lastAdmitted.TryGetValue(key, out var last) && tick >= last.Tick && tick - last.Tick < windowTicks) return false;
        lastAdmitted[key] = (tick, windowTicks);
        if (lastAdmitted.Count > PruneAbove) Prune(tick);
        return true;
    }

    public void Clear() => lastAdmitted.Clear();

    private void Prune(long tick)
    {
        foreach (var key in lastAdmitted.Where(pair => tick - pair.Value.Tick >= pair.Value.Window).Select(pair => pair.Key).ToList())
            _ = lastAdmitted.Remove(key);
    }
}
