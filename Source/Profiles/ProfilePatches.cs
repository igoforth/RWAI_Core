using AICore.Profiles;
using HarmonyLib;
using RimWorld;
using Verse;

namespace AICore.Profiles;

// The game's own "related to your colonist" check runs for every group that arrives or is met (raids, visitors,
// traders, travelers, quest arrivals, settlements the colony visits), so its postfix sees each newcomer once.
//
[HarmonyPatch(typeof(PawnRelationUtility), nameof(PawnRelationUtility.Notify_PawnsSeenByPlayer))]
[HarmonyPatch([typeof(IEnumerable<Pawn>), typeof(string), typeof(bool), typeof(bool)], [ArgumentType.Normal, ArgumentType.Out, ArgumentType.Normal, ArgumentType.Normal])]
public static class PawnRelationUtility_Notify_PawnsSeenByPlayer_Patch
{
    public static void Postfix(IEnumerable<Pawn> seenPawns)
    {
        if (Current.ProgramState != ProgramState.Playing || AICoreMod.Profiles is not { } profiles) return;
        try
        {
            profiles.OfferAll(seenPawns.Where(p => p is not null && p.Faction?.IsPlayer != true), ProfileTrigger.Arrived);
        }
        catch (Exception ex)
        {
            LogTool.Warning($"Profiles: the arrival hook failed: {ex.Message}");
        }
    }
}

// Runs after every game component's FinalizeInit, so the ledger session is open. A game started from the scenario
// entry (never a load) seeds the colony profile and queues its starting colonists.
//
[HarmonyPatch(typeof(Game), nameof(Game.FinalizeInit))]
public static class Game_FinalizeInit_Patch
{
    public static void Postfix()
    {
        if (AICoreMod.Profiles is not { } profiles) return;
        try
        {
            if (Find.GameInitData?.startedFromEntry == true) profiles.GameStarted();
            else profiles.Reseed();
        }
        catch (Exception ex)
        {
            LogTool.Warning($"Profiles: game start hook failed: {ex.Message}");
        }
    }
}
