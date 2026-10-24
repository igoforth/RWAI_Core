using System.Globalization;
using System.Runtime.InteropServices;
using AICore.Ledger;

namespace AICore.Conversations;

// What keeps a perceiver from remarking now, checked in this order: not the colony's, unable to speak (asleep, out
// cold, mute), in a mental break, a remark of its own queued or in flight, speaking in a conversation that matters (one
// written, or one queued; Talk is its def). A talk that yields (TriggerSpec.Yields) keeps no one: the remark cuts it
// short. There is no per-pawn remark throttle: the event-level pacing (RemarkPacer) and the scheduler's bucket and daily
// cap hold remarks back.
public enum WitnessHold
{
    Free,
    NotColony,
    CannotSpeak,
    InBreak,
    InRemark,
    InTalk,
    QueuedTalk,
}

// What the pacing does with an event's remark (RemarkRules.Pacing): offer it now, drop it as throttled, or hold it
// through the threat.
public enum RemarkPacing
{
    Go,
    Throttled,
    Hold,
}

// One pawn who perceived an event, as the remark's speaker pick reads it: whether it saw (else only heard) it, what
// keeps it from saying something now (Hold; Talk is the def of the conversation it is in), how close it is to the ones
// the event happened to (TopicWeights.Closeness, the closest of them) and where it stands.
[StructLayout(LayoutKind.Auto)]
public readonly record struct RemarkPerceiver(int Pawn, bool Saw, WitnessHold Hold, double Closeness, int X, int Z, string? Talk = null)
{
    public bool Free => Hold == WitnessHold.Free;
}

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
    // one remark a map for each bucket in this many ticks: a raid's deaths and downs are one bucket
    public const long BucketThrottleTicks = 2_500;
    // any two remarks on one map at least this far apart
    public const long MapIntervalTicks = 1_250;
    // while a hostile threat is active on the map, one remark in this many ticks; the rest wait for it to end
    public const long CombatIntervalTicks = 2_500;
    // a remark held through a threat is let go after it ends only when its event is this recent (about six hours)
    public const long HeldTicks = 15_000;
    // an event at this severity or more, or any death, skips the map's pacing (still one remark for it, and a threat's
    // allowance and hold still apply): a colonist downed (6) waits its turn, a death does not
    public const int SevereSeverity = 8;
    // when every witness is in a conversation that matters, the remark tries again this often (real seconds) for as long
    // as a queued conversation waits (ConversationScheduler's expiry), then drops
    public const double RetrySeconds = 1;
    public const double WaitSeconds = ConversationScheduler.QueueExpirySeconds;
    public const long WaitTicks = ConversationScheduler.QueueExpiryTicks;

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

    // A thought about another pawn (a lover lost, kin taken) at this mood or worse gives its thinker a line of its own
    // (CONVERSATION.md 26.10), unless the thinker already spoke of that pawn within FeltWindowTicks (it witnessed the
    // death or the carry-off and remarked on it).
    public const int FeltMood = -10;
    public const long FeltWindowTicks = 2_500;
    // a thought's line is considered this many ticks after it, so the remark of those who saw what caused it goes first
    public const int FeltDelayTicks = 60;

    // Why a thought gives its thinker no line, or null: it is about no one else, its def says never (or always, below the
    // mood), the deny list names it, it is milder than FeltMood, or it has no place (the thinker is not on a map).
    public static string? FeltSkip(int mood, bool aboutOther, bool? declared, bool denied, bool hasPlace)
    {
        if (!aboutOther) return "a thought about no one else";
        if (declared == false) return "silenced by its def";
        if (denied) return "on the deny list";
        if (mood > FeltMood && declared != true) return "a mild feeling";
        return hasPlace ? null : "no place";
    }

    // A death, or an event at SevereSeverity or more: not held back by the map's pacing.
    public static bool Severe(EventKind kind, int severity) => kind == EventKind.Death || severity >= SevereSeverity;

    // How an event's remark is paced: outside a threat the map's interval and bucket windows (MapHeld) hold it back
    // unless it is severe; while a threat is active on the map those windows do not apply, the only pacing is the combat
    // interval (combatReady), and what that holds back becomes the map's hold candidate (RemarkHolds: the strongest kept,
    // let go when the threat ends). A forced remark is never paced.
    public static RemarkPacing Pacing(bool threat, bool severe, bool forced, string? mapHeld, bool combatReady)
    {
        if (forced) return RemarkPacing.Go;
        if (threat) return combatReady ? RemarkPacing.Go : RemarkPacing.Hold;
        return severe || mapHeld is null ? RemarkPacing.Go : RemarkPacing.Throttled;
    }

    // The feed's words for what keeps a witness from speaking.
    public static string Word(WitnessHold hold, string? talk = null) => hold switch
    {
        WitnessHold.NotColony => "not the colony's",
        WitnessHold.CannotSpeak => "not able to speak",
        WitnessHold.InBreak => "in a break",
        WitnessHold.InTalk => talk is null ? "in a conversation" : $"in a conversation of kind {talk}",
        WitnessHold.QueuedTalk => talk is null ? "speaking in a queued talk" : $"speaking in a queued talk of kind {talk}",
        WitnessHold.InRemark => "a remark of theirs is in flight",
        _ => "free",
    };

    // Whether a remark nobody is free for may wait: some witness is only kept by a conversation, which ends soon.
    public static bool Waits(IReadOnlyList<RemarkPerceiver> perceivers)
    {
        ArgumentNullException.ThrowIfNull(perceivers);
        return perceivers.Any(p => p.Hold is WitnessHold.InTalk or WitnessHold.QueuedTalk);
    }

    // Whether a waiting remark has waited long enough: real seconds and game ticks since its first try.
    public static bool WaitOver(double seconds, long ticks) => seconds >= WaitSeconds || ticks >= WaitTicks;

    // The pacing bucket of a kind: harm to a pawn (a death, a downing, a carry-off: a raid's many count as one), a break, news (an
    // incident, a letter, a message), a tale, an interaction.
    public static string Bucket(EventKind kind) => kind switch
    {
        EventKind.Death or EventKind.Downed or EventKind.CarriedOff => "harm",
        EventKind.MentalState => "break",
        EventKind.Incident or EventKind.Letter or EventKind.Message => "news",
        EventKind.Tale => "tale",
        EventKind.Thought => "feeling",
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

// When remarks may go (RemarkRules' windows): per map and bucket, per map, and while a threat is active one a map per
// CombatIntervalTicks. Game thread only; Reset starts a new session over.
public sealed class RemarkPacer
{
    private readonly Dictionary<(int Map, string Bucket), long> buckets = [];
    private readonly Dictionary<int, long> maps = [];
    private readonly Dictionary<int, long> combat = [];

    // Why the map does not take a remark of this bucket now, or null.
    public string? MapHeld(int map, string bucket, long tick)
    {
        if (Within(maps, map, tick, RemarkRules.MapIntervalTicks)) return "another remark on the map just now";
        return buckets.TryGetValue((map, bucket), out var at) && tick - at < RemarkRules.BucketThrottleTicks ? $"a {bucket} remark on the map just now" : null;
    }

    // Whether a remark may go during a threat on the map now (one per CombatIntervalTicks).
    public bool CombatReady(int map, long tick) => !Within(combat, map, tick, RemarkRules.CombatIntervalTicks);

    // A remark was admitted or queued.
    public void Offered(int map, string bucket, long tick, bool duringThreat)
    {
        maps[map] = tick;
        buckets[(map, bucket)] = tick;
        if (duringThreat) combat[map] = tick;
    }

    public void Reset()
    {
        buckets.Clear();
        maps.Clear();
        combat.Clear();
    }

    private static bool Within<TKey>(Dictionary<TKey, long> marks, TKey key, long tick, long window)
        where TKey : notnull => marks.TryGetValue(key, out var at) && tick - at < window;
}

// Who spoke in a remark about whom, and when (a remark's speakers and the pawns its event happened to), so a thought
// about the same pawn soon after gives no second line (RemarkRules.FeltWindowTicks). Game thread only.
public sealed class RemarkAbouts
{
    private readonly Dictionary<(int Speaker, int About), long> spoke = [];

    public void Spoke(IEnumerable<int> speakers, IEnumerable<int> about, long tick)
    {
        ArgumentNullException.ThrowIfNull(speakers);
        ArgumentNullException.ThrowIfNull(about);
        var abouts = about.ToList();
        foreach (var speaker in speakers)
        {
            foreach (var other in abouts) spoke[(speaker, other)] = tick;
        }
        if (spoke.Count > 1024)
        {
            foreach (var key in spoke.Where(s => tick - s.Value >= RemarkRules.FeltWindowTicks).Select(s => s.Key).ToList()) _ = spoke.Remove(key);
        }
    }

    public bool Recent(int speaker, int about, long tick) =>
        spoke.TryGetValue((speaker, about), out var at) && tick >= at && tick - at < RemarkRules.FeltWindowTicks;

    public void Clear() => spoke.Clear();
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
    public const string NoneFree = "no witness is free to speak";

    private readonly Dictionary<string, int> skips = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> unfree = new(StringComparer.Ordinal);

    public int Seen { get; private set; }

    public int WithPlace { get; private set; }

    public int WithWitnesses { get; private set; }

    public int Offered { get; private set; }

    public int Spoken { get; private set; }

    public int Dropped { get; private set; }

    public IReadOnlyDictionary<string, int> Skips => skips;

    // Why each witness of a remark nobody was free for was kept (RemarkRules.Word), counted per witness.
    public IReadOnlyDictionary<string, int> Unfree => unfree;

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

    // A remark not offered because no witness was free: one skip, and each witness's reason in the breakdown.
    public void NoneWasFree(IEnumerable<RemarkPerceiver> perceivers)
    {
        ArgumentNullException.ThrowIfNull(perceivers);
        Skipped(NoneFree);
        foreach (var p in perceivers.Where(p => !p.Free))
        {
            var word = RemarkRules.Word(p.Hold, p.Talk);
            unfree[word] = unfree.TryGetValue(word, out var count) ? count + 1 : 1;
        }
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
        unfree.Clear();
    }

    public string Render() => string.Create(CultureInfo.InvariantCulture,
        $"{Seen} events seen, {WithPlace} with a place, {WithWitnesses} with witnesses; {Offered} offered, {Spoken} spoken, {Dropped} dropped")
        + (skips.Count == 0 ? "" : "; " + string.Join(", ", Ordered(skips).Select(s => string.Equals(s.Key, NoneFree, StringComparison.Ordinal) && unfree.Count > 0
            ? string.Create(CultureInfo.InvariantCulture, $"{s.Key} {s.Value} (witnesses: {string.Join(", ", Ordered(unfree).Select(u => string.Create(CultureInfo.InvariantCulture, $"{u.Key} {u.Value}")))})")
            : string.Create(CultureInfo.InvariantCulture, $"{s.Key} {s.Value}"))));

    private static IEnumerable<KeyValuePair<string, int>> Ordered(Dictionary<string, int> counts) =>
        counts.OrderByDescending(s => s.Value).ThenBy(s => s.Key, StringComparer.Ordinal);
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

// Who a pawn is to the colony, as a remark's prompt states it of the one its event is about and of the one who did it
// (CONVERSATION.md 26.11): the model reads a raider's death as an enemy's, and the colony's dog as the colony's.
public enum PawnSide
{
    Colonist,
    ColonyAnimal,
    Prisoner,
    Slave,
    Guest,
    Enemy,
    HostileAnimal,
    Visitor,
    Stranger,
    WildAnimal,
}

// The keyed frame for a side, its English default and whether it names the faction ({0}) or the pawn's kind ({1}). A
// side with a faction the game names reads "an enemy of the colony, of the Filth Slickers"; without one, the plain frame.
public static class SideWords
{
    public static (string Key, string English) Frame(PawnSide side, bool faction) => side switch
    {
        PawnSide.Colonist => ("RWAI_ConvSideColonist", "one of the colony"),
        PawnSide.ColonyAnimal => ("RWAI_ConvSideColonyAnimal", "the colony's {1}"),
        PawnSide.Prisoner => ("RWAI_ConvSidePrisoner", "a prisoner of the colony"),
        PawnSide.Slave => ("RWAI_ConvSideSlave", "a slave of the colony"),
        PawnSide.Guest => ("RWAI_ConvSideGuest", "a guest of the colony"),
        PawnSide.Enemy when faction => ("RWAI_ConvSideEnemyOf", "an enemy of the colony, of {0}"),
        PawnSide.Enemy => ("RWAI_ConvSideEnemy", "an enemy of the colony"),
        PawnSide.HostileAnimal => ("RWAI_ConvSideHostileAnimal", "{1}, hostile to the colony"),
        PawnSide.Visitor when faction => ("RWAI_ConvSideVisitorOf", "a visitor, of {0}"),
        PawnSide.Visitor => ("RWAI_ConvSideVisitor", "a visitor"),
        PawnSide.Stranger => ("RWAI_ConvSideStranger", "a stranger to the colony"),
        _ => ("RWAI_ConvSideWildAnimal", "{1}, a wild animal"),
    };

    // The side of a pawn from what the game says of it: animal or not, the colony's (and as what), hostile to it, of a
    // faction. A humanlike of a faction that is not hostile is a visitor; one of none a stranger.
    public static PawnSide Of(bool animal, bool colonys, bool prisoner, bool slave, bool guest, bool hostile, bool faction)
    {
        if (prisoner) return PawnSide.Prisoner;
        if (slave) return PawnSide.Slave;
        if (guest) return PawnSide.Guest;
        if (colonys) return animal ? PawnSide.ColonyAnimal : PawnSide.Colonist;
        if (hostile) return animal ? PawnSide.HostileAnimal : PawnSide.Enemy;
        if (animal) return PawnSide.WildAnimal;
        return faction ? PawnSide.Visitor : PawnSide.Stranger;
    }
}

// One harm the feed wrote: who did it (Doer), to whom (Victim, its name as recorded, whether it is the colony's), what
// (a death, a downing, a carry-off) and when.
public sealed record Deed(EventKind Kind, int Doer, int Victim, string VictimName, bool VictimColonys, long Tick);

// What pawns did to the colony's people lately (CONVERSATION.md 26.11), from the feed's deaths, downings and carry-offs
// with a doer: a remark about a pawn states what it did to the speakers or the colony's own within DeedWindowTicks,
// newest first, MaxDeeds at most. Live only, never saved; game thread only.
public sealed class RecentDeeds
{
    // three in-game hours: the fight a remark falls in, not the season
    public const long DeedWindowTicks = 7_500;
    public const int MaxDeeds = 3;
    private readonly List<Deed> deeds = [];

    public int Count => deeds.Count;

    public void Add(Deed deed)
    {
        ArgumentNullException.ThrowIfNull(deed);
        if (deed.Doer == deed.Victim) return;
        _ = deeds.RemoveAll(d => deed.Tick - d.Tick > DeedWindowTicks || (d.Kind == deed.Kind && d.Doer == deed.Doer && d.Victim == deed.Victim));
        deeds.Add(deed);
    }

    // What `doer` did inside the window to one of `speakers` or to one of the colony's.
    public IReadOnlyList<Deed> By(int doer, IReadOnlyCollection<int> speakers, long tick)
    {
        ArgumentNullException.ThrowIfNull(speakers);
        return
        [
            .. deeds
                .Where(d => d.Doer == doer && (d.VictimColonys || speakers.Contains(d.Victim)) && d.Tick <= tick && tick - d.Tick <= DeedWindowTicks)
                .OrderByDescending(d => d.Tick)
                .Take(MaxDeeds),
        ];
    }

    public void Clear() => deeds.Clear();
}
