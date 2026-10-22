using System.Globalization;
using System.Runtime.InteropServices;
using AICore.Ledger;

namespace AICore.Conversations;

// One pawn who perceived an event, as the remark's speaker pick reads it: whether it saw (else only heard) it, whether it
// is free to say something now (able to speak, in no conversation, not breaking, not held by its own throttle), how
// close it is to the ones the event happened to (TopicWeights.Closeness, the closest of them) and where it stands.
[StructLayout(LayoutKind.Auto)]
public readonly record struct RemarkPerceiver(int Pawn, bool Saw, bool Free, double Closeness, int X, int Z);

// Event remarks (CONVERSATION.md 26): when an event the colony perceived happens, one of those who saw or heard it says
// something about it, or two standing together trade a few words. Which events, by default rules and the overrides a
// def declares (RWAIEventExtension.remark) or a deny list names, never by a list of kinds; who speaks; and the pacing.
public static class RemarkRules
{
    // Severity from which an event is worth a remark: a colonist downed (6), a death (4 and up), a raid, a break, an
    // insult; below it everyday texture (a chitchat, a minor message, a critical alert re-announcing itself at 3).
    public const int SeverityFloor = 4;
    // a second witness within this many cells of the first makes it a short exchange (vanilla's interaction range)
    public const int PairRadius = 6;
    public const int MonologueBudget = 160;
    public const int PairBudget = 240;
    public const int PairMaxLines = 4;
    // the same pawn remarks at most once in this many ticks (an in-game hour)
    public const long PawnThrottleTicks = 2_500;
    // one remark a map for each bucket in this many ticks: a raid's deaths and downs are one bucket
    public const long BucketThrottleTicks = 2_500;
    // any two remarks on one map at least this far apart
    public const long MapIntervalTicks = 1_250;
    // while a hostile threat is active on the map, one remark in this many ticks; the rest wait for it to end
    public const long CombatIntervalTicks = 2_500;
    // a remark held through a threat is let go after it ends only when its event is this recent (about six hours)
    public const long HeldTicks = 15_000;

    // Why the event is not remarked on, or null when it is one to voice. `declared` is the def's own say
    // (RWAIEventExtension.remark: false never, true even below the floor), `denied` the deny list's.
    public static string? Skip(EventKind kind, int severity, bool? declared, bool denied, bool hasPlace, bool perceived)
    {
        if (kind == EventKind.Conversation) return "a conversation";
        if (kind is EventKind.Note or EventKind.ArtDescribed) return "nothing that happened in place";
        if (declared == false) return "silenced by its def";
        if (denied) return "on the deny list";
        if (severity < SeverityFloor && declared != true) return "below the floor";
        if (!hasPlace) return "no place";
        return perceived ? null : "no witness";
    }

    // The pacing bucket of a kind: harm to a pawn (a death, a downing: a raid's many count as one), a break, news (an
    // incident, a letter, a message), a tale, an interaction.
    public static string Bucket(EventKind kind) => kind switch
    {
        EventKind.Death or EventKind.Downed => "harm",
        EventKind.MentalState => "break",
        EventKind.Incident or EventKind.Letter or EventKind.Message => "news",
        EventKind.Tale => "tale",
        EventKind.Interaction => "words",
        _ => "other",
    };

    // Who speaks: among the free perceivers, one who saw it before one who only heard it, then the closest to those it
    // happened to, then the nearest to the place (the lower id among equals). A second free perceiver within PairRadius
    // of the first, picked by the same order but nearest the first, makes it a pair; never one remark per witness.
    // Empty when no one is free.
    public static IReadOnlyList<int> Speakers(IReadOnlyList<RemarkPerceiver> perceivers, int x, int z)
    {
        ArgumentNullException.ThrowIfNull(perceivers);
        var free = perceivers.Where(p => p.Free).DistinctBy(p => p.Pawn).ToList();
        if (free.Count == 0) return [];
        var first = free
            .OrderByDescending(p => p.Saw)
            .ThenByDescending(p => p.Closeness)
            .ThenBy(p => Distance(p, x, z))
            .ThenBy(p => p.Pawn)
            .First();
        var second = free
            .Where(p => p.Pawn != first.Pawn && Distance(p, first.X, first.Z) <= PairRadius * PairRadius)
            .OrderByDescending(p => p.Saw)
            .ThenByDescending(p => p.Closeness)
            .ThenBy(p => Distance(p, first.X, first.Z))
            .ThenBy(p => p.Pawn)
            .Select(p => (int?)p.Pawn)
            .FirstOrDefault();
        return second is { } other ? [first.Pawn, other] : [first.Pawn];
    }

    private static int Distance(RemarkPerceiver p, int x, int z) => ((p.X - x) * (p.X - x)) + ((p.Z - z) * (p.Z - z));
}

// When remarks may go (RemarkRules' windows): per pawn, per map and bucket, per map, and while a threat is active one a
// map per CombatIntervalTicks. Game thread only; Reset starts a new session over.
public sealed class RemarkPacer
{
    private readonly Dictionary<int, long> pawns = [];
    private readonly Dictionary<(int Map, string Bucket), long> buckets = [];
    private readonly Dictionary<int, long> maps = [];
    private readonly Dictionary<int, long> combat = [];

    public bool PawnReady(int pawn, long tick) => !Within(pawns, pawn, tick, RemarkRules.PawnThrottleTicks);

    // Why the map does not take a remark of this bucket now, or null.
    public string? MapHeld(int map, string bucket, long tick)
    {
        if (Within(maps, map, tick, RemarkRules.MapIntervalTicks)) return "another remark on the map just now";
        return buckets.TryGetValue((map, bucket), out var at) && tick - at < RemarkRules.BucketThrottleTicks ? $"a {bucket} remark on the map just now" : null;
    }

    // Whether a remark may go during a threat on the map now (one per CombatIntervalTicks).
    public bool CombatReady(int map, long tick) => !Within(combat, map, tick, RemarkRules.CombatIntervalTicks);

    // A remark was admitted or queued.
    public void Offered(int map, string bucket, IEnumerable<int> speakers, long tick, bool duringThreat)
    {
        ArgumentNullException.ThrowIfNull(speakers);
        maps[map] = tick;
        buckets[(map, bucket)] = tick;
        if (duringThreat) combat[map] = tick;
        foreach (var pawn in speakers) pawns[pawn] = tick;
    }

    public void Reset()
    {
        pawns.Clear();
        buckets.Clear();
        maps.Clear();
        combat.Clear();
    }

    private static bool Within<TKey>(Dictionary<TKey, long> marks, TKey key, long tick, long window)
        where TKey : notnull => marks.TryGetValue(key, out var at) && tick - at < window;
}

// The remark each map holds while a threat is active: the strongest event (the newer among equals), let go once the
// threat ends if it is still recent (RemarkRules.HeldTicks). Game thread only.
public sealed class RemarkHolds<T>
    where T : class
{
    private readonly Dictionary<int, (T Item, int Severity, long Tick)> held = [];

    public int Count => held.Count;

    public IEnumerable<int> Maps => held.Keys;

    // Keeps the item for the map unless a stronger one waits; returns what it replaced (dropped), if anything.
    public T? Hold(int map, T item, int severity, long tick)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (held.TryGetValue(map, out var current) && current.Severity > severity) return item;
        held[map] = (item, severity, tick);
        return current.Item;
    }

    // The map's held item once its threat is over, if still recent; either way the map holds nothing after.
    public T? Release(int map, long tick, out bool stale)
    {
        stale = false;
        if (!held.Remove(map, out var current)) return null;
        if (tick - current.Tick <= RemarkRules.HeldTicks) return current.Item;
        stale = true;
        return null;
    }

    public void Clear() => held.Clear();
}

// The session's remark counts for the dev readout: events seen, with a place, with someone who saw or heard them,
// offered to the scheduler, spoken (played over the pawns), dropped after the offer (declined, expired, failed, late),
// and every reason one was not offered.
public sealed class RemarkCounts
{
    private readonly Dictionary<string, int> skips = new(StringComparer.Ordinal);

    public int Seen { get; private set; }

    public int WithPlace { get; private set; }

    public int WithWitnesses { get; private set; }

    public int Offered { get; private set; }

    public int Spoken { get; private set; }

    public int Dropped { get; private set; }

    public IReadOnlyDictionary<string, int> Skips => skips;

    public void Saw(bool place, bool witnesses)
    {
        Seen++;
        if (place) WithPlace++;
        if (place && witnesses) WithWitnesses++;
    }

    public void Skipped(string reason)
    {
        ArgumentNullException.ThrowIfNull(reason);
        skips[reason] = skips.TryGetValue(reason, out var count) ? count + 1 : 1;
    }

    public void Offer() => Offered++;

    public void Spoke() => Spoken++;

    public void Drop(string reason)
    {
        Dropped++;
        Skipped(reason);
    }

    public void Reset()
    {
        Seen = WithPlace = WithWitnesses = Offered = Spoken = Dropped = 0;
        skips.Clear();
    }

    public string Render() => string.Create(CultureInfo.InvariantCulture,
        $"{Seen} events seen, {WithPlace} with a place, {WithWitnesses} with witnesses; {Offered} offered, {Spoken} spoken, {Dropped} dropped")
        + (skips.Count == 0 ? "" : "; " + string.Join(", ", skips.OrderByDescending(s => s.Value).ThenBy(s => s.Key, StringComparer.Ordinal).Select(s => string.Create(CultureInfo.InvariantCulture, $"{s.Key} {s.Value}"))));
}

// The literal parts of a keyed text between its placeholders ("{0} is fully healed." gives " is fully healed."), for
// telling a message the game built from that key: it matches a text holding every part, in order, ignoring case (the
// game capitalizes a message's first letter). Parts shorter than MinPart are left out (a lone "." matches anything),
// and a key with no part left matches nothing.
public sealed class KeyedPattern
{
    public const int MinPart = 3;

    private readonly IReadOnlyList<string> parts;

    private KeyedPattern(IReadOnlyList<string> parts) => this.parts = parts;

    public IReadOnlyList<string> Parts => parts;

    public static KeyedPattern Of(string template)
    {
        ArgumentNullException.ThrowIfNull(template);
        var found = new List<string>();
        var start = 0;
        while (start < template.Length)
        {
            var open = template.IndexOf('{', start);
            var end = open < 0 ? template.Length : open;
            var part = template[start..end].Trim();
            if (part.Length >= MinPart) found.Add(part);
            if (open < 0) break;
            var close = template.IndexOf('}', open);
            start = close < 0 ? template.Length : close + 1;
        }
        return new KeyedPattern(found);
    }

    public bool Matches(string? text)
    {
        if (parts.Count == 0 || string.IsNullOrEmpty(text)) return false;
        var at = 0;
        foreach (var part in parts)
        {
            var found = text.IndexOf(part, at, StringComparison.OrdinalIgnoreCase);
            if (found < 0) return false;
            at = found + part.Length;
        }
        return true;
    }
}

// What a remark's seed says of a long text (a letter's body): its first sentence, cut at a word before MaxChars.
public static class RemarkText
{
    public const int MaxChars = 200;

    public static string Opening(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var sentences = TopicText.Sentences(text);
        var first = sentences.Count > 0 ? sentences[0] : "";
        if (first.Length <= MaxChars) return first;
        var cut = first.LastIndexOf(' ', MaxChars);
        return (cut > MaxChars / 2 ? first[..cut] : first[..MaxChars]).TrimEnd() + "...";
    }
}
