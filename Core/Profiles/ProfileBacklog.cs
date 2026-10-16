namespace AICore.Profiles;

// Why a pawn came to the colony's attention; the order is the priority, highest first.
public enum ProfileTrigger
{
    // joined the colony, was born into it, or was taken prisoner
    Joined = 0,
    Captured = 1,
    // named in an event or letter with a colony participant or witness
    Named = 2,
    // traded with, bestowed or received a title, a quest pawn on acceptance
    Dealt = 3,
    // arrived or was met: a visitor, trader, traveler or quest arrival
    Arrived = 4,
    // a relative of a colonist who has not appeared in person
    Relative = 5,
    // present and visible without any event, or an individually salient raider
    Seen = 6,
}

public sealed record ProfileRequest(int Pawn, ProfileTrigger Trigger, long Tick);

// The pawns waiting for a profile, deduplicated by thingIDNumber against the profiles the ledger already holds and
// the jobs in flight, ordered by trigger then by arrival. Bounded: when full, an offer evicts the lowest-priority
// request if it ranks above it, and is otherwise dropped; a later trigger re-offers it, and losing the queue on
// reload is acceptable for the same reason. Game thread only.
public sealed class ProfileBacklog(int capacity = ProfileBacklog.DefaultCapacity)
{
    public const int DefaultCapacity = 64;

    private readonly List<ProfileRequest> waiting = [];
    private readonly HashSet<int> known = [];
    private readonly HashSet<int> inFlight = [];

    public int Capacity { get; } = capacity > 0 ? capacity : throw new ArgumentOutOfRangeException(nameof(capacity));

    public int Count => waiting.Count;

    public int InFlightCount => inFlight.Count;

    public bool IsKnown(int pawn) => known.Contains(pawn);

    public bool IsPending(int pawn) => inFlight.Contains(pawn) || waiting.Exists(r => r.Pawn == pawn);

    // The pawns whose profiles the ledger already holds, so a trigger for one of them costs a set lookup.
    public void Seed(IEnumerable<int> profiled)
    {
        ArgumentNullException.ThrowIfNull(profiled);
        foreach (var pawn in profiled) _ = known.Add(pawn);
    }

    // Returns true when the pawn now waits (newly, or raised to a higher trigger).
    public bool Offer(int pawn, ProfileTrigger trigger, long tick)
    {
        if (known.Contains(pawn) || inFlight.Contains(pawn)) return false;
        var index = waiting.FindIndex(r => r.Pawn == pawn);
        if (index >= 0)
        {
            if (waiting[index].Trigger <= trigger) return false;
            waiting[index] = waiting[index] with { Trigger = trigger };
            return true;
        }
        if (waiting.Count >= Capacity)
        {
            var lowest = LowestIndex();
            if (waiting[lowest].Trigger <= trigger) return false;
            waiting.RemoveAt(lowest);
        }
        waiting.Add(new ProfileRequest(pawn, trigger, tick));
        return true;
    }

    // The highest-priority request, earliest first among equals; the pawn counts as in flight until Completed or Failed.
    public ProfileRequest? Take()
    {
        if (waiting.Count == 0) return null;
        var best = 0;
        for (var i = 1; i < waiting.Count; i++)
        {
            if (waiting[i].Trigger < waiting[best].Trigger) best = i;
        }
        var request = waiting[best];
        waiting.RemoveAt(best);
        _ = inFlight.Add(request.Pawn);
        return request;
    }

    // Takes one pawn out of turn (a profile asked for now), whether or not it waits or is already profiled; it counts
    // as in flight like a taken request. False when it is in flight already.
    public bool Claim(int pawn)
    {
        if (inFlight.Contains(pawn)) return false;
        _ = waiting.RemoveAll(r => r.Pawn == pawn);
        _ = known.Remove(pawn);
        return inFlight.Add(pawn);
    }

    public void Completed(int pawn)
    {
        _ = inFlight.Remove(pawn);
        _ = known.Add(pawn);
    }

    public void Failed(int pawn) => inFlight.Remove(pawn);

    // A pawn whose profile is gone (never written, or the player asked for it again) can be offered again.
    public void Forget(int pawn)
    {
        _ = known.Remove(pawn);
        _ = inFlight.Remove(pawn);
    }

    public void Clear()
    {
        waiting.Clear();
        known.Clear();
        inFlight.Clear();
    }

    private int LowestIndex()
    {
        var lowest = 0;
        for (var i = 1; i < waiting.Count; i++)
        {
            if (waiting[i].Trigger >= waiting[lowest].Trigger) lowest = i;
        }
        return lowest;
    }
}

// A profile step to try again: the pawn, the trigger it came in on, and whether only its split failed.
public sealed record ProfileRetry(int Pawn, ProfileTrigger Trigger, bool SplitOnly);

// Profile jobs that failed (an error, no answer, an empty reply) are tried again after a bounded backoff in real
// time, 1, 5 and 15 minutes after the first, second and third failure, and then not again this session. While a
// pawn waits out its delay, or after it was given up, offers for it are ignored, so a colonist re-offered every tick
// cannot hammer a provider that keeps failing. Succeeded forgets the pawn. Game thread only.
public sealed class ProfileRetries
{
    public static IReadOnlyList<TimeSpan> Delays { get; } = [TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(15)];

    private sealed record State(int Failures, DateTime? Due, ProfileRetry Retry);

    private readonly Dictionary<int, State> states = [];

    // Records a failure: the delay before the next try, or null when the pawn is given up for the session.
    public TimeSpan? Failed(ProfileRetry retry, DateTime now)
    {
        ArgumentNullException.ThrowIfNull(retry);
        var failures = states.TryGetValue(retry.Pawn, out var state) ? state.Failures + 1 : 1;
        if (failures > Delays.Count)
        {
            states[retry.Pawn] = new State(failures, null, retry);
            return null;
        }
        var delay = Delays[failures - 1];
        states[retry.Pawn] = new State(failures, now + delay, retry);
        return delay;
    }

    // Whether offers for the pawn wait: it is backing off, or was given up.
    public bool Holds(int pawn, DateTime now) =>
        states.TryGetValue(pawn, out var state) && (state.Due is not { } due ? state.Failures > Delays.Count : due > now);

    public bool GaveUp(int pawn) => states.TryGetValue(pawn, out var state) && state.Failures > Delays.Count;

    // The retries whose delay has passed; each is released (offers pass again) and
    // keeps its failure count for the next failure.
    public IReadOnlyList<ProfileRetry> Due(DateTime now)
    {
        var due = new List<ProfileRetry>();
        foreach (var (pawn, state) in states.ToList())
        {
            if (state.Due is not { } at || at > now) continue;
            states[pawn] = state with { Due = null };
            due.Add(state.Retry);
        }
        return due;
    }

    public void Succeeded(int pawn) => states.Remove(pawn);

    public void Clear() => states.Clear();
}
