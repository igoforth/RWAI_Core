namespace AICore.Perception;

// Who a pawn is to the colony, as far as an event's severity cares. Pure input for EventSeverity; the game
// adapter (Capture.Classify) derives it from the pawn.
public enum PawnStanding
{
    Colonist,
    // a prisoner, slave or guest of the colony
    Ward,
    ColonyAnimal,
    // a humanlike neither of the colony nor hostile to it: visitors, traders, strangers
    Stranger,
    HostileHumanlike,
    HostileOther,
    WildAnimal,
}

// How urgently the game itself treats a letter: LetterDef.pauseMode, the threshold at which the game pauses for it
// (AutomaticPauseMode). Used for letter defs the table does not list, so a modded letter ranks as its author ranked it.
public enum LetterUrgency
{
    Never,
    MajorThreat,
    AnyThreat,
    AnyLetter,
}

// What an interaction def does, as the game adapter (InteractionFactsReader) reads it from the def: the strongest
// opinion and mood offsets of its initiator's and recipient's thoughts (any stage), the chance it starts a social fight,
// whether the chat loop picks it on its own (its worker weighs random selection), and the severity the def declares
// for itself through its mod extension (RWAIEventExtension), null when it declares none.
public sealed record InteractionFacts(float Opinion, float Mood, float SocialFightChance, bool ChatLoop, int? Declared = null);

public enum BreakIntensity
{
    None,
    Minor,
    Major,
    Extreme,
}

// The severity a hook writes on an event: what the game says happened, 0 to 10, never how much it matters to a given
// pawn (that is the salience the model scores at consolidation). 0 means the hook does not record the event at all.
// Every input is a def name or a number, so the table is testable without the game. Def names the table does not
// list (modded letters, incidents, interactions) take the documented default of their kind.
public static class EventSeverity
{
    public const int Max = 10;

    // A memory below this many mood points either way is everyday texture, not an event.
    public const int ThoughtMoodThreshold = 8;

    // RimTalk's floor for tales it does not know (MemoryHookService.cs: 2.0 for two pawns); below it are the
    // everyday tales (a party attended, art crafted, a mineable struck).
    public const float TaleInterestThreshold = 2f;

    private static readonly Dictionary<string, int> letters = new(StringComparer.Ordinal)
    {
        ["GameEnded"] = 10,
        ["Bossgroup"] = 9,
        ["ThreatBig"] = 8,
        ["Death"] = 8,
        ["ThreatSmall"] = 6,
        ["BabyBirth"] = 6,
        ["NegativeEvent"] = 5,
        ["EntityDiscovered"] = 5,
        ["ChildToAdult"] = 5,
        ["RitualOutcomeNegative"] = 4,
        ["RitualOutcomePositive"] = 4,
        ["PositiveEvent"] = 4,
        ["AcceptJoiner"] = 4,
        ["AcceptCreepJoiner"] = 4,
        ["ChoosePawn"] = 4,
        ["BabyToChild"] = 4,
        ["RelicHuntInstallationFound"] = 4,
        ["AcceptVisitors"] = 3,
        ["ChildBirthday"] = 3,
        ["NeutralEvent"] = 3,
    };

    private static readonly Dictionary<string, int> messages = new(StringComparer.Ordinal)
    {
        // ThreatBig is also the type of every critical alert's message (Alert_Critical.AlertActiveUpdate), which
        // EventFeed lowers to CriticalAlertMessage; deaths and threats arrive through their own hooks as well
        ["ThreatBig"] = 5,
        ["PawnDeath"] = 5,
        ["ThreatSmall"] = 4,
        ["NegativeHealthEvent"] = 4,
        ["NegativeEvent"] = 3,
        ["PositiveEvent"] = 2,
        ["SituationResolved"] = 2,
        ["NeutralEvent"] = 1,
        ["TaskCompletion"] = 1,
        // feedback on the player's clicks, not something that happened in the colony
        ["RejectInput"] = 0,
        ["CautionInput"] = 0,
        ["SilentInput"] = 0,
    };

    private static readonly Dictionary<string, int> incidentCategories = new(StringComparer.Ordinal)
    {
        ["ThreatBig"] = 8,
        ["ThreatSmall"] = 6,
        ["DeepDrillInfestation"] = 6,
        ["DiseaseHuman"] = 5,
        ["AllyAssistance"] = 5,
        ["DiseaseAnimal"] = 3,
        ["ShipChunkDrop"] = 3,
        ["FactionArrival"] = 3,
        ["GiveQuest"] = 3,
        ["Misc"] = 3,
        ["OrbitalVisitor"] = 2,
    };

    // The interactions worth remembering, by name; a def the list does not name takes InteractionDefault, which leaves
    // chitchat, animal chat, training, lessons and speeches unrecorded.
    private static readonly Dictionary<string, int> interactions = new(StringComparer.Ordinal)
    {
        ["MarriageProposal"] = 8,
        ["Breakup"] = 7,
        ["SparkJailbreak"] = 7,
        ["SparkSlaveRebellion"] = 7,
        ["Trial_Accuse"] = 7,
        ["RomanceAttempt"] = 6,
        ["Convert_Success"] = 6,
        ["Insult"] = 5,
        ["Trial_Defend"] = 5,
        ["Speech_AcceptRole"] = 5,
        ["Speech_RemoveRole"] = 5,
        ["Slight"] = 4,
        ["Counsel_Success"] = 4,
        ["Counsel_Failure"] = 4,
        ["DisturbingChat"] = 4,
        ["CreepyWords"] = 4,
        ["InhumanRambling"] = 4,
        ["OccultTeaching"] = 4,
        ["DeepTalk"] = 3,
        ["KindWords"] = 3,
        ["Reassure"] = 3,
        ["Convert_Failure"] = 3,
        ["EnslaveAttempt"] = 3,
        ["ConvertIdeoAttempt"] = 3,
        ["RecruitAttempt"] = 2,
    };

    public const int LetterDefault = 3;
    public const int DialogDefault = 4;
    public const int MessageDefault = 1;
    public const int IncidentDefault = 3;

    // A message a critical alert sends as it turns on ("Critical alert: Colonist needs rescue"): an ongoing condition
    // whose cause is already its own event.
    public const int CriticalAlertMessage = 3;

    // Tales rate stories for art, not how much happened to a pawn: a weather tale carries 50. Their severity stops here.
    public const int TaleMax = 6;

    // Discovering a condition a pawn already has (the *Revealed tales, 4 interest each) is a footnote to the illness.
    private static readonly Dictionary<string, int> tales = new(StringComparer.Ordinal)
    {
        ["ToxicityRevealed"] = 2,
        ["IllnessRevealed"] = 2,
        ["HeatstrokeRevealed"] = 2,
        ["HypothermiaRevealed"] = 2,
        ["VacuumExposureRevealed"] = 2,
    };

    // Memories of eight or more mood points that a settled colony produces every day: room impressiveness at its
    // top stage, a lavish meal, lovin', and Royalty's duty and specialist tending. They are the pawn's routine, not
    // events; the run on 2026-10-14 had none of them only because the colony was a day old.
    private static readonly HashSet<string> routineThoughts = new(StringComparer.Ordinal)
    {
        "AteInImpressiveDiningRoom",
        "JoyActivityInImpressiveRecRoom",
        "SleptInBedroom",
        "AteLavishMeal",
        "GotSomeLovin",
        "OnDuty",
        "TendedByMedicalSpecialist",
        "DebugGood",
        "DebugBad",
    };

    // An archived letter by its LetterDef; an archived dialog (no def) takes DialogDefault, and a def the table does
    // not list takes its pause urgency: 8 for a major threat, 6 for any threat, 3 otherwise.
    public static int Letter(string? letterDef, LetterUrgency urgency = LetterUrgency.AnyLetter)
    {
        if (letterDef is null) return DialogDefault;
        if (letters.TryGetValue(letterDef, out var listed)) return listed;
        return urgency switch
        {
            LetterUrgency.MajorThreat => 8,
            LetterUrgency.AnyThreat => 6,
            _ => LetterDefault,
        };
    }

    public static int Message(string? messageType) =>
        messageType is null ? MessageDefault : messages.GetValueOrDefault(messageType, MessageDefault);

    public static int Incident(string? category) =>
        category is null ? IncidentDefault : incidentCategories.GetValueOrDefault(category, IncidentDefault);

    // The allow-list's value, raised by what the game appended to the log entry as its outcome (the
    // Sentence_* rule packs of RulePackDefOf, named here without the prefix): a social fight that broke out, an accepted
    // romance or proposal, a recruit or conversion that worked. A def the list does not name (a mod's interaction) takes
    // InteractionDefault over the facts the game adapter read from it, and a severity the def declares for itself
    // (RWAIEventExtension, facts.Declared) wins over both; 0 from any of them means the interaction is not recorded.
    public static int Interaction(string interactionDef, IReadOnlyCollection<string>? outcomes = null, InteractionFacts? facts = null)
    {
        ArgumentNullException.ThrowIfNull(interactionDef);
        var severity = facts?.Declared is { } declared ? Math.Clamp(declared, 0, Max)
            : interactions.TryGetValue(interactionDef, out var listed) ? listed
            : facts is null ? 0 : InteractionDefault(facts);
        if (severity == 0 || outcomes is null) return severity;
        foreach (var outcome in outcomes)
        {
            severity = Math.Max(severity, outcome switch
            {
                "SocialFightStarted" => 6,
                "MarriageProposalAccepted" or "MarriageProposalRejectedBrokeUp" => 8,
                "RomanceAttemptAccepted" => 7,
                "RecruitAttemptAccepted" or "ConvertIdeoAttemptSuccess" => 6,
                "ConvertIdeoAttemptFailSocialFight" => 6,
                _ => severity,
            });
        }
        return severity;
    }

    // An interaction's default stops here: 8 and up are the listed life events (a proposal), which a def earns by name
    // or by declaring it.
    public const int InteractionDefaultMax = 7;

    // The severity of an interaction the list does not name, from what the def does to the pair: the strongest opinion
    // or mood effect its thoughts carry (opinion 4 -> 2, 8 -> 3, 15 -> 4, 30 -> 6; mood 2 -> 2, 4 -> 3, 8 -> 4,
    // 15 -> 6), one less for an interaction the chat loop picks on its own (it comes up often), and at least 4 and one
    // more when it can start a social fight. A def whose thoughts barely move anyone and that starts no fight (a
    // lesson, a speech, an animal's nuzzle) scores 0 and is not recorded. Over vanilla's own defs this gives DeepTalk
    // and KindWords 3, Slight 4, Insult 4, Chitchat and BuildRapport 0, within one of the list.
    public static int InteractionDefault(InteractionFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        var opinion = Math.Abs(facts.Opinion) switch
        {
            >= 30 => 6,
            >= 15 => 4,
            >= 8 => 3,
            >= 4 => 2,
            _ => 0,
        };
        var mood = Math.Abs(facts.Mood) switch
        {
            >= 15 => 6,
            >= 8 => 4,
            >= 4 => 3,
            >= 2 => 2,
            _ => 0,
        };
        var severity = Math.Max(opinion, mood);
        if (facts.ChatLoop && severity > 0) severity--;
        if (facts.SocialFightChance > 0) severity = Math.Max(severity + 1, 4);
        return Math.Clamp(severity, 0, InteractionDefaultMax);
    }
    // A wild animal's death is recorded only when the colony did it (a hunt); other wild deaths are scenery.
    public static int Death(PawnStanding pawn, bool byColony) => pawn switch
    {
        PawnStanding.Colonist => 9,
        PawnStanding.Ward => 6,
        PawnStanding.ColonyAnimal => 6,
        PawnStanding.Stranger => 5,
        PawnStanding.HostileHumanlike => 4,
        PawnStanding.HostileOther => 2,
        PawnStanding.WildAnimal => byColony ? 2 : 0,
        _ => 0,
    };

    // A pawn carried off (EventPayload.CarriedOff): only by a carrier not of the colony that is hostile to it or of
    // another faction than the carried pawn (a rescue by the colony or by the pawn's own friendly people is not one), and
    // only a colonist (8: as grave as a death for the remarks' pacing, RemarkRules.SevereSeverity), a ward (5: a
    // prisoner, slave or guest) or a downed ally (5); anything else is 0.
    public static int CarriedOff(PawnStanding carried, bool downed, bool carrierOfColony, bool carrierHostile, bool sameFaction)
    {
        if (carrierOfColony || (!carrierHostile && sameFaction)) return 0;
        return carried switch
        {
            PawnStanding.Colonist => 8,
            PawnStanding.Ward => 5,
            PawnStanding.Stranger when downed => 5,
            _ => 0,
        };
    }

    public static int Downed(PawnStanding pawn) => pawn switch
    {
        PawnStanding.Colonist => 6,
        PawnStanding.Ward => 4,
        PawnStanding.ColonyAnimal => 3,
        PawnStanding.Stranger => 3,
        PawnStanding.HostileHumanlike => 3,
        PawnStanding.HostileOther => 1,
        _ => 0,
    };

    // Social fights are their own state; a break's intensity sets the rest, aggression adds one, and a state that
    // no break produces (forced or caused: manhunter, panic, a psycast) counts as major. Outside the colony a
    // state is two lower.
    public static int MentalState(string stateDef, BreakIntensity intensity, bool aggro, PawnStanding pawn)
    {
        ArgumentNullException.ThrowIfNull(stateDef);
        var byIntensity = intensity switch
        {
            BreakIntensity.Extreme => 7,
            BreakIntensity.Major or BreakIntensity.None => 5,
            _ => 3,
        };
        var severity = string.Equals(stateDef, "SocialFighting", StringComparison.Ordinal) ? 6 : byIntensity + (aggro ? 1 : 0);
        if (pawn is not (PawnStanding.Colonist or PawnStanding.Ward or PawnStanding.ColonyAnimal)) severity -= 2;
        return Math.Clamp(severity, 1, Max);
    }

    // Tales carry the game's own interest rating (TaleDef.baseInterest); the square root spreads it, 2 -> 3,
    // 4 -> 4, 6 -> 5, 9 and up -> TaleMax. Below TaleInterestThreshold a tale is trivia and not recorded.
    public static int Tale(string taleDef, float baseInterest)
    {
        ArgumentNullException.ThrowIfNull(taleDef);
        if (tales.TryGetValue(taleDef, out var listed)) return listed;
        return baseInterest < TaleInterestThreshold ? 0 : Math.Clamp((int)Math.Round(2 * Math.Sqrt(baseInterest), MidpointRounding.AwayFromZero), 1, TaleMax);
    }

    // A memory of at least ThoughtMoodThreshold mood points that is not routine: 8 -> 4, 15 -> 5, 20 -> 6, 30 -> 8,
    // 40 and more -> 10.
    public static int Thought(string thoughtDef, float moodOffset)
    {
        ArgumentNullException.ThrowIfNull(thoughtDef);
        var magnitude = Math.Abs(moodOffset);
        if (magnitude < ThoughtMoodThreshold || routineThoughts.Contains(thoughtDef)) return 0;
        return Math.Clamp(2 + (int)Math.Round(magnitude / 5, MidpointRounding.AwayFromZero), 1, Max);
    }
}
