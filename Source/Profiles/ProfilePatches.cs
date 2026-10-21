using AICore.Profiles;
using HarmonyLib;
using RimWorld;
using Verse;

namespace AICore.Profiles;

// The game's own "related to your colonist" check runs for every group that arrives or is met (raids, visitors,
// traders, travelers, quest arrivals, settlements the colony visits), so its postfix sees each newcomer once: it
// records where and how the player first met each one (EncounterRecorder), then offers them to the backlog.
[PatchFeature("RWAI_FeatureProfiles")]
[HarmonyPatch(typeof(PawnRelationUtility), nameof(PawnRelationUtility.Notify_PawnsSeenByPlayer))]
[HarmonyPatch([typeof(IEnumerable<Pawn>), typeof(string), typeof(bool), typeof(bool)], [ArgumentType.Normal, ArgumentType.Out, ArgumentType.Normal, ArgumentType.Normal])]
public static class PawnRelationUtility_Notify_PawnsSeenByPlayer_Patch
{
    public static void Postfix(IEnumerable<Pawn> seenPawns)
    {
        if (Current.ProgramState != ProgramState.Playing || AICoreMod.Profiles is not { } profiles || seenPawns is null) return;
        try
        {
            List<Pawn> pawns = [.. seenPawns];
            // the encounter is written on the game thread, inside the scope that showed the pawns when there is one; a
            // long event that shows pawns from a worker thread loses its scope, and the lingering how stands in
            if (UnityData.IsInMainThread) profiles.Encounters.Seen(pawns);
            else _ = GameThread.Perform(() => profiles.Encounters.Seen(pawns));
            profiles.OfferAll(pawns.Where(p => p is not null && p.Faction?.IsPlayer != true), ProfileTrigger.Arrived);
        }
        catch (Exception ex)
        {
            LogTool.Warning($"Profiles: the arrival hook failed: {ex.Message}");
        }
    }
}

// The scopes an encounter can belong to (EncounterRecorder): every incident, and every signal a quest that is not yet
// history hears (its parts bring pawns, send letters and drop pods inside the signal). Each opens in a prefix and closes
// in a finalizer, so a throw inside the game's code still closes it.
[PatchFeature("RWAI_FeatureProfiles")]
[HarmonyPatch(typeof(IncidentWorker), nameof(IncidentWorker.TryExecute))]
public static class IncidentWorker_TryExecute_Encounter_Patch
{
    public static void Prefix(IncidentWorker __instance, IncidentParms parms, out bool __state)
    {
        __state = EncounterRecorder.Capturing && AICoreMod.Profiles is not null && __instance?.def is not null && parms is not null;
        if (__state) AICoreMod.Profiles!.Encounters.EnterIncident(__instance!.def, parms!);
    }

    public static void Finalizer(bool __state)
    {
        if (__state) AICoreMod.Profiles?.Encounters.Exit();
    }
}

[PatchFeature("RWAI_FeatureProfiles")]
[HarmonyPatch(typeof(Quest), nameof(Quest.Notify_SignalReceived))]
public static class Quest_Notify_SignalReceived_Encounter_Patch
{
    public static void Prefix(Quest __instance, out bool __state)
    {
        __state = EncounterRecorder.Capturing && AICoreMod.Profiles is not null && __instance is { Historical: false };
        if (__state) AICoreMod.Profiles!.Encounters.EnterQuest(__instance);
    }

    public static void Finalizer(bool __state)
    {
        if (__state) AICoreMod.Profiles?.Encounters.Exit();
    }
}

// Runs after every game component's FinalizeInit, so the ledger session is open. A game started from the scenario
// entry (never a load) keeps the origins written on the new-game screen, seeds the colony profile and queues its
// starting colonists.
//
[PatchFeature("RWAI_FeatureProfiles")]
[HarmonyPatch(typeof(Game), nameof(Game.FinalizeInit))]
public static class Game_FinalizeInit_Patch
{
    public static void Postfix()
    {
        if (AICoreMod.Profiles is not { } profiles) return;
        try
        {
            if (Find.GameInitData?.startedFromEntry == true) profiles.GameStarted(AICoreMod.Starting);
            else
            {
                AICoreMod.Starting?.Forget();
                profiles.Reseed();
            }
        }
        catch (Exception ex)
        {
            LogTool.Warning($"Profiles: game start hook failed: {ex.Message}");
        }
    }
}
