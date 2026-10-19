using AICore.Ledger;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace AICore.Perception;

// The game side of the perception hooks: reads pawns, defs and targets on the game thread and turns them into the
// plain values an EventEnvelope carries. Nothing here keeps a game object past the call.
internal static class Capture
{
    // Letters can run to paragraphs; the payload keeps the opening, which names what happened.
    public const int MaxTextLength = 400;

    // Pawns named by a letter's or message's look targets, at most this many.
    public const int MaxLookPawns = 8;

    // Hooks record only while a game is being played: world generation, map generation and loading also create
    // pawns, tales and memories, and none of that is something the colony lived through.
    // The game thread only: a save runs ExposeData on a long-event worker, and nothing here is synchronized.
    public static bool Recording => Current.ProgramState == ProgramState.Playing && AICoreMod.Events is not null && UnityData.IsInMainThread;

    // For a prefix: opens the scope when recording and says whether it did, for the finalizer to close.
    public static bool Enter(CaptureScope scope)
    {
        if (!Recording) return false;
        AICoreMod.Events!.Enter(scope);
        return true;
    }

    public static void Exit(CaptureScope scope, bool entered)
    {
        if (entered) AICoreMod.Events?.Exit(scope);
    }

    public static long Tick => Find.TickManager.TicksGame;

    public static PawnRef Ref(Pawn pawn) =>
        new(pawn.thingIDNumber, pawn.LabelShort, pawn.gender == Gender.None ? null : pawn.gender.GetLabel(), Profiles.GameNames.Named(pawn) ? null : true);

    public static PawnRef? RefOrNull(Pawn? pawn) => pawn is null ? null : Ref(pawn);

    public static PawnStanding Standing(Pawn pawn)
    {
        var player = Faction.OfPlayer;
        if (pawn.IsFreeColonist) return PawnStanding.Colonist;
        if (pawn.IsPrisonerOfColony || pawn.IsSlaveOfColony || pawn.HostFaction == player) return PawnStanding.Ward;
        if (pawn.Faction == player) return pawn.RaceProps.Humanlike ? PawnStanding.Colonist : PawnStanding.ColonyAnimal;
        if (pawn.HostileTo(player)) return pawn.RaceProps.Humanlike ? PawnStanding.HostileHumanlike : PawnStanding.HostileOther;
        return pawn.RaceProps.Humanlike ? PawnStanding.Stranger : PawnStanding.WildAnimal;
    }

    public static bool OfColony(PawnStanding standing) => standing is PawnStanding.Colonist or PawnStanding.Ward or PawnStanding.ColonyAnimal;

    // Somewhere the colony could know about it: on a map, in a caravan, or one of the colony's own.
    public static bool Present(Pawn pawn) => pawn.MapHeld is not null || pawn.IsCaravanMember() || pawn.Faction == Faction.OfPlayer;

    public static string? Clip(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var plain = text.StripTags().Trim();
        return plain.Length <= MaxTextLength ? plain : plain[..MaxTextLength].TrimEnd() + "...";
    }

    public static List<EventPawn> LookPawns(LookTargets? targets)
    {
        var found = new List<EventPawn>();
        if (targets?.targets is not { } list) return found;
        foreach (var target in list)
        {
            // a death letter points at the corpse
            var pawn = target.Thing switch
            {
                Pawn alive => alive,
                Corpse corpse => corpse.InnerPawn,
                _ => null,
            };
            if (pawn is null || found.Exists(p => p.Pawn == pawn.thingIDNumber)) continue;
            found.Add(new EventPawn(pawn.thingIDNumber, PawnRole.Subject));
            if (found.Count == MaxLookPawns) break;
        }
        return found;
    }

    public static LetterUrgency Urgency(LetterDef? def) => def?.pauseMode switch
    {
        AutomaticPauseMode.MajorThreat => LetterUrgency.MajorThreat,
        AutomaticPauseMode.AnyThreat => LetterUrgency.AnyThreat,
        AutomaticPauseMode.Never => LetterUrgency.Never,
        _ => LetterUrgency.AnyLetter,
    };

    // The rule packs an interaction's log entry carries as its outcome, without the Sentence_ prefix.
    public static List<string>? Outcomes(List<RulePackDef>? packs)
    {
        if (packs is null || packs.Count == 0) return null;
        return [.. packs.Where(p => p is not null).Select(p => p.defName.StartsWith("Sentence_", StringComparison.Ordinal) ? p.defName["Sentence_".Length..] : p.defName)];
    }

    // The strongest break that leads to this state; None for states no break produces.
    public static BreakIntensity Intensity(MentalStateDef state)
    {
        var strongest = MentalBreakIntensity.None;
        foreach (var breakDef in DefDatabase<MentalBreakDef>.AllDefsListForReading)
        {
            if (breakDef.mentalState == state && breakDef.intensity > strongest) strongest = breakDef.intensity;
        }
        return strongest switch
        {
            MentalBreakIntensity.Extreme => BreakIntensity.Extreme,
            MentalBreakIntensity.Major => BreakIntensity.Major,
            MentalBreakIntensity.Minor => BreakIntensity.Minor,
            _ => BreakIntensity.None,
        };
    }

    // Runs one hook's capture; a failure is reported once per hook and never reaches the game's own code.
    public static void Run(string hook, Action capture)
    {
        if (!Recording) return;
        try
        {
            capture();
        }
        catch (Exception ex)
        {
            AICoreMod.Events?.Fault(hook, ex);
        }
    }
}
