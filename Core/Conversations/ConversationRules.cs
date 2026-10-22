using System.Globalization;
using AICore.Ledger;

namespace AICore.Conversations;

// A: something changes. B: worth a line. C: ambient. The scheduler's priority starts from the severity; the tier
// decides what it may drop and who may spend the bucket's last token.
public enum ConversationTier
{
    A,
    B,
    C,
}

// The thoughts a conversation may leave, each a vanilla social ThoughtDef (Thoughts_Memory_Social.xml). None leaves
// nothing. Chitchat is vanilla's cumulative +0.66 and carries no opinion of the model's choosing.
public enum ConversationThought
{
    None,
    Chitchat,
    DeepTalk,
    KindWords,
    Slighted,
    Insulted,
}

// What a conversation may escalate to: nothing, the offended side refusing random talk for a while, or a social fight
// through the game's own StartSocialFight.
public enum ConversationEscalation
{
    None,
    ColdShoulder,
    SocialFight,
}

// How a conversation ends when the game has already decided it before the words are written (roll-first, CONVERSATION.md
// 17): a social fight vanilla's roll started; a romance, proposal or breakup the game rolled at vanilla's odds (the
// breakup at the talk-it-out prior, ConversationOdds); a recruit attempt's result, which vanilla's worker settled
// before the conversation began. The prompt states it as the ending and the reply carries no decision.
public enum ConversationEnding
{
    SocialFight,
    RomanceAccepted,
    RomanceRebuffed,
    ProposalAccepted,
    ProposalRejected,
    BrokeUp,
    TalkedOut,
    Recruited,
    ResistanceBroken,
    ResistanceWorn,
}

// The wire and payload names of the tags and escalations, and the vanilla numbers behind each thought.
public static class ConversationWords
{
    public static string Of(ConversationThought thought) => thought switch
    {
        ConversationThought.Chitchat => "chitchat",
        ConversationThought.DeepTalk => "deep_talk",
        ConversationThought.KindWords => "kind_words",
        ConversationThought.Slighted => "slighted",
        ConversationThought.Insulted => "insulted",
        _ => "none",
    };

    public static string Of(ConversationEscalation escalation) => escalation switch
    {
        ConversationEscalation.ColdShoulder => "cold_shoulder",
        ConversationEscalation.SocialFight => "social_fight",
        _ => "none",
    };

    public static string Of(ConversationTier tier) => tier.ToString();

    public static string Of(ConversationEnding ending) => ending switch
    {
        ConversationEnding.SocialFight => "social_fight",
        ConversationEnding.RomanceAccepted => "romance_accepted",
        ConversationEnding.RomanceRebuffed => "romance_rebuffed",
        ConversationEnding.ProposalAccepted => "proposal_accepted",
        ConversationEnding.ProposalRejected => "proposal_rejected",
        ConversationEnding.BrokeUp => "broke_up",
        ConversationEnding.TalkedOut => "talked_out",
        ConversationEnding.Recruited => "recruited",
        ConversationEnding.ResistanceBroken => "resistance_broken",
        _ => "resistance_worn",
    };

    // An unknown word is None, so a reply that names something this build does not know leaves nothing.
    public static ConversationThought Thought(string? word) => word switch
    {
        "chitchat" => ConversationThought.Chitchat,
        "deep_talk" => ConversationThought.DeepTalk,
        "kind_words" => ConversationThought.KindWords,
        "slighted" => ConversationThought.Slighted,
        "insulted" => ConversationThought.Insulted,
        _ => ConversationThought.None,
    };

    public static ConversationEscalation Escalation(string? word) => word switch
    {
        "cold_shoulder" => ConversationEscalation.ColdShoulder,
        "social_fight" => ConversationEscalation.SocialFight,
        _ => ConversationEscalation.None,
    };

    // The vanilla ThoughtDef's defName, or null for None.
    public static string? DefName(ConversationThought thought) => thought switch
    {
        ConversationThought.Chitchat => "Chitchat",
        ConversationThought.DeepTalk => "DeepTalk",
        ConversationThought.KindWords => "KindWords",
        ConversationThought.Slighted => "Slighted",
        ConversationThought.Insulted => "Insulted",
        _ => null,
    };

    // The stage's baseOpinionOffset, rounded: what the sign rule falls back to.
    public static int VanillaOpinion(ConversationThought thought) => thought switch
    {
        ConversationThought.DeepTalk => 15,
        ConversationThought.KindWords => 15,
        ConversationThought.Slighted => -5,
        ConversationThought.Insulted => -15,
        _ => 0,
    };

    // KindWords and Insulted make a 2-day mood memory beside them (thoughtToMake); a conversation keeps it only
    // when the opinion reaches this magnitude.
    public const int MoodSideEffectAt = 10;

    public static bool KeepsMoodSideEffect(ConversationThought thought, int opinion) =>
        thought is ConversationThought.KindWords or ConversationThought.Insulted && Math.Abs(opinion) >= MoodSideEffectAt;
}

// One thought a side may take and the opinion range offered with it (inclusive). A fixed thought (none) has
// Min = Max = 0. The model is offered Thought's word; Means is the thought that word applies when it differs: "none"
// on a talk whose vanilla floor is small talk applies vanilla's chitchat (Ordinary).
public sealed record ThoughtRange(ConversationThought Thought, int Min, int Max)
{
    public static ThoughtRange Fixed(ConversationThought thought) => new(thought, 0, 0);

    // "none" offered as the ordinary effect of having talked: it applies vanilla's own thought for it (chitchat's
    // cumulative +0.66), exactly what vanilla's interaction would have given.
    public static ThoughtRange Ordinary(ConversationThought vanilla) => Fixed(ConversationThought.None) with { Means = vanilla };

    public ConversationThought? Means { get; init; }

    // The thought this choice applies.
    public ConversationThought Applies => Means ?? Thought;

    public bool HasRange => Min != Max;

    public int Clamp(int opinion) => Math.Clamp(opinion, Math.Min(Min, Max), Math.Max(Min, Max));
}

// The choices one side has: who it is about (From's view of To, indexes into the speakers) and the thoughts offered.
public sealed record SideOptions(int From, int To, IReadOnlyList<ThoughtRange> Thoughts)
{
    // Whether the reply has anything to choose for this side: more than one thought, or a range of opinion.
    public bool HasChoice => Thoughts.Count > 1 || Thoughts.Any(t => t.HasRange);
}

// What one kind of trigger is: its tier and severity, the per-pair throttle, how long its exchange runs (characters in
// all, LineBounds.Budget), the escalations it may end in, and the thoughts each side may take (5.2): the recipient's
// view of the initiator and the initiator's view of the recipient.
public sealed record TriggerSpec(
    string Def,
    ConversationTier Tier,
    int Severity,
    long PairThrottleTicks,
    int Budget,
    IReadOnlyList<ConversationEscalation> Escalations,
    IReadOnlyList<ThoughtRange> RecipientSide,
    IReadOnlyList<ThoughtRange> InitiatorSide)
{
    public bool IsChitchat => string.Equals(Def, "Chitchat", StringComparison.Ordinal);

    // The event's trigger word: "interaction" for a vanilla interaction, else the situation's own ("fight_aftermath").
    public string Trigger { get; init; } = "interaction";

    // The severity when the outcome the game rolled is a yes (an accepted romance, a recruit); else Severity.
    public int? YesSeverity { get; init; }

    // A romance, proposal or breakup: the game rolls the outcome at admission and the held worker applies exactly that.
    public bool Consequential { get; init; }

    // One speaker alone, aloud and to no one (1:0): no sides, a line or two.
    public bool Monologue { get; init; }

    // A few gathered (1:n, CONVERSATION.md 24): the initiator and two to four others, sides between the initiator and
    // each other speaker, a budget by the group's size.
    public bool Group { get; init; }

    // Talk nothing in the game waits for (a few gathered, a remark): it needs a speaker on screen or selected and the
    // bucket over half full, may queue, and follows no event, so the speakers' cooldowns and caps hold it back.
    public bool Ambient { get; init; }

    // A reaction to an event the speakers saw or heard (CONVERSATION.md 26): one speaker, or a short exchange of two;
    // no sides, no topics, a public card. A remark cuts short a talk that yields (Yields).
    public bool Remark { get; init; }

    // Low-value talk a remark may cut short (chitchat, a few gathered): it does not keep its speakers from remarking on
    // what just happened, nor does the cooldown it leaves. A queued or written one is cancelled (a held chitchat then runs
    // vanilla's parts), one playing stops; a rolled social fight makes the talk one that matters.
    public bool Yields { get; init; }

    // The sides the reply fills for a conversation of this many speakers: none alone, a dyad's two, or a group's.
    public IReadOnlyList<SideOptions> Sides(int speakers)
    {
        if (Monologue || speakers < 2) return [];
        return Group ? GroupSides(speakers) : DyadSides();
    }

    // The sides a dyad's reply fills, in the order the wire carries them: the initiator's view of the recipient
    // (0 to 1), then the recipient's view of the initiator (1 to 0). A side with nothing offered is left out.
    public IReadOnlyList<SideOptions> DyadSides()
    {
        var sides = new List<SideOptions>();
        if (InitiatorSide.Count > 0) sides.Add(new SideOptions(0, 1, InitiatorSide));
        if (RecipientSide.Count > 0) sides.Add(new SideOptions(1, 0, RecipientSide));
        return sides;
    }

    // A group's 2(n−1) sides (CONVERSATION.md 3.2's 1:n shape, as vanilla's interaction with many pawns has it): for
    // each other speaker in order, the initiator's view of it and its view of the initiator, offered as a dyad's. The
    // others' views of one another stay as they were: each of them took part beside the initiator, not with every
    // other one, and a side costs the reply a key and a reaction.
    public IReadOnlyList<SideOptions> GroupSides(int speakers)
    {
        var sides = new List<SideOptions>();
        for (var other = 1; other < speakers; other++)
        {
            if (InitiatorSide.Count > 0) sides.Add(new SideOptions(0, other, InitiatorSide));
            if (RecipientSide.Count > 0) sides.Add(new SideOptions(other, 0, RecipientSide));
        }
        return sides;
    }
}

// The chat loop's interactions voiced in phase 1 (CONVERSATION.md 3.2 and 5.2). Ranges never exceed vanilla's
// magnitude for the kind. A social fight is vanilla's own roll, made before the conversation is written; a cold
// shoulder is offered only between pawns at opinion -20 or below. Each kind's budget is what its exchange ran to in
// the char-budget lab (CONVERSATION.md 18), rounded up to the next 60, with one step more for deep talk's room to
// wander; a rolled fight climbs to its blow in FightBudget.
public static class ConversationCatalog
{
    public const int ColdShoulderOpinion = -20;
    public const int FightBudget = 540;

    private static readonly ThoughtRange None = ThoughtRange.Fixed(ConversationThought.None);

    // "none" where talking at all leaves vanilla's chitchat: a chitchat (vanilla gives it to both), a deep talk or kind
    // words that did not land (the recipient's floor). The reaction words never include chitchat itself.
    private static readonly ThoughtRange SmallTalk = ThoughtRange.Ordinary(ConversationThought.Chitchat);

    private static readonly IReadOnlyList<ConversationEscalation> Calm = [ConversationEscalation.None];
    private static readonly IReadOnlyList<ConversationEscalation> Cool = [ConversationEscalation.None, ConversationEscalation.ColdShoulder];
    private static readonly IReadOnlyList<ConversationEscalation> Heated = [ConversationEscalation.None, ConversationEscalation.ColdShoulder, ConversationEscalation.SocialFight];

    public static TriggerSpec ChitchatSpec { get; } = new("Chitchat", ConversationTier.C, 1, 6_000, 300, Cool,
        [SmallTalk, new(ConversationThought.Slighted, -3, -1)],
        [SmallTalk])
    { Yields = true };

    public static TriggerSpec DeepTalk { get; } = new("DeepTalk", ConversationTier.B, 3, 6_000, 420, Calm,
        [new(ConversationThought.DeepTalk, 3, 15), SmallTalk],
        [new(ConversationThought.DeepTalk, 3, 15), SmallTalk]);

    public static TriggerSpec Slight { get; } = new("Slight", ConversationTier.B, 4, 2_500, 300, Heated,
        [new(ConversationThought.Slighted, -5, -1), None],
        [None, new(ConversationThought.Slighted, -3, -1)]);

    public static TriggerSpec Insult { get; } = new("Insult", ConversationTier.B, 5, 2_500, 360, Heated,
        [new(ConversationThought.Insulted, -15, -5), new(ConversationThought.Slighted, -5, -1)],
        [None, new(ConversationThought.Slighted, -5, -1)]);

    public static TriggerSpec KindWords { get; } = new("KindWords", ConversationTier.B, 3, 6_000, 360, Calm,
        [new(ConversationThought.KindWords, 5, 15), SmallTalk],
        [None]);

    public static IReadOnlyList<TriggerSpec> PhaseOne { get; } = [ChitchatSpec, DeepTalk, Slight, Insult, KindWords];

    // The romance, proposal and breakup the hold intercepts (9.2): the worker gives its own thoughts, so no sides.
    public static TriggerSpec RomanceAttempt { get; } = new("RomanceAttempt", ConversationTier.A, 6, 0, 420, Calm, [], []) { YesSeverity = 7, Consequential = true };

    public static TriggerSpec MarriageProposal { get; } = new("MarriageProposal", ConversationTier.A, 8, 0, 420, Calm, [], []) { Consequential = true };

    public static TriggerSpec Breakup { get; } = new("Breakup", ConversationTier.A, 7, 0, 420, Calm, [], []) { Consequential = true };

    public static IReadOnlyList<TriggerSpec> Consequential { get; } = [RomanceAttempt, MarriageProposal, Breakup];

    // Every interaction the hold may intercept.
    public static IReadOnlyList<TriggerSpec> Held { get; } = [.. PhaseOne, .. Consequential];

    public static TriggerSpec? For(string? def) => Held.FirstOrDefault(s => string.Equals(s.Def, def, StringComparison.Ordinal));

    // Situations (9.3), which accompany what the game did and queue for the budget: two fighters picking themselves
    // up (the game's cathartic or angering thought stands; the sides add a little either way) or, when one is out, the
    // other alone over them, and a pawn whose mind breaks saying a line or two aloud.
    public static TriggerSpec FightAftermath { get; } = new("FightAftermath", ConversationTier.B, 4, 2_500, 300, Calm,
        [new(ConversationThought.DeepTalk, 2, 8), new(ConversationThought.Slighted, -5, -1), None],
        [new(ConversationThought.DeepTalk, 2, 8), new(ConversationThought.Slighted, -5, -1), None])
    { Trigger = "fight_aftermath" };

    // A fight that left one fighter knocked out or dead: the other, standing over them, says a line or two alone.
    public static TriggerSpec FightAftermathAlone { get; } = new("FightAftermathAlone", ConversationTier.B, 4, 2_500, 160, Calm, [], [])
    { Trigger = "fight_aftermath", Monologue = true };

    // A few colonists gathered at a party, a game or a table (CONVERSATION.md 24): the initiator gets a talk going with
    // two to four others. It accompanies nothing of vanilla's and leaves what a chitchat would: each other speaker's
    // view of the initiator none (vanilla's chitchat) or slighted, the initiator's of each none. Its throttle holds the
    // same group (ConversationKeys.Group) for a day; the budget grows with the group (GroupRules.Budget).
    public static TriggerSpec GroupChat { get; } = new("GroupChat", ConversationTier.B, 2, GroupRules.GroupThrottleTicks, GroupRules.Budget(GroupRules.MinSpeakers), Calm,
        [SmallTalk, new(ConversationThought.Slighted, -3, -1)],
        [SmallTalk])
    { Trigger = "group_chat", Group = true, Ambient = true, Yields = true };

    // An event the colony perceived (CONVERSATION.md 26): the one who saw or heard it says something, alone or with a
    // second witness beside it. It accompanies what happened and leaves no thought; its pacing is RemarkPacer's.
    public static TriggerSpec EventRemark { get; } = new("EventRemark", ConversationTier.B, 3, 0, RemarkRules.MonologueBudget, Calm, [], [])
    { Trigger = "event_remark", Monologue = true, Ambient = true, Remark = true };

    public static TriggerSpec EventRemarkPair { get; } = new("EventRemarkPair", ConversationTier.B, 3, 0, RemarkRules.PairBudget, Calm, [], [])
    { Trigger = "event_remark", Ambient = true, Remark = true };

    public static TriggerSpec MentalBreak { get; } = new("MentalBreak", ConversationTier.B, 4, 2_500, 160, Calm, [], []) { Trigger = "mental_break", Monologue = true };

    // A warden session's closing recruit attempt (9.4), voiced after vanilla's worker settled it: a threshold outcome
    // the conversation only states.
    public static TriggerSpec RecruitAttempt { get; } = new("RecruitAttempt", ConversationTier.B, 3, 0, 360, Calm, [], []) { YesSeverity = 6 };

    // The escalations offered for one trigger. A rolled fight is the ending, so it is the only word; otherwise the
    // fight is never offered, and the cold shoulder only where the kind has it and the lower of the two opinions is
    // ColdShoulderOpinion or below.
    public static IReadOnlyList<ConversationEscalation> Offered(TriggerSpec spec, int lowerOpinion, bool fightRolled)
    {
        ArgumentNullException.ThrowIfNull(spec);
        if (fightRolled) return [ConversationEscalation.SocialFight];
        return [.. spec.Escalations.Where(e => e == ConversationEscalation.None || (e == ConversationEscalation.ColdShoulder && lowerOpinion <= ColdShoulderOpinion))];
    }

    // The ending the prompt states and the lines climb to: a rolled fight, or none.
    public static ConversationEnding? Ending(bool fightRolled) => fightRolled ? ConversationEnding.SocialFight : null;

    // A dyad of the kind, or the longer climb of a rolled fight; a monologue's line or two; a group's lines at the budget
    // its size takes; a remark's two to four lines between two.
    public static LineBounds Lines(TriggerSpec spec, bool fightRolled, int speakers = 2)
    {
        ArgumentNullException.ThrowIfNull(spec);
        if (spec.Monologue) return LineBounds.Monologue(spec.Budget);
        if (spec.Group) return LineBounds.Group(GroupRules.Budget(speakers));
        if (spec.Remark) return LineBounds.Remark(spec.Budget);
        return LineBounds.Dyad(fightRolled ? FightBudget : spec.Budget);
    }
}

// Validation of a reply's effects against what the trigger offered, after the grammar (which makes these impossible
// on the local model; a hosted reply is checked only by the schema): a thought not offered for the side is none, a
// thought whose sign disagrees with its opinion takes the thought's vanilla value, and a value outside the range is
// clamped. Sides the trigger did not offer are dropped, and a missing side is none. A side records the thought it
// applies: a none that means vanilla's chitchat is stored as chitchat.
public static class ConversationEffects
{
    public static ConversationSide Clamp(SideOptions options, ConversationSide? reply)
    {
        ArgumentNullException.ThrowIfNull(options);
        var tag = ConversationWords.Thought(reply?.Thought);
        var range = options.Thoughts.FirstOrDefault(t => t.Thought == tag);
        if (range is null)
        {
            tag = ConversationThought.None;
            range = options.Thoughts.FirstOrDefault(t => t.Thought == ConversationThought.None) ?? ThoughtRange.Fixed(ConversationThought.None);
        }
        var opinion = range.HasRange ? reply?.Opinion ?? 0 : range.Min;
        if (range.HasRange && Math.Sign(opinion) != Math.Sign(ConversationWords.VanillaOpinion(tag))) opinion = ConversationWords.VanillaOpinion(tag);
        return new ConversationSide(options.From, options.To, ConversationWords.Of(range.Applies), range.Clamp(opinion));
    }

    // Every offered side once, in the offered order, each from the reply's side with the same (From, To).
    public static IReadOnlyList<ConversationSide> ClampAll(IReadOnlyList<SideOptions> offered, IReadOnlyList<ConversationSide>? reply)
    {
        ArgumentNullException.ThrowIfNull(offered);
        return [.. offered.Select(o => Clamp(o, reply?.FirstOrDefault(r => r.From == o.From && r.To == o.To)))];
    }

    // The escalation the reply chose, if it was offered; anything else is none.
    public static ConversationEscalation Escalation(IReadOnlyList<ConversationEscalation> offered, string? reply)
    {
        ArgumentNullException.ThrowIfNull(offered);
        var chosen = ConversationWords.Escalation(reply);
        return offered.Contains(chosen) ? chosen : ConversationEscalation.None;
    }

    // A rolled fight is the outcome whatever the reply says; otherwise the reply's choice among the offered words.
    public static ConversationEscalation Escalation(IReadOnlyList<ConversationEscalation> offered, string? reply, bool fightRolled) =>
        fightRolled ? ConversationEscalation.SocialFight : Escalation(offered, reply);

    // At apply time a cold shoulder or fight with a speaker gone is dropped. A fight is only ever the one vanilla's
    // roll started, so it never cools to a cold shoulder: when the two are already at it (the game started a fight
    // between them meanwhile) the fight stands as what happened, and when its preconditions broke (drafted, downed,
    // in another mental state, out of reach, not possible both ways) nothing comes of it.
    public static ConversationEscalation AtApply(ConversationEscalation chosen, bool bothAlive, bool fightPossibleNow, bool fightingNow) => chosen switch
    {
        _ when !bothAlive => ConversationEscalation.None,
        ConversationEscalation.SocialFight when fightingNow => ConversationEscalation.SocialFight,
        ConversationEscalation.SocialFight when !fightPossibleNow => ConversationEscalation.None,
        _ => chosen,
    };

    // Vanilla's parts run without a reply: the fight its own roll started, while it can still start; nothing of the
    // mod's own (no cold shoulder) comes of it.
    public static bool FightOnFallback(bool? fightRoll, bool bothAlive, bool fightPossibleNow) => fightRoll == true && bothAlive && fightPossibleNow;
}

// The odds of the consequential outcomes (CONVERSATION.md 17, recommendation 5): the game rolls them when the
// conversation is admitted, at vanilla's own chance for a romance (SuccessChance) and a proposal (AcceptanceChance).
// Vanilla's breakup has no roll once picked; the breakup goes ahead at 0.5 + 0.5 × InverseLerp(0, -100, opinion) of
// the initiator's opinion of the partner (section 10, question 4), so a couple at neutral talks it out half the time
// and one at -100 never does. A talked-out breakup leaves both a deep talk at the low end of its range and keeps the
// pair's next breakup away for TalkedOutTicks.
public static class ConversationOdds
{
    public const long TalkedOutTicks = 60_000;
    public const int TalkedOutOpinion = 3;

    public static double BreakupGoesAhead(int opinion) => 0.5 + (0.5 * Math.Clamp(-opinion / 100.0, 0, 1));

    // The ending a roll of `value` (in [0, 1)) against `chance` gives the kind, or null for a kind the game does not
    // roll.
    public static ConversationEnding? Roll(string def, double chance, double value)
    {
        var yes = value < chance;
        return def switch
        {
            "RomanceAttempt" => yes ? ConversationEnding.RomanceAccepted : ConversationEnding.RomanceRebuffed,
            "MarriageProposal" => yes ? ConversationEnding.ProposalAccepted : ConversationEnding.ProposalRejected,
            "Breakup" => yes ? ConversationEnding.BrokeUp : ConversationEnding.TalkedOut,
            _ => null,
        };
    }

    // A recruit attempt's result as vanilla's worker settled it (a threshold outcome, 5.4): joined, the resistance
    // gone, or worn down; null when nothing moved (a recruit the game would not make), which is not voiced.
    public static ConversationEnding? Recruit(bool joined, double resistanceBefore, double resistanceAfter)
    {
        if (joined) return ConversationEnding.Recruited;
        if (resistanceBefore > 0 && resistanceAfter <= 0) return ConversationEnding.ResistanceBroken;
        return resistanceAfter < resistanceBefore ? ConversationEnding.ResistanceWorn : null;
    }

    // Whether the held worker runs on its yes branch (the chance forced to 2) or its no branch (forced to -1); a
    // breakup's worker runs only when it goes ahead, and a talked-out one never.
    public static bool Yes(ConversationEnding ending) => ending is ConversationEnding.RomanceAccepted or ConversationEnding.ProposalAccepted
        or ConversationEnding.BrokeUp or ConversationEnding.Recruited;
}

// The severity the conversation event is written at: the trigger's, plus 1 for a fight, plus 1 when any side's
// opinion is 10 or more in magnitude, capped at 9 (10 stays the game's own catastrophes').
public static class ConversationSeverity
{
    public const int Cap = 9;
    public const int StrongOpinion = 10;

    // The trigger's own severity: the kind's, or its yes severity when the game's outcome was a yes.
    public static int Base(TriggerSpec spec, ConversationEnding? ending)
    {
        ArgumentNullException.ThrowIfNull(spec);
        return ending is { } said && ConversationOdds.Yes(said) && spec.YesSeverity is { } yes ? yes : spec.Severity;
    }

    public static int Of(int triggerSeverity, ConversationEscalation escalation, IEnumerable<ConversationSide>? sides)
    {
        var severity = triggerSeverity;
        if (escalation == ConversationEscalation.SocialFight) severity++;
        if (sides?.Any(s => Math.Abs(s.Opinion) >= StrongOpinion) == true) severity++;
        return Math.Clamp(severity, 0, Cap);
    }
}

// The per-pair throttle key: the def and the two pawns, lower id first, so either may start it.
public static class ConversationKeys
{
    public static string Pair(string def, int a, int b)
    {
        var (low, high) = a < b ? (a, b) : (b, a);
        return string.Create(CultureInfo.InvariantCulture, $"{def}:{low}:{high}");
    }

    // The per-group throttle key: the def and the pawns in ascending id, so the same few gathered again are held back
    // whoever opens.
    public static string Group(string def, IEnumerable<int> pawns)
    {
        ArgumentNullException.ThrowIfNull(pawns);
        return $"{def}:{string.Join(':', pawns.Distinct().Order())}";
    }
}
