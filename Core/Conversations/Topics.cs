using System.Globalization;
using AICore.Ledger;
using AICore.Profiles;

namespace AICore.Conversations;

// What a speaker might bring up in a conversation (CONVERSATION.md 16 and 19): the pool of everything it could raise,
// weighed for this listener and this kind of talk, and a seeded draw from it. The card keeps only how the pawn speaks
// (PawnCard.Voice); what it brings up changes from talk to talk, and what it already told this listener weighs less.
// Pure: the mod reads the game and the ledger into the inputs, and renders the labels through TopicPhrases.

// The kinds of things a speaker brings up: its scored memories, the saga entries, the persona's wants, fears, habit
// and secret, what stands out about it right now (how it feels, what it wears or carries, what it is doing, something
// nearby, something it saw that the other did not), a fact it holds of the listener (pair knowledge), and what cannot
// wait (UrgentTopics: someone it cares for down and bleeding nearby, a death on the map just now, enemies about). The
// origin is on the voice card (PawnCard.Voice), not drawn.
public enum TopicKind
{
    Memory,
    Saga,
    Want,
    Fear,
    Habit,
    Secret,
    Feeling,
    Gear,
    Job,
    Nearby,
    Saw,
    Fact,
    Urgent,
}

// The wire and payload words of the kinds.
public static class TopicWords
{
    public static string Of(TopicKind kind) => kind switch
    {
        TopicKind.Memory => "memory",
        TopicKind.Saga => "saga",
        TopicKind.Want => "want",
        TopicKind.Fear => "fear",
        TopicKind.Habit => "habit",
        TopicKind.Secret => "secret",
        TopicKind.Feeling => "feeling",
        TopicKind.Gear => "gear",
        TopicKind.Job => "job",
        TopicKind.Nearby => "nearby",
        TopicKind.Fact => "fact",
        TopicKind.Urgent => "urgent",
        _ => "saw",
    };

    public static bool Situational(TopicKind kind) => kind is TopicKind.Feeling or TopicKind.Gear or TopicKind.Job or TopicKind.Nearby or TopicKind.Saw;
}

// One thing a speaker could bring up. Kind and Key name it for the told index (a memory's and a saw item's key is the
// event's seq, so a shared event is one item for both speakers); Base is its weight before this listener and this
// talk; Shared says the listener has it too (a shared recollection) rather than hearing it as news; Label and Text are
// what the prompt shows, rendered in the game's language. Decay and Score are a memory's, AgeDays its event's age.
public sealed record TopicItem(
    TopicKind Kind,
    string Key,
    double Base,
    MemoryOpenness Openness,
    bool Shared,
    string Label,
    string Text,
    MemoryDecay? Decay = null,
    int? Score = null,
    double AgeDays = 0)
{
    public string Id => TopicWords.Of(Kind) + ":" + Key;
}

// A scored event of the speaker's as the pool takes it: the event rendered as a line in the game's language, the
// speaker's score reason (null when it is in another language), the score, class and decayed weight
// (PawnMemory.Weight), its age, the game's "ago" for it, whether the listener took part in it, and whom the speaker
// would tell it (null: not judged; MemoryOpennessRules.Effective reads it by score).
public sealed record TopicMemory(long EventSeq, string Event, string? Reason, int Score, MemoryDecay Decay, double Weight, double AgeDays, string Ago, bool Shared,
    MemoryOpenness? Openness = null);

// The speaker's profile parts as the prompt may show them (rendered, in the game's language): the saga entries (with
// whether the listener figures in each one's event), and the persona's wants, fears, habit and, for a listener close
// enough to hear it, its secret.
public sealed record TopicProfile(IReadOnlyList<TopicSagaEntry> Saga, IReadOnlyList<PersonaPhrase> Wants, IReadOnlyList<PersonaPhrase> Fears, PersonaPhrase? Habit, string? Secret)
{
    public static TopicProfile Empty { get; } = new([], [], [], null, null);

    // The parts for a listener this close (TopicWeights.Closeness): the secret only from ProfileOpenness.PrivateFrom.
    public static TopicProfile For(IReadOnlyList<TopicSagaEntry> saga, Persona? persona, double closeness) => new(
        saga,
        persona?.Wants ?? [],
        persona?.Fears ?? [],
        persona?.Habit,
        persona is not null && ProfileOpenness.Tells(ProfileOpenness.Secret, closeness) ? persona.Secret : null);
}

// A saga entry is as open as the pawn judged its event (null: not judged, and a deed the colony sings counts as open).
public sealed record TopicSagaEntry(long Tick, string Text, bool Shared, MemoryOpenness? Openness = null);

// Something that stands out about the speaker now, already in words: Key keeps it the same thing from talk to talk
// (a def name, an event seq); Ago is the game's "ago" for a Saw item.
public sealed record TopicSituation(TopicKind Kind, string Key, string Text, string? Ago = null);

// How each kind is offered in the prompt, so the labels read in the game's language; the defaults are the English
// ones. Shared and ToTell frame how long ago ({0}).
public sealed record TopicPhrases
{
    public static TopicPhrases English { get; } = new();

    public string Shared { get; init; } = "shared, {0}";
    public string ToTell { get; init; } = "to tell, {0}";
    public string SharedPlain { get; init; } = "shared";
    public string ToTellPlain { get; init; } = "to tell";
    public string Want { get; init; } = "a want";
    public string Fear { get; init; } = "a fear";
    public string Habit { get; init; } = "a habit, done more than said";
    public string Secret { get; init; } = "something kept from all but the closest";
    public string Feeling { get; init; } = "how it feels right now";
    public string Gear { get; init; } = "worn or carried";
    public string Job { get; init; } = "busy with";
    public string Nearby { get; init; } = "something nearby";
    // something that cannot wait, happening around them now (UrgentTopics)
    public string Urgent { get; init; } = "happening now";
    // a fact the speaker holds of the listener (pair knowledge); {0} is the listener
    public string KnownOf { get; init; } = "known of {0}";
    public string ClauseSeparator { get; init; } = "; ";
}

// The pool for one speaker and listener (16.3): every memory, the saga entries, each want and fear, the habit, the
// secret when the listener may hear it, and the situational items; the origin is on the voice card. Bases: a memory
// its decayed score over 10, the profile parts fixed priors chosen so a fresh score of 6 and a saga entry weigh alike,
// the situation 0.35 (19). A phrase is as open as the persona job judged it, else as its kind (ProfileOpenness). The
// first want's and fear's told-index keys are "want" and "fear", the later ones "want.1", "fear.2". What cannot wait
// (TopicKind.Urgent) weighs UrgentBase, many times anything else, so with its fit (TopicWeights.UrgentFit) it is
// usually drawn when present while the told cut still lets it give way once said. Each text is held to MaxItemChars as
// SituationText.Measure counts it.
public static class TopicPool
{
    public const int MaxItemChars = 220;
    public const int MemoryLimit = 24;
    public const double SagaBase = 0.6;
    public const double WantBase = 0.5;
    public const double FearBase = 0.4;
    public const double SecretBase = 0.8;
    public const double HabitBase = 0.15;
    public const double SituationBase = 0.35;
    public const double UrgentBase = 20;

    public static IReadOnlyList<TopicItem> Build(IEnumerable<TopicMemory> memories, TopicProfile profile, IEnumerable<TopicSituation> situation, TopicPhrases? phrases = null)
    {
        ArgumentNullException.ThrowIfNull(memories);
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(situation);
        var p = phrases ?? TopicPhrases.English;
        var items = new List<TopicItem>();
        foreach (var m in memories.Take(MemoryLimit))
        {
            if (string.IsNullOrWhiteSpace(m.Event) || m.Score <= 0) continue;
            var text = string.IsNullOrWhiteSpace(m.Reason) ? m.Event.Trim() : m.Event.Trim().TrimEnd('.', '。') + p.ClauseSeparator + m.Reason.Trim();
            var openness = MemoryOpennessRules.Effective(m.Openness, m.Score);
            items.Add(Item(TopicKind.Memory, Key(m.EventSeq), m.Weight / SalienceRow.MaxScore, openness, m.Shared,
                TextFrame.Format(m.Shared ? p.Shared : p.ToTell, m.Ago), text, m.Decay, m.Score, m.AgeDays));
        }
        foreach (var entry in profile.Saga)
        {
            if (string.IsNullOrWhiteSpace(entry.Text)) continue;
            items.Add(Item(TopicKind.Saga, Key(entry.Tick), SagaBase, entry.Openness ?? MemoryOpenness.Open, entry.Shared, entry.Shared ? p.SharedPlain : p.ToTellPlain, entry.Text));
        }
        Phrases(items, TopicKind.Want, profile.Wants, WantBase, ProfileOpenness.Want, p.Want);
        Phrases(items, TopicKind.Fear, profile.Fears, FearBase, ProfileOpenness.Fear, p.Fear);
        if (profile.Habit is { } habit && !string.IsNullOrWhiteSpace(habit.Text))
            items.Add(Item(TopicKind.Habit, "habit", HabitBase, habit.Openness ?? ProfileOpenness.Habit, false, p.Habit, habit.Text));
        if (!string.IsNullOrWhiteSpace(profile.Secret)) items.Add(Item(TopicKind.Secret, "secret", SecretBase, ProfileOpenness.Secret, false, p.Secret, profile.Secret));
        foreach (var s in situation)
        {
            if (s.Kind == TopicKind.Urgent && !string.IsNullOrWhiteSpace(s.Text))
            {
                // a visible fact of the moment: anyone may hear it
                items.Add(Item(TopicKind.Urgent, s.Key, UrgentBase, MemoryOpenness.Open, false, p.Urgent, s.Text));
                continue;
            }
            if (!TopicWords.Situational(s.Kind) || string.IsNullOrWhiteSpace(s.Text)) continue;
            var label = s.Kind switch
            {
                TopicKind.Feeling => p.Feeling,
                TopicKind.Gear => p.Gear,
                TopicKind.Job => p.Job,
                TopicKind.Nearby => p.Nearby,
                _ => s.Ago is null ? p.ToTellPlain : TextFrame.Format(p.ToTell, s.Ago),
            };
            items.Add(Item(s.Kind, s.Key, SituationBase, MemoryOpenness.Open, false, label, s.Text));
        }
        return items;
    }

    private static void Phrases(List<TopicItem> items, TopicKind kind, IReadOnlyList<PersonaPhrase> phrases, double weight, MemoryOpenness byKind, string label)
    {
        for (var i = 0; i < phrases.Count && i < ProfileLimits.MaxPersonaItems; i++)
        {
            if (string.IsNullOrWhiteSpace(phrases[i].Text)) continue;
            items.Add(Item(kind, PhraseKey(kind, i), weight, phrases[i].Openness ?? byKind, false, label, phrases[i].Text));
        }
    }

    // A want's or fear's told-index key: the kind's word for the first, as before there were several, then word.index.
    public static string PhraseKey(TopicKind kind, int index) =>
        index == 0 ? TopicWords.Of(kind) : TopicWords.Of(kind) + "." + index.ToString(CultureInfo.InvariantCulture);

    private static TopicItem Item(TopicKind kind, string key, double weight, MemoryOpenness openness, bool shared, string label, string text,
        MemoryDecay? decay = null, int? score = null, double ageDays = 0) =>
        new(kind, key, weight, openness, shared, label.Trim(), TopicText.Fit(text.Trim(), MaxItemChars), decay, score, ageDays);

    public static string Key(long value) => value.ToString(CultureInfo.InvariantCulture);
}

// A tie between two pawns that brings them closer than opinion says: lovers, fiancés and spouses; parents, children
// and siblings; other kin.
public enum TopicTie
{
    None,
    Kin,
    CloseKin,
    Partner,
}

// The weight of an item for one listener and one kind of talk (16.4): base × willing × fit × told.
public static class TopicWeights
{
    public const double ToldScaleDays = 10;
    public const double ToldFactor = 3;
    public const double AnyoneCut = 0.7;
    public const double RecentDays = 3;
    // what cannot wait fits every kind of talk that draws, a romance's and a quarrel's too: people stop to speak of it
    public const double UrgentFit = 3;

    // How close a speaker is to an audience: to the least close of it, so nothing reaches anyone present that it would
    // not tell them (a group's card and draw, CONVERSATION.md 24 and 25.3); with no one else, a stranger's 0.
    public static double LeastClose(IEnumerable<double> closeness)
    {
        ArgumentNullException.ThrowIfNull(closeness);
        var least = double.PositiveInfinity;
        foreach (var c in closeness) least = Math.Min(least, c);
        return double.IsPositiveInfinity(least) ? 0 : least;
    }

    // Closeness 0 to 1: the stance's opinion band, raised by a tie.
    public static double Closeness(int opinion, TopicTie tie)
    {
        var band = opinion switch
        {
            <= -60 => 0.0,
            <= -20 => 0.05,
            <= -5 => 0.15,
            < 5 => 0.25,
            < 20 => 0.4,
            < 60 => 0.65,
            _ => 0.9,
        };
        return tie switch
        {
            TopicTie.Partner => 1.0,
            TopicTie.CloseKin => Math.Max(band, 0.9),
            TopicTie.Kin => Math.Max(band, 0.6),
            _ => band,
        };
    }

    public static double Willing(MemoryOpenness openness, double closeness) => openness switch
    {
        MemoryOpenness.Close => closeness * closeness,
        MemoryOpenness.Private => 0.1 * closeness,
        _ => 1.0,
    };

    // The trigger kind's taste (16.4's table, with 19's situational kinds): Chitchat favours what is recent, light and
    // at hand; DeepTalk what lasts and what the pawn wants and fears; KindWords what the two share; a Slight's or an
    // Insult's initiator only what it has on the listener (their shared events), its own things a fifth; a romance,
    // proposal or breakup what the pair shares and what lasts, never the moment's situational items; a recruit talk's
    // prisoner its past, wants and fears. A fight's aftermath and a break draw nothing (TopicSampler.Counts).
    // A few gathered talk as a chitchat does. What cannot wait fits all of them alike (UrgentFit).
    public static double Fit(string def, TopicItem item, bool initiator)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (item.Kind == TopicKind.Urgent) return UrgentFit;
        var situational = TopicWords.Situational(item.Kind);
        switch (def)
        {
            case "Chitchat" or "GroupChat":
                if (item.Kind == TopicKind.Memory)
                {
                    var fit = item.AgeDays < RecentDays ? 1.5 : 1.0;
                    fit *= item.Decay is MemoryDecay.Fleeting or MemoryDecay.Ordinary ? 1.5 : 0.3;
                    return item.Score >= 7 ? fit * 0.3 : fit;
                }
                return item.Kind switch
                {
                    TopicKind.Habit => 1.5,
                    TopicKind.Fear or TopicKind.Secret => 0.3,
                    _ when situational => 1.5,
                    _ => 1.0,
                };
            case "DeepTalk":
                if (item.Kind == TopicKind.Memory) return item.Decay switch
                {
                    MemoryDecay.Lasting or MemoryDecay.Permanent => 2.0,
                    MemoryDecay.Fleeting => 0.3,
                    _ => 1.0,
                };
                return item.Kind switch
                {
                    TopicKind.Want or TopicKind.Fear or TopicKind.Secret or TopicKind.Saga => 1.75,
                    TopicKind.Habit => 0.3,
                    _ when situational => 0.3,
                    _ => 1.0,
                };
            case "KindWords":
                if (item.Shared) return 2.0;
                if (item.Kind is TopicKind.Fear or TopicKind.Secret) return 0.3;
                return item.Kind == TopicKind.Memory && item.Score >= 7 ? 0.5 : 1.0;
            case "Slight" or "Insult" when initiator:
                return item.Shared ? 1.0 : 0.2;
            case "RomanceAttempt" or "MarriageProposal" or "Breakup":
                // the outcome is the game's; what the two share, what each wants and fears and has lived through
                // voices it; what the speaker happens to be doing, wearing or passing never does
                if (situational) return 0;
                if (item.Kind == TopicKind.Memory && item.Decay == MemoryDecay.Fleeting) return 0.3;
                if (item.Shared) return initiator ? 1.5 : 2.0;
                return item.Kind switch
                {
                    TopicKind.Want or TopicKind.Saga => 1.5,
                    TopicKind.Fear or TopicKind.Secret => 1.25,
                    TopicKind.Habit => 0.3,
                    _ => 1.0,
                };
            case "RecruitAttempt":
                // a prisoner answers from who it is and what it wants: its past, its wants and fears, how captivity
                // feels; what it wears or is doing in the cell is a poor reason to stay or join
                if (item.Kind == TopicKind.Memory) return item.Decay == MemoryDecay.Fleeting ? 0.5 : 1.0;
                return item.Kind switch
                {
                    TopicKind.Want or TopicKind.Fear or TopicKind.Secret or TopicKind.Saga => 1.5,
                    TopicKind.Feeling => 1.0,
                    _ when situational => 0.3,
                    _ => 1.0,
                };
            default:
                return 1.0;
        }
    }

    // A deep talk opens on something that lasts: a want, a fear, a secret, a saga entry or a lasting memory.
    public static bool Deep(TopicItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return item.Kind is TopicKind.Want or TopicKind.Fear or TopicKind.Secret or TopicKind.Saga
            || (item.Kind == TopicKind.Memory && item.Decay is MemoryDecay.Lasting or MemoryDecay.Permanent);
    }
}

// The draw (16.4 and 16.8, with 19's counts): weighted without replacement by Efraimidis-Spirakis keys u^(1/w), seeded
// by the log entry, the trigger tick and the speaker so a replay of the same trigger draws the same items. An item
// under MinWeight is never drawn. Chitchat draws one item a speaker, or none when vanilla's own topic carries the talk
// (half the time); DeepTalk two a speaker, the first from what lasts; KindWords, Slight and Insult one for the
// initiator and the recipient one half the time. A romance, proposal or breakup one for the asker and two for the one
// who answers; a fight's aftermath and a break nothing; a recruit attempt one for the prisoner. The local 2B draws one a
// speaker in a deep talk and none for the recipient otherwise.
public static class TopicSampler
{
    public const double MinWeight = 0.02;

    public static int Seed(int? logId, long tick, int pawn) =>
        StableHash.Fnv1a32(string.Create(CultureInfo.InvariantCulture, $"{logId ?? -1}|{tick}|{pawn}"));

    // Whether this chitchat's subject is vanilla's topic in the beat rather than drawn items. Never while something cannot
    // wait (urgent): vanilla's light topic (the weather, a hat) would put it out of the draw, and two people beside a
    // bleeding friend do not chat about lunch.
    public static bool VanillaTopicTurn(int? logId, long tick, bool urgent = false) =>
        !urgent && (StableHash.Fnv1a32(string.Create(CultureInfo.InvariantCulture, $"{logId ?? -1}|{tick}|topic")) & 1) == 0;

    // How many items each side draws.
    public static (int Initiator, int Recipient) Counts(string def, bool small, int recipientSeed) => def switch
    {
        "Chitchat" => (1, 1),
        "DeepTalk" => small ? (1, 1) : (2, 2),
        "KindWords" or "Slight" or "Insult" => (1, small ? 0 : (recipientSeed & 2) == 0 ? 1 : 0),
        // the asker one, the one who answers two (16.8)
        "RomanceAttempt" or "MarriageProposal" or "Breakup" => (1, small ? 1 : 2),
        // the fight and the moment carry an aftermath; a prisoner may bring up one thing of its own
        "FightAftermath" or "FightAftermathAlone" or "MentalBreak" or "EventRemark" or "EventRemarkPair" => (0, 0),
        "RecruitAttempt" => (0, 1),
        _ => (1, 1),
    };

    // How many items each of a group's speakers draws, initiator first: one each, so five gathered list five items
    // (CONVERSATION.md 24); the local 2B lists the initiator's and the next speaker's only.
    public static IReadOnlyList<int> GroupCounts(int speakers, bool small) =>
        [.. Enumerable.Range(0, Math.Max(0, speakers)).Select(i => small && i > 1 ? 0 : 1)];

    // The weighted items, best key first, `count` of them at most, none whose Id is excluded; with deepFirst the first
    // is the best-keyed item TopicWeights.Deep accepts, when there is one, unless an urgent item keyed best.
    public static IReadOnlyList<TopicItem> Draw(IEnumerable<(TopicItem Item, double Weight)> weighted, int count, int seed, bool deepFirst = false, IReadOnlySet<string>? exclude = null)
    {
        ArgumentNullException.ThrowIfNull(weighted);
        if (count <= 0) return [];
        var random = new TopicRandom(seed);
        var keyed = new List<(double Key, TopicItem Item)>();
        foreach (var (item, weight) in weighted)
        {
            // every item takes a number, so one excluded or too light leaves the others' keys as they were
            var u = random.Next();
            if (weight < MinWeight || (exclude?.Contains(item.Id) ?? false)) continue;
            keyed.Add((Math.Pow(u, 1 / weight), item));
        }
        var ordered = keyed.OrderByDescending(k => k.Key).Select(k => k.Item).ToList();
        var chosen = new List<TopicItem>();
        // what cannot wait goes before what lasts when it keyed best (a one-item deep talk mid-raid speaks of the raid)
        if (deepFirst && ordered.FirstOrDefault() is not { Kind: TopicKind.Urgent } && ordered.FirstOrDefault(TopicWeights.Deep) is { } first) chosen.Add(first);
        foreach (var item in ordered)
        {
            if (chosen.Count >= count) break;
            if (!chosen.Contains(item)) chosen.Add(item);
        }
        return chosen;
    }
}

// A small seeded generator (SplitMix64), the same numbers on every runtime: u in (0, 1].
public sealed class TopicRandom(int seed)
{
    private ulong state = unchecked((ulong)seed * 0x9E3779B97F4A7C15UL + 0x632BE59BD9B4E019UL);

    public double Next()
    {
        var z = state += 0x9E3779B97F4A7C15UL;
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        z ^= z >> 31;
        return ((z >> 11) + 1) * (1.0 / (1UL << 53));
    }
}

// One telling a conversation recorded: who raised the item with whom, whether it was a shared recollection, and when.
public sealed record Telling(int Teller, int Listener, string Kind, string Key, bool Shared, long Tick);

// One past conversation of a pair, for the "already talked about" line: when, the def, and its gist (null for a
// conversation from before gists, which the line names by its kind).
public sealed record PairTalk(int A, int B, long Tick, string? Def, string? Gist);

// One conversation as the Profile tab lists it: when it was said, what started it (the trigger word and the def), its
// gist and ending as stored (gist with name placeholders), and who spoke, initiator first.
public sealed record Talk(long Tick, string Trigger, string? Def, string? Gist, string? Ending, IReadOnlyList<PawnRef> Speakers);

// The told index (16.7) and the pairs' past talks, per ledger session: read once from the visible conversation events
// and kept current from every conversation the session writes. Told is the cut 16.4 describes: 1 / (1 + 3 Σ
// exp(-age / 10 days)) over the times the speaker raised the item with this listener (a shared recollection: the pair,
// whoever raised it), times 0.7 for each time it told the item to anyone else in the last day. Thread safe.
public sealed class TopicLedger
{
    public const int MaxTalks = 3;
    public const long TalkWindowTicks = 15 * DecayPolicy.TicksPerDay;

    // the newest conversations kept for the Profile tab's list, across all pawns
    public const int MaxRecent = 2_000;

    private readonly Lock gate = new();
    private readonly List<Telling> tellings = [];
    private readonly List<PairTalk> talks = [];
    private readonly List<Talk> recent = [];

    public int Count
    {
        get
        {
            lock (gate) return tellings.Count + talks.Count;
        }
    }

    public static TopicLedger From(IEnumerable<StoredEvent> conversations)
    {
        ArgumentNullException.ThrowIfNull(conversations);
        var ledger = new TopicLedger();
        foreach (var stored in conversations.OrderBy(e => e.Seq))
        {
            if (stored.DecodePayload() is EventPayload.Conversation c) ledger.Add(c);
        }
        return ledger;
    }

    // A conversation's tellings and talk: every used topic is told by its speaker to each other speaker.
    public void Add(EventPayload.Conversation conversation)
    {
        ArgumentNullException.ThrowIfNull(conversation);
        var speakers = conversation.Speakers ?? [];
        lock (gate)
        {
            if (speakers.Count > 0)
            {
                recent.Add(new Talk(conversation.TriggerTick, conversation.Trigger, conversation.Def, conversation.Gist, conversation.Ending, speakers));
                if (recent.Count > MaxRecent) recent.RemoveAt(0);
            }
            if (speakers.Count < 2) return;
            for (var i = 0; i < speakers.Count; i++)
            {
                for (var j = i + 1; j < speakers.Count; j++)
                    talks.Add(new PairTalk(speakers[i].Id, speakers[j].Id, conversation.TriggerTick, conversation.Def, conversation.Gist));
            }
            foreach (var topic in conversation.Topics ?? [])
            {
                if (topic.Speaker < 0 || topic.Speaker >= speakers.Count) continue;
                var teller = speakers[topic.Speaker].Id;
                foreach (var listener in speakers.Where((_, k) => k != topic.Speaker))
                    tellings.Add(new Telling(teller, listener.Id, topic.Kind, topic.Key, !topic.Told, conversation.TriggerTick));
            }
        }
    }

    public double Told(int speaker, int listener, TopicItem item, long nowTick)
    {
        ArgumentNullException.ThrowIfNull(item);
        var kind = TopicWords.Of(item.Kind);
        var sum = 0.0;
        var elsewhere = 0;
        lock (gate)
        {
            foreach (var t in tellings)
            {
                if (!string.Equals(t.Kind, kind, StringComparison.Ordinal) || !string.Equals(t.Key, item.Key, StringComparison.Ordinal)) continue;
                var days = Math.Max(0, nowTick - t.Tick) / (double)DecayPolicy.TicksPerDay;
                var thisPair = (t.Teller == speaker && t.Listener == listener) || (item.Shared && t.Teller == listener && t.Listener == speaker);
                if (thisPair) sum += Math.Exp(-days / TopicWeights.ToldScaleDays);
                else if (t.Teller == speaker && days < 1) elsewhere++;
            }
        }
        return 1 / (1 + (TopicWeights.ToldFactor * sum)) * Math.Pow(TopicWeights.AnyoneCut, elsewhere);
    }

    // The pawn's latest conversations, as any speaker, newest first.
    public IReadOnlyList<Talk> Recent(int pawn, int limit)
    {
        lock (gate)
        {
            var found = new List<Talk>();
            for (var i = recent.Count - 1; i >= 0 && found.Count < limit; i--)
            {
                if (recent[i].Speakers.Any(s => s.Id == pawn)) found.Add(recent[i]);
            }
            return found;
        }
    }

    // The latest talks among a group inside the window before nowTick, newest first: every talk two of them had, each
    // conversation once however many of them were in it.
    public IReadOnlyList<PairTalk> GroupTalks(IReadOnlyCollection<int> group, long nowTick, int limit = MaxTalks, long windowTicks = TalkWindowTicks)
    {
        ArgumentNullException.ThrowIfNull(group);
        lock (gate)
        {
            var found = talks
                .Where(t => group.Contains(t.A) && group.Contains(t.B) && t.Tick <= nowTick && nowTick - t.Tick <= windowTicks)
                .OrderByDescending(t => t.Tick)
                .DistinctBy(t => (t.Tick, t.Def, t.Gist))
                .Take(limit);
            return [.. found];
        }
    }

    // The pair's latest talks inside the window before nowTick, newest first.
    public IReadOnlyList<PairTalk> Talks(int a, int b, long nowTick, int limit = MaxTalks, long windowTicks = TalkWindowTicks)
    {
        lock (gate)
        {
            var found = talks
                .Where(t => ((t.A == a && t.B == b) || (t.A == b && t.B == a)) && t.Tick <= nowTick && nowTick - t.Tick <= windowTicks)
                .OrderByDescending(t => t.Tick)
                .Take(limit);
            return [.. found];
        }
    }
}

// Sentences and sizes of a topic's text.
public static class TopicText
{
    private const string Ends = ".!?…。！？؟";
    private const string FullWidthEnds = "。！？";

    // The text's sentences, each trimmed: a sentence ends after a mark no other follows, where a space comes next or
    // the mark is full width (Chinese and Japanese set no space after it), as the server's whole_sentences reads them.
    public static IReadOnlyList<string> Sentences(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var found = new List<string>();
        var start = 0;
        for (var end = 1; end <= text.Length; end++)
        {
            var mark = text[end - 1];
            if (!Ends.Contains(mark, StringComparison.Ordinal)) continue;
            if (end < text.Length)
            {
                var after = text[end];
                if (Ends.Contains(after, StringComparison.Ordinal)) continue;
                if (!char.IsWhiteSpace(after) && !FullWidthEnds.Contains(mark, StringComparison.Ordinal)) continue;
            }
            var sentence = text[start..end].Trim();
            if (sentence.Length > 0) found.Add(sentence);
            start = end;
        }
        var rest = text[start..].Trim();
        if (rest.Length > 0) found.Add(rest);
        return found;
    }

    // The text held to max as SituationText.Measure counts it, at a sentence or a word.
    public static string Fit(string text, int max) => SituationText.Fit(text, max);
}

// Vanilla's light chat topic as a chitchat's subject (19): the game's word lists were written for log lines and hold
// things this world has no place for (roulette, dolphins, space suits). The deny list is data, the mod's
// RWAI_ConvTopicDeny in each language, since the game resolves the topic in the game's language: words separated by
// "|", each matched case-insensitively inside the topic.
public static class ChitchatTopics
{
    public const char Separator = '|';

    public static IReadOnlyList<string> Words(string? keyed) =>
        [.. (keyed ?? "").Split(Separator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];

    public static bool Allowed(string? topic, IEnumerable<string> deny)
    {
        ArgumentNullException.ThrowIfNull(deny);
        if (string.IsNullOrWhiteSpace(topic)) return false;
        var compare = CultureInfo.InvariantCulture.CompareInfo;
        return !deny.Any(word => !string.IsNullOrWhiteSpace(word) && compare.IndexOf(topic, word.Trim(), CompareOptions.IgnoreCase) >= 0);
    }
}
