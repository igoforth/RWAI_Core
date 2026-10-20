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

// One thought a side may take and the opinion range offered with it (inclusive). A fixed thought (chitchat, none)
// has Min = Max = 0.
public sealed record ThoughtRange(ConversationThought Thought, int Min, int Max)
{
    public static ThoughtRange Fixed(ConversationThought thought) => new(thought, 0, 0);

    public bool HasRange => Min != Max;

    public int Clamp(int opinion) => Math.Clamp(opinion, Math.Min(Min, Max), Math.Max(Min, Max));
}

// The choices one side has: who it is about (From's view of To, indexes into the speakers) and the thoughts offered.
public sealed record SideOptions(int From, int To, IReadOnlyList<ThoughtRange> Thoughts);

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

    // The sides a dyad's reply fills, in the order the wire carries them: the initiator's view of the recipient
    // (0 to 1), then the recipient's view of the initiator (1 to 0). A side with nothing offered is left out.
    public IReadOnlyList<SideOptions> DyadSides()
    {
        var sides = new List<SideOptions>();
        if (InitiatorSide.Count > 0) sides.Add(new SideOptions(0, 1, InitiatorSide));
        if (RecipientSide.Count > 0) sides.Add(new SideOptions(1, 0, RecipientSide));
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
    private static readonly ThoughtRange Chitchat = ThoughtRange.Fixed(ConversationThought.Chitchat);

    private static readonly IReadOnlyList<ConversationEscalation> Calm = [ConversationEscalation.None];
    private static readonly IReadOnlyList<ConversationEscalation> Cool = [ConversationEscalation.None, ConversationEscalation.ColdShoulder];
    private static readonly IReadOnlyList<ConversationEscalation> Heated = [ConversationEscalation.None, ConversationEscalation.ColdShoulder, ConversationEscalation.SocialFight];

    public static TriggerSpec ChitchatSpec { get; } = new("Chitchat", ConversationTier.C, 1, 6_000, 300, Cool,
        [Chitchat, new(ConversationThought.Slighted, -3, -1), None],
        [Chitchat, None]);

    public static TriggerSpec DeepTalk { get; } = new("DeepTalk", ConversationTier.B, 3, 6_000, 420, Calm,
        [new(ConversationThought.DeepTalk, 3, 15), Chitchat, None],
        [new(ConversationThought.DeepTalk, 3, 15), Chitchat, None]);

    public static TriggerSpec Slight { get; } = new("Slight", ConversationTier.B, 4, 2_500, 300, Heated,
        [new(ConversationThought.Slighted, -5, -1), None],
        [None, new(ConversationThought.Slighted, -3, -1)]);

    public static TriggerSpec Insult { get; } = new("Insult", ConversationTier.B, 5, 2_500, 360, Heated,
        [new(ConversationThought.Insulted, -15, -5), new(ConversationThought.Slighted, -5, -1)],
        [None, new(ConversationThought.Slighted, -5, -1)]);

    public static TriggerSpec KindWords { get; } = new("KindWords", ConversationTier.B, 3, 6_000, 360, Calm,
        [new(ConversationThought.KindWords, 5, 15), Chitchat],
        [None, Chitchat]);

    public static IReadOnlyList<TriggerSpec> PhaseOne { get; } = [ChitchatSpec, DeepTalk, Slight, Insult, KindWords];

    public static TriggerSpec? For(string? def) => PhaseOne.FirstOrDefault(s => string.Equals(s.Def, def, StringComparison.Ordinal));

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
    public static ConversationEscalation? Ending(bool fightRolled) => fightRolled ? ConversationEscalation.SocialFight : null;

    // A dyad of the kind, or the longer climb of a rolled fight.
    public static LineBounds Lines(TriggerSpec spec, bool fightRolled)
    {
        ArgumentNullException.ThrowIfNull(spec);
        return LineBounds.Dyad(fightRolled ? FightBudget : spec.Budget);
    }
}

// Validation of a reply's effects against what the trigger offered, after the grammar (which makes these impossible
// on the local model; a hosted reply is checked only by the schema): a thought not offered for the side is none, a
// thought whose sign disagrees with its opinion takes the thought's vanilla value, and a value outside the range is
// clamped. Sides the trigger did not offer are dropped, and a missing side is none.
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
        return new ConversationSide(options.From, options.To, ConversationWords.Of(range.Thought), range.Clamp(opinion));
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

    // At apply time a fight whose preconditions broke (apart, drafted, downed, in a mental state, not possible both
    // ways) becomes a cold shoulder; a cold shoulder or fight with a speaker gone is dropped.
    public static ConversationEscalation AtApply(ConversationEscalation chosen, bool bothAlive, bool fightPossibleNow) => chosen switch
    {
        _ when !bothAlive => ConversationEscalation.None,
        ConversationEscalation.SocialFight when !fightPossibleNow => ConversationEscalation.ColdShoulder,
        _ => chosen,
    };

    // Vanilla's parts run without a reply: the fight its own roll started, while it can still start; nothing of the
    // mod's own (no cold shoulder) comes of it.
    public static bool FightOnFallback(bool? fightRoll, bool bothAlive, bool fightPossibleNow) => fightRoll == true && bothAlive && fightPossibleNow;
}

// The severity the conversation event is written at: the trigger's, plus 1 for a fight or a decision answered yes,
// plus 1 when any side's opinion is 10 or more in magnitude, capped at 9 (10 stays the game's own catastrophes').
public static class ConversationSeverity
{
    public const int Cap = 9;
    public const int StrongOpinion = 10;

    public static int Of(int triggerSeverity, ConversationEscalation escalation, string? decisionAnswer, IEnumerable<ConversationSide>? sides)
    {
        var severity = triggerSeverity;
        if (escalation == ConversationEscalation.SocialFight || string.Equals(decisionAnswer, DecisionOdds.Yes, StringComparison.Ordinal)) severity++;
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
}
