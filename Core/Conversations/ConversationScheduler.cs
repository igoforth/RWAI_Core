using System.Globalization;

namespace AICore.Conversations;

// One trigger as the scheduler weighs it. Key identifies it while queued or in flight. Speakers are pawn ids, the
// initiator first. Intercepted triggers hold a vanilla interaction and cannot wait, so they are never queued. PairKey
// and PairThrottleTicks are the per-pair throttle (ConversationKeys.Pair and the spec's window). OnScreen, Selected and
// History (a family relation, lovers, or an opinion of 40 or more in magnitude either way) raise the priority; Forced
// (a dev action, a player's order) skips the budget and the caps but never puts a pawn in two conversations at once.
// FollowsEvent marks a situation that voices what the game just did (a fight's end, a break, a recruit attempt): the
// per-pawn cooldown, which paces the talk that led there, does not hold it back; the bucket, the daily cap and the
// pair throttle still do. Ambient marks talk nothing in the game waits for (a few gathered, CONVERSATION.md 24): like
// chitchat it needs a speaker on screen or selected and the bucket over half full, but it may queue. Yields marks talk an
// interrupting one (a remark, Interrupts) may cut short (TriggerSpec.Yields): neither it in flight nor the cooldown it
// left holds the interrupting one back, and it does not take a lane slot from it; the caller cancels it on admission.
public sealed record ConversationCandidate(
    string Key,
    ConversationTier Tier,
    int Severity,
    IReadOnlyList<int> Speakers,
    bool Intercepted,
    bool Chitchat = false,
    bool OnScreen = false,
    bool Selected = false,
    bool History = false,
    string? PairKey = null,
    long PairThrottleTicks = 0,
    int Cost = 1,
    bool Forced = false,
    bool FollowsEvent = false,
    bool Ambient = false,
    bool Yields = false,
    bool Interrupts = false)
{
    // Severity, plus 2 with the selected pawn, plus 1 on screen, plus 1 for a pair with history.
    public int Priority => Severity + (Selected ? 2 : 0) + (OnScreen ? 1 : 0) + (History ? 1 : 0);
}

// What the scheduler is told about the world at each call: whether conversations may run at all (runtime Online,
// the provider's limit ok, recording on, the feature on) and the JobClient's lane: how many jobs it may run at once,
// how many are queued and how many jobs other than conversations are in flight.
public sealed record SchedulerGate(bool Online, bool LimitOk, bool Recording, bool Enabled, int ClientQueued = 0, int OtherInFlight = 0)
{
    public static SchedulerGate Open { get; } = new(true, true, true, true);
}

public enum Admission
{
    Admit,
    Queue,
    Decline,
}

public sealed record SchedulerVerdict(Admission Admission, string Reason)
{
    public bool Admitted => Admission == Admission.Admit;
}

// The counts and bucket the dev readout shows.
public sealed record SchedulerSnapshot(
    ModelProvider Provider,
    double RatePerMinute,
    double Tokens,
    double Capacity,
    bool Throttled,
    bool Capped,
    double? MedianSeconds,
    int InFlight,
    int Queued,
    int Admitted,
    int Declined,
    int Expired,
    IReadOnlyDictionary<string, int> DeclineReasons)
{
    public string Render() => string.Create(CultureInfo.InvariantCulture,
        $"{Provider}: {Tokens:0.0}/{Capacity:0.0} tokens at {RatePerMinute:0.#}/min{(Throttled ? " (throttled)" : "")}{(Capped ? " (capped)" : "")}, median {(MedianSeconds is { } m ? $"{m:0.0} s" : "unmeasured")}; {InFlight} in flight, {Queued} queued; {Admitted} admitted, {Declined} declined, {Expired} expired");
}

// Admission for conversations (CONVERSATION.md 7): a token bucket per provider, a short priority queue for
// triggers that can wait, per-pawn caps and the lane rule that keeps conversations from crowding out the other jobs.
// Pure and single-threaded (the game thread owns it); `now` is real seconds, `tick` the game tick.
//
// Offer runs the rules in order:
//  1. decline when the gate is closed (not Online, the limit not ok, recording or the feature off);
//  2. decline when a speaker is in a conversation in flight, inside its real-time cooldown (unless the trigger follows
//     an event), past its daily cap, or the pair is inside its throttle window; an interrupting trigger passes over a
//     talk that yields and the cooldown such a talk left;
//  3. admit when the bucket and the lane allow;
//  4. otherwise an intercepted trigger is declined (vanilla runs now) and any other queued.
// Chitchat is admitted only with a participant on screen or selected and the bucket over half full, and never queued;
// an ambient trigger takes the same bar and may queue.
// A provider whose plan takes only tiers A and B (Claude Code) declines tier C.
public sealed class ConversationScheduler(BudgetPolicy policy, ConversationRate rate = ConversationRate.Normal)
{
    public const int QueueCapacity = 6;
    public const double QueueExpirySeconds = 20;
    public const long QueueExpiryTicks = 2_500;
    public const double TierCCooldownSeconds = 90;
    public const double TierBCooldownSeconds = 20;
    public const int DailyCap = 12;
    public const long TicksPerDay = 60_000;

    private readonly Dictionary<string, ConversationCandidate> inFlight = new(StringComparer.Ordinal);
    private readonly List<Queued> queue = [];
    private readonly Dictionary<int, PawnRecord> pawns = [];
    private readonly Dictionary<string, long> pairs = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> declineReasons = new(StringComparer.Ordinal);
    private long order;
    private int admitted;
    private int declined;
    private int expired;

    private sealed record Queued(ConversationCandidate Candidate, double Since, long SinceTick, long Order);

    private sealed class PawnRecord
    {
        public double CooldownUntil { get; set; } = double.NegativeInfinity;
        // the cooldown left by talk that does not yield, which holds back an interrupting trigger too
        public double FirmCooldownUntil { get; set; } = double.NegativeInfinity;
        public List<long> Voiced { get; } = [];
    }

    public ConversationBudget Budget { get; } = new(policy, rate);

    public int InFlightCount => inFlight.Count;

    public int QueuedCount => queue.Count;

    public bool IsInFlight(string key) => inFlight.ContainsKey(key);

    // Whether the candidate still waits in the queue (not yet admitted, expired or shed).
    public bool IsQueued(string key) => queue.Exists(q => string.Equals(q.Candidate.Key, key, StringComparison.Ordinal));

    public bool Speaking(int pawn) => inFlight.Values.Any(c => c.Speakers.Contains(pawn));

    // Whether the pawn speaks in a conversation in flight that does not yield to an interrupting one.
    public bool SpeakingFirmly(int pawn) => inFlight.Values.Any(c => !c.Yields && c.Speakers.Contains(pawn));

    // The talks in flight that yield and share a speaker with the candidate: what it cuts short when it interrupts.
    public IReadOnlyList<string> Yielding(ConversationCandidate candidate)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        return [.. inFlight.Values.Where(c => c.Yields && !string.Equals(c.Key, candidate.Key, StringComparison.Ordinal) && c.Speakers.Any(candidate.Speakers.Contains)).Select(c => c.Key)];
    }

    // A talk in flight no longer yields (its social fight was rolled): it and the cooldown it left now hold an
    // interrupting trigger back like any other.
    public void Firm(string key, double now)
    {
        if (!inFlight.TryGetValue(key, out var candidate) || !candidate.Yields) return;
        inFlight[key] = candidate with { Yields = false };
        var cooldown = Cooldown(candidate.Tier);
        foreach (var pawn in candidate.Speakers)
        {
            if (cooldown > 0 && pawns.TryGetValue(pawn, out var record)) record.FirmCooldownUntil = Math.Max(record.FirmCooldownUntil, now + cooldown);
        }
    }

    // Takes a candidate out of the queue (cut short before it began); true when it was there.
    public bool Unqueue(string key) => queue.RemoveAll(q => string.Equals(q.Candidate.Key, key, StringComparison.Ordinal)) > 0;

    // Whether the pair (or group) key is inside its throttle window at tick.
    public bool PairHeld(string pairKey, long tick) => pairs.TryGetValue(pairKey, out var until) && tick < until;

    public SchedulerVerdict Offer(ConversationCandidate candidate, SchedulerGate gate, double now, long tick)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        ArgumentNullException.ThrowIfNull(gate);
        Budget.Refill(now);
        var verdict = Weigh(candidate, gate, now, tick);
        switch (verdict.Admission)
        {
            case Admission.Admit:
                Start(candidate, now, tick);
                break;
            case Admission.Queue:
                Enqueue(candidate, now, tick);
                break;
            default:
                Declined(verdict.Reason);
                break;
        }
        return verdict;
    }

    // The next queued candidate the bucket and lane now allow, admitted and removed from the queue; expired ones are
    // dropped on the way. Null when none can go.
    public ConversationCandidate? TakeQueued(SchedulerGate gate, double now, long tick)
    {
        ArgumentNullException.ThrowIfNull(gate);
        Budget.Refill(now);
        Expire(now, tick);
        foreach (var entry in Ordered())
        {
            var verdict = Weigh(entry.Candidate, gate, now, tick);
            if (!verdict.Admitted) continue;
            _ = queue.Remove(entry);
            Start(entry.Candidate, now, tick);
            return entry.Candidate;
        }
        return null;
    }

    // A conversation's job is over (answered, failed or timed out); its speakers are free. A measured duration from
    // an answered job feeds the adaptive rate.
    public void Finished(string key, TimeSpan? duration = null)
    {
        if (!inFlight.Remove(key)) return;
        if (duration is { } measured) Budget.Measured(measured);
    }

    // Takes back an admission whose conversation never started (the vanilla interaction did not happen): the speakers
    // are free, the token is refunded, and the pair's throttle and the pawns' counts are as they were.
    public void Withdraw(string key, long tick)
    {
        if (!inFlight.Remove(key, out var candidate)) return;
        admitted--;
        if (!candidate.Forced) Budget.Spend(-candidate.Cost);
        if (candidate.PairKey is { } pair) _ = pairs.Remove(pair);
        foreach (var pawn in candidate.Speakers)
        {
            if (!pawns.TryGetValue(pawn, out var record)) continue;
            record.CooldownUntil = double.NegativeInfinity;
            record.FirmCooldownUntil = double.NegativeInfinity;
            var at = record.Voiced.LastIndexOf(tick);
            if (at >= 0) record.Voiced.RemoveAt(at);
        }
    }

    // The provider reported a throttle (rate halves for ConversationBudget.ThrottleSeconds) or its limit (anything
    // but ok caps the bucket until the next ok).
    public void Throttled(double now) => Budget.Throttled(now);

    public void Limit(string? limit) => Budget.Capped = string.Equals(limit, "plan_cap", StringComparison.Ordinal);

    // A new game session: nothing in flight or queued carries over, and the pawn and pair windows start over.
    public void Reset()
    {
        inFlight.Clear();
        queue.Clear();
        pawns.Clear();
        pairs.Clear();
    }

    public SchedulerSnapshot Snapshot(double now)
    {
        Budget.Refill(now);
        return new SchedulerSnapshot(Budget.Policy.Provider, Budget.RatePerMinute(now), Budget.Tokens, Budget.Capacity(now), Budget.ThrottledAt(now), Budget.Capped,
            Budget.Median(), inFlight.Count, queue.Count, admitted, declined, expired, new Dictionary<string, int>(declineReasons, StringComparer.Ordinal));
    }

    private SchedulerVerdict Weigh(ConversationCandidate candidate, SchedulerGate gate, double now, long tick)
    {
        if (!gate.Online) return Decline("offline");
        if (!gate.LimitOk) return Decline("provider limit");
        if (!gate.Recording) return Decline("recording off");
        if (!gate.Enabled) return Decline("feature off");
        if (candidate.Speakers.Any(candidate.Interrupts ? SpeakingFirmly : Speaking)) return Decline("speaker busy");
        if (!candidate.Forced)
        {
            if (Budget.Policy.TiersAbOnly && candidate.Tier == ConversationTier.C) return Decline("tier C off on this provider");
            if (!candidate.FollowsEvent && candidate.Speakers.Any(p => InCooldown(p, candidate.Tier, now, candidate.Interrupts))) return Decline("speaker cooldown");
            if (candidate.Speakers.Any(p => PastDailyCap(p, candidate.Tier, tick))) return Decline("daily cap");
            if (candidate.PairKey is { } pair && pairs.TryGetValue(pair, out var until) && tick < until) return Decline("pair throttle");
            if (candidate.Chitchat && !(candidate.OnScreen || candidate.Selected)) return Decline("chitchat off screen");
            if (candidate.Chitchat && !Budget.AboveHalf(now)) return Decline("chitchat budget");
            if (candidate.Ambient && !(candidate.OnScreen || candidate.Selected)) return Decline("ambient off screen");
            if (candidate.Ambient && !Budget.AboveHalf(now)) return Decline("ambient budget");
        }
        var lane = LaneOpen(gate, candidate.Interrupts ? Yielding(candidate).Count : 0);
        if (lane && (candidate.Forced || Budget.CanSpend(candidate.Cost, candidate.Tier))) return new SchedulerVerdict(Admission.Admit, "admitted");
        var reason = lane ? "budget" : "lane";
        if (candidate.Intercepted || candidate.Chitchat) return Decline(reason);
        return new SchedulerVerdict(Admission.Queue, reason);
    }

    // At most the provider's concurrency of conversations at once; with one slot, a conversation goes only when the
    // client's queue is empty and nothing but conversations is in flight, so a queued consolidation or art job always
    // goes first and a held interaction never waits behind one into its fallback.
    // Talks the candidate cuts short (yielding) leave their slots to it.
    private bool LaneOpen(SchedulerGate gate, int yielding)
    {
        var width = Math.Max(1, Budget.Policy.Concurrency);
        if (inFlight.Count - yielding >= width) return false;
        return width > 1 || (gate.ClientQueued == 0 && gate.OtherInFlight == 0);
    }

    private bool InCooldown(int pawn, ConversationTier tier, double now, bool firmOnly) =>
        tier != ConversationTier.A && pawns.TryGetValue(pawn, out var record) && now < (firmOnly ? record.FirmCooldownUntil : record.CooldownUntil);

    private static double Cooldown(ConversationTier tier) => tier switch
    {
        ConversationTier.C => TierCCooldownSeconds,
        ConversationTier.B => TierBCooldownSeconds,
        _ => 0,
    };

    private bool PastDailyCap(int pawn, ConversationTier tier, long tick) =>
        tier != ConversationTier.A && pawns.TryGetValue(pawn, out var record) && record.Voiced.Count(t => tick - t < TicksPerDay && t <= tick) >= DailyCap;

    private void Start(ConversationCandidate candidate, double now, long tick)
    {
        inFlight[candidate.Key] = candidate;
        admitted++;
        if (!candidate.Forced) Budget.Spend(candidate.Cost);
        if (candidate.PairKey is { } pair && candidate.PairThrottleTicks > 0) pairs[pair] = tick + candidate.PairThrottleTicks;
        var cooldown = Cooldown(candidate.Tier);
        foreach (var pawn in candidate.Speakers)
        {
            if (!pawns.TryGetValue(pawn, out var record))
            {
                record = new PawnRecord();
                pawns[pawn] = record;
            }
            if (cooldown > 0) record.CooldownUntil = Math.Max(record.CooldownUntil, now + cooldown);
            if (cooldown > 0 && !candidate.Yields) record.FirmCooldownUntil = Math.Max(record.FirmCooldownUntil, now + cooldown);
            if (candidate.Tier == ConversationTier.A) continue;
            record.Voiced.Add(tick);
            _ = record.Voiced.RemoveAll(t => tick - t >= TicksPerDay);
        }
        if (pairs.Count > 1024) PrunePairs(tick);
    }

    private void Enqueue(ConversationCandidate candidate, double now, long tick)
    {
        _ = queue.RemoveAll(q => string.Equals(q.Candidate.Key, candidate.Key, StringComparison.Ordinal));
        queue.Add(new Queued(candidate, now, tick, order++));
        while (queue.Count > QueueCapacity)
        {
            var last = Ordered()[^1];
            _ = queue.Remove(last);
            expired++;
        }
    }

    // Highest priority first; among equals the oldest first, so a full queue sheds the newest of the lowest.
    private List<Queued> Ordered() => [.. queue.OrderByDescending(q => q.Candidate.Priority).ThenBy(q => q.Order)];

    private void Expire(double now, long tick)
    {
        expired += queue.RemoveAll(q => now - q.Since >= QueueExpirySeconds || tick - q.SinceTick >= QueueExpiryTicks);
    }

    private void PrunePairs(long tick)
    {
        foreach (var key in pairs.Where(p => p.Value <= tick).Select(p => p.Key).ToList()) _ = pairs.Remove(key);
    }

    private static SchedulerVerdict Decline(string reason) => new(Admission.Decline, reason);

    private void Declined(string reason)
    {
        declined++;
        declineReasons[reason] = declineReasons.TryGetValue(reason, out var count) ? count + 1 : 1;
    }
}
