using System.Globalization;
using AICore.Profiles;

namespace AICore.Conversations;

// What puts a colonist in company for a few gathered to talk (CONVERSATION.md 24): a socially busy pastime (the game's
// SuperActive social mode: relaxing socially at a gather spot, a game of billiards or horseshoes, a dance, a party's
// standing around), or a meal at a table, which is the table's own company.
public enum Gathering
{
    None,
    Social,
    Table,
}

// One colonist as the group scan reads it: its cell, how it is gathered and, at a meal, the table's id. Only colonists
// free to talk are offered (awake, able to talk, not drafted, downed or in a mental state, in no conversation).
public sealed record GroupMember(int Pawn, int X, int Z, Gathering Gathering, int? Table = null)
{
    public int DistanceSquared(GroupMember other)
    {
        ArgumentNullException.ThrowIfNull(other);
        var (dx, dz) = (X - other.X, Z - other.Z);
        return (dx * dx) + (dz * dz);
    }
}

// The group rules (CONVERSATION.md 24): who joins whom, how many, how long their talk runs, and how often a map has
// one. Vanilla's interactions are pairs within SocialInteractionUtility.MaxInteractRange and in sight; a group is an
// initiator and the gathered colonists that close to it and in its sight, the closest first.
public static class GroupRules
{
    public const int MinSpeakers = 3;
    public const int MaxSpeakers = 5;
    // vanilla's interaction range, in cells
    public const int Radius = 6;
    // the scan runs this often in real time, on the map in view
    public const double ScanSeconds = 5;
    // after a group the scheduler declined, the map waits this long in real time before the next offer
    public const double RetrySeconds = 30;
    // one group talk a map in four in-game hours
    public const long MapIntervalTicks = 10_000;
    // the same few gathered talk again after a day
    public const long GroupThrottleTicks = 60_000;

    // Characters in all: a chitchat's 300 and 60 more a speaker past two (360, 420, 480), so each voice has room for
    // about a line and the talk stays a chat (CONVERSATION.md 18's steps of 60).
    public static int Budget(int speakers) => 300 + (60 * (Math.Clamp(speakers, MinSpeakers, MaxSpeakers) - 2));

    // The origins on a group's cards, in characters in all (CONVERSATION.md 24 and 25.3). Each card carries the whole
    // origin its speaker would tell the least close of everyone present, up to ProfileLimits.MaxOrigin (750, about
    // 215 tokens); five of those would add about 1,000 tokens to a request that measured about 1,000 on the local 4B
    // with one sentence each. Sharing 2,400 characters keeps three at the full 750 and holds four to 600 and five to
    // 480 (about 140 tokens each): a five's request then comes to about 1,600 tokens in English, perhaps twice that in
    // a script the local tokenizer splits finely, and with the reply's 658 stays well inside the local 8,192.
    // PawnCard.OriginTold drops private, then close, then the last sentences to fit.
    public const int GroupOriginChars = 2400;

    public static int OriginChars(int speakers) => Math.Min(ProfileLimits.MaxOrigin, GroupOriginChars / Math.Clamp(speakers, MinSpeakers, MaxSpeakers));

    // Whether two gathered colonists are in each other's company: two at a pastime, one at a pastime beside one at a
    // meal, or two at the same table; two meals at different tables are not one company.
    public static bool Together(GroupMember a, GroupMember b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        if (a.Gathering == Gathering.None || b.Gathering == Gathering.None) return false;
        if (a.Gathering == Gathering.Table && b.Gathering == Gathering.Table) return a.Table is { } table && table == b.Table;
        return true;
    }

    // The group to voice, initiator first and the others closest first, or null when no colonist has two or more
    // gathered others within Radius and in sight. Every gathered colonist is tried as the initiator; the largest group
    // wins (up to MaxSpeakers), and among equals the order seed gives, so who opens varies from scan to scan. A group
    // `allowed` refuses (held by its throttle) is passed over. `sight` is asked only for pairs already in range.
    public static IReadOnlyList<int>? Pick(IReadOnlyList<GroupMember> members, Func<GroupMember, GroupMember, bool> sight, int seed, Func<IReadOnlyList<int>, bool>? allowed = null)
    {
        ArgumentNullException.ThrowIfNull(members);
        ArgumentNullException.ThrowIfNull(sight);
        IReadOnlyList<int>? best = null;
        var bestOrder = 0;
        foreach (var initiator in members.Where(m => m.Gathering != Gathering.None))
        {
            var group = Around(initiator, members, sight);
            if (group.Count < MinSpeakers || (best is not null && group.Count < best.Count)) continue;
            var order = StableHash.Fnv1a32(string.Create(CultureInfo.InvariantCulture, $"{seed}|{initiator.Pawn}"));
            if (best is not null && group.Count == best.Count && order >= bestOrder) continue;
            if (allowed is not null && !allowed(group)) continue;
            best = group;
            bestOrder = order;
        }
        return best;
    }

    // The initiator and up to MaxSpeakers - 1 gathered others in its company, in range and in sight, closest first
    // (the lower id first among equals).
    public static IReadOnlyList<int> Around(GroupMember initiator, IReadOnlyList<GroupMember> members, Func<GroupMember, GroupMember, bool> sight)
    {
        ArgumentNullException.ThrowIfNull(initiator);
        ArgumentNullException.ThrowIfNull(members);
        ArgumentNullException.ThrowIfNull(sight);
        var near = members
            .Where(m => m.Pawn != initiator.Pawn && Together(initiator, m) && initiator.DistanceSquared(m) <= Radius * Radius)
            .OrderBy(initiator.DistanceSquared)
            .ThenBy(m => m.Pawn)
            .Where(m => sight(initiator, m))
            .Take(MaxSpeakers - 1)
            .Select(m => m.Pawn);
        return [initiator.Pawn, .. near];
    }
}

// When the group scan runs and which maps may offer a group (CONVERSATION.md 24): every ScanSeconds of real time; a map
// that offered one waits MapIntervalTicks of game time, and one whose offer the scheduler declined RetrySeconds of real
// time, so a busy bucket is not asked again every scan. Game thread only; Reset starts a new session over.
public sealed class GroupPacer
{
    private readonly Dictionary<int, long> nextTick = [];
    private readonly Dictionary<int, double> retryAt = [];
    private double nextScan = double.NegativeInfinity;

    // Whether a scan is due now; a due scan sets the next.
    public bool ScanDue(double now)
    {
        if (now < nextScan) return false;
        nextScan = now + GroupRules.ScanSeconds;
        return true;
    }

    public bool MapReady(int map, double now, long tick) =>
        !(nextTick.TryGetValue(map, out var until) && tick < until) && !(retryAt.TryGetValue(map, out var at) && now < at);

    // A group was admitted or queued on the map.
    public void Offered(int map, long tick)
    {
        nextTick[map] = tick + GroupRules.MapIntervalTicks;
        _ = retryAt.Remove(map);
    }

    public void Declined(int map, double now) => retryAt[map] = now + GroupRules.RetrySeconds;

    public void Reset()
    {
        nextTick.Clear();
        retryAt.Clear();
        nextScan = double.NegativeInfinity;
    }
}
