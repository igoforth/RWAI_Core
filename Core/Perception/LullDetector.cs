namespace AICore.Perception;

public enum LullReason
{
    // The pawn fell asleep and stayed asleep for SettleTicks.
    Sleep,
    // A pawn that has not slept for SleeplessTicks went QuietTicks without perceiving an event of QuietSeverity.
    Quiet,
    // HardCapTicks since the last consolidation, whatever the pawn is doing.
    HardCap,
}

// The numbers behind the lull rules, in ticks (2,500 to an in-game hour, 60,000 to a day). The defaults come from
// the 2026-10-14 probe: one colonist over eight nights fell asleep between 22h and 03h, slept 8,670 to 27,674 ticks
// (about 20,000 typical), fell asleep 52,849 to 66,278 ticks after the previous onset, and was awake at most 57,608
// ticks at a stretch (a raid night). One pawn is a thin sample, so each value keeps a wide margin from what was seen.
public sealed record LullPolicy(
    long SettleTicks,
    long MinIntervalTicks,
    long HardCapTicks,
    long SleeplessTicks,
    long QuietTicks,
    int QuietSeverity,
    long InFlightExpiryTicks)
{
    public static LullPolicy Default { get; } = new(
        // an hour asleep: a third of the shortest sleep seen, long enough that a pawn woken at once does not count
        SettleTicks: 2_500,
        // half a day: under a quarter of the shortest gap between onsets, so naps and a sick pawn's bed rest add at
        // most one more consolidation a day
        MinIntervalTicks: 30_000,
        // two days, the hard cap from AI-MOD-HOOKS.md "Consolidation at lull periods"
        HardCapTicks: 120_000,
        // a day and a half without sleep, half again the longest waking stretch seen, before a pawn counts as one
        // that does not sleep (a sanguophage in deathrest is asleep; an android or a deathless pawn may never be)
        SleeplessTicks: 90_000,
        // six hours without a perceived event of severity 5 or more
        QuietTicks: 15_000,
        QuietSeverity: 5,
        // a job that never answered (send error, server stopped) frees the pawn after half a day
        InFlightExpiryTicks: 30_000);
}

// Decides, per pawn, when the pawn's mind settles enough to sort what it perceived. Pure: the caller feeds it the
// clock, each pawn's sleep state and the server's availability on a periodic check (never per tick), the events the
// pawn perceived as they are recorded, and the outcome of each consolidation. A lull that arrives while the server is
// offline is not lost: an unconsumed sleep still fires if the server comes back while the pawn sleeps, and the hard
// cap catches the rest. Game thread only.
public sealed class LullDetector(LullPolicy? policy = null)
{
    private sealed class Track
    {
        public bool Asleep;
        public long AsleepSince;
        public long LastSleepOnset = -1;
        public bool SleepConsumed;
        public long FirstSeen;
        public long LastConsolidated;
        public long LastSevere = -1;
        public long InFlightSince = -1;
        public bool Held;
    }

    private readonly Dictionary<int, Track> tracks = [];
    private readonly Dictionary<int, long> seeds = [];

    public LullPolicy Policy { get; } = policy ?? LullPolicy.Default;

    public int Tracked => tracks.Count;

    public bool InFlight(int pawn) => tracks.TryGetValue(pawn, out var track) && (track.Held || track.InFlightSince >= 0);

    // The tick of a pawn's last consolidation as the ledger remembers it (the memory state row), so the hard cap
    // survives a reload. A pawn first seen without a seed counts from the moment it is first seen.
    public void Seed(int pawn, long consolidatedTick)
    {
        seeds[pawn] = consolidatedTick;
        if (tracks.TryGetValue(pawn, out var track) && consolidatedTick > track.LastConsolidated) track.LastConsolidated = consolidatedTick;
    }

    // An event the pawn perceived, in whatever role; only events of QuietSeverity or more break a quiet spell.
    public void Perceived(int pawn, long tick, int severity)
    {
        if (severity < Policy.QuietSeverity) return;
        var track = Get(pawn, tick);
        track.LastSevere = Math.Max(track.LastSevere, tick);
    }

    public LullReason? Observe(int pawn, long tick, bool asleep, bool online)
    {
        var track = Get(pawn, tick);
        if (asleep && !track.Asleep)
        {
            track.AsleepSince = tick;
            track.LastSleepOnset = tick;
            track.SleepConsumed = false;
        }
        track.Asleep = asleep;

        if (track.Held) return null;
        if (track.InFlightSince >= 0)
        {
            if (tick - track.InFlightSince < Policy.InFlightExpiryTicks) return null;
            track.InFlightSince = -1;
        }
        if (!online) return null;

        var sinceConsolidated = tick - track.LastConsolidated;
        LullReason? reason = null;
        if (asleep && !track.SleepConsumed && tick - track.AsleepSince >= Policy.SettleTicks && sinceConsolidated >= Policy.MinIntervalTicks)
        {
            track.SleepConsumed = true;
            reason = LullReason.Sleep;
        }
        else if (sinceConsolidated >= Policy.HardCapTicks)
        {
            reason = LullReason.HardCap;
        }
        else if (!asleep && sinceConsolidated >= Policy.MinIntervalTicks
            && tick - (track.LastSleepOnset >= 0 ? track.LastSleepOnset : track.FirstSeen) >= Policy.SleeplessTicks
            && tick - Math.Max(track.LastSevere, track.LastConsolidated) >= Policy.QuietTicks)
        {
            reason = LullReason.Quiet;
        }
        if (reason is not null) track.InFlightSince = tick;
        return reason;
    }

    // A consolidation started outside the rules (a dev action): the pawn is in flight until it completes or fails.
    public void Started(int pawn, long tick) => Get(pawn, tick).InFlightSince = tick;

    // A run of consolidations (a rebuild from the start): no lull fires for the pawn, whatever the in-flight expiry
    // says, until Release, which counts as a consolidation when the run completed.
    public void Hold(int pawn, long tick) => Get(pawn, tick).Held = true;

    public void Release(int pawn, long tick, bool completed)
    {
        var track = Get(pawn, tick);
        track.Held = false;
        if (completed) Completed(pawn, tick);
        else Failed(pawn);
    }

    // The consolidation ran (or found nothing to sort): the pawn's next lull counts from here.
    public void Completed(int pawn, long tick)
    {
        var track = Get(pawn, tick);
        track.InFlightSince = -1;
        track.LastConsolidated = Math.Max(track.LastConsolidated, tick);
    }

    // The consolidation did not happen (refused, failed, dropped); the pawn waits for its next lull.
    public void Failed(int pawn)
    {
        if (tracks.TryGetValue(pawn, out var track)) track.InFlightSince = -1;
    }

    public void Clear()
    {
        tracks.Clear();
        seeds.Clear();
    }

    private Track Get(int pawn, long tick)
    {
        if (tracks.TryGetValue(pawn, out var track)) return track;
        track = new Track { FirstSeen = tick, LastConsolidated = seeds.TryGetValue(pawn, out var seeded) ? seeded : tick };
        tracks[pawn] = track;
        return track;
    }
}
