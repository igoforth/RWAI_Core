using System.Reflection;
using System.Reflection.Emit;
using AICore.Diagnostics;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace AICore;

// The status chip in the bottom-right corner of the main menu.
//
[PatchFeature("RWAI_FeatureWelcome")]
[HarmonyPatch(typeof(MainMenuDrawer), nameof(MainMenuDrawer.MainMenuOnGUI))]
public static class MainMenuDrawer_MainMenuOnGUI_Patch
{
    public static void Postfix()
    {
        if (AICoreMod.Settings is { } settings && AICoreMod.Runtime is { } runtime && AICoreMod.ChatGptAccount is { } account)
            Welcome.ShowIfNeeded(settings, runtime, account);
        StatusChip.DrawMainMenu();
    }
}

// The chip in the play screen's controls column, below the play settings row. GlobalControlsOnGUI keeps the column's
// running top edge in a local (num2) that it lowers by 4 after the winter shadow and hands to DoPlaySettings by
// reference; the transpiler finds that `num2 -= 4f` and the DoPlaySettings call loading the same local's address, and
// inserts the chip (and the same 4-pixel gap) right after the decrement. When another mod has changed the method so the
// pattern is not there, the method is left as it is and the postfix draws the chip at a fixed place beside the column
// instead (StatusChipLayout.FallbackRect), so the chip is never lost.
[PatchFeature("RWAI_FeatureStatusChip")]
[HarmonyPatch(typeof(GlobalControls), nameof(GlobalControls.GlobalControlsOnGUI))]
public static class GlobalControls_GlobalControlsOnGUI_Patch
{
    private static readonly MethodInfo drawShadow = AccessTools.Method(typeof(GenUI), nameof(GenUI.DrawTextWinterShadow));
    private static readonly MethodInfo doPlaySettings = AccessTools.Method(typeof(GlobalControlsUtility), nameof(GlobalControlsUtility.DoPlaySettings));
    private static readonly MethodInfo drawChip = AccessTools.Method(typeof(GlobalControls_GlobalControlsOnGUI_Patch), nameof(DrawChip));

    // Whether the transpiler placed the chip in the column; false sends the postfix to draw it.
    public static bool InColumn { get; private set; }

    public static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        List<CodeInstruction> codes = [.. instructions];
        InColumn = false;
        if (drawShadow is null || doPlaySettings is null || drawChip is null) return Fallback(codes, "a method it calls is missing");
        var matcher = new CodeMatcher(codes).MatchEndForward(
            new CodeMatch(i => i.Calls(drawShadow)),
            new CodeMatch(i => i.IsLdloc()),
            new CodeMatch(i => i.opcode == OpCodes.Ldc_R4),
            new CodeMatch(OpCodes.Sub),
            new CodeMatch(i => i.IsStloc()));
        if (matcher.IsInvalid) return Fallback(codes, "the gap after the winter shadow is not there");
        var store = matcher.Pos;
        var local = matcher.Instruction.LocalIndex();
        var decrement = codes.GetRange(store - 3, 4).Select(c => c.Clone()).ToList();
        var call = codes.FindIndex(store, c => c.Calls(doPlaySettings));
        if (call < 1 || (codes[call - 1].opcode != OpCodes.Ldloca_S && codes[call - 1].opcode != OpCodes.Ldloca))
            return Fallback(codes, "DoPlaySettings does not take the column's top edge");
        if (codes[call - 1].LocalIndex() != local || decrement[0].LocalIndex() != local)
            return Fallback(codes, "DoPlaySettings takes another local than the gap lowers");
        // ldloca num2; call DrawChip(ref num2); then num2 -= 4f again, cloned from the game's own decrement
        List<CodeInstruction> inserted = [new(codes[call - 1].opcode, codes[call - 1].operand), new(OpCodes.Call, drawChip), .. decrement];
        codes.InsertRange(store + 1, inserted);
        InColumn = true;
        var from = Math.Max(0, store - 4);
        DevLog.UI.Trace($"GlobalControlsOnGUI around the chip call:\n{string.Join('\n', codes.GetRange(from, Math.Min(15, codes.Count - from)))}");
        return codes;
    }

    // Drawn only while the transpiler could not place the chip, and only on the events the column itself draws on.
    public static void Postfix()
    {
        if (InColumn || Event.current.type == EventType.Layout) return;
        StatusChip.DrawFallback();
    }

    private static List<CodeInstruction> Fallback(List<CodeInstruction> codes, string reason)
    {
        LogTool.Warning($"The server badge could not be placed in the play screen's controls column ({reason}; another mod may change GlobalControls.GlobalControlsOnGUI); it is drawn beside the column instead");
        return codes;
    }

    private static void DrawChip(ref float num2) => StatusChip.DrawPlayScreen(ref num2);
}

// Every save goes through SaveGame (manual, autosave, permadeath). The file name is held for the duration so the
// ledger's save point, taken in GameComponent_RWAI.ExposeData while the file is written, can record it.
//
[PatchFeature("RWAI_FeatureSaveNames")]
[HarmonyPatch(typeof(GameDataSaveLoader), nameof(GameDataSaveLoader.SaveGame))]
public static class GameDataSaveLoader_SaveGame_Patch
{
    public static void Prefix(string fileName)
    {
        if (AICoreMod.Ledger is { } ledger) ledger.PendingSaveName = fileName;
    }

    public static void Finalizer()
    {
        if (AICoreMod.Ledger is { } ledger) ledger.PendingSaveName = null;
    }
}

// anything that requires the map to be defined that we update on periodically
//
[PatchFeature("RWAI_FeatureBackground")]
[HarmonyPatch(typeof(UIRoot), nameof(UIRoot.UIRootUpdate))]
public static class UIRoot_UIRootUpdate_Patch
{
    // Dictionary to keep our tasks
    private static readonly Dictionary<string, UpdateTaskTime> updateTasks =
        new(StringComparer.Ordinal)
        {
            { "UpdateLanguage", new UpdateTaskTime(() => 5.0f, RefreshLanguage, true, Time.realtimeSinceStartup) },
            { "LedgerIdle", new UpdateTaskTime(() => 5.0f, LedgerIdle.Task, false, Time.realtimeSinceStartup) },
            // the current names stored text is rendered with (GameNames); before the jobs, which read them
            { "Names", new UpdateTaskTime(() => 2.0f, Profiles.GameNames.Refresh, true, Time.realtimeSinceStartup) },
            { "Consolidation", new UpdateTaskTime(() => 2.0f, () => AICoreMod.Consolidator?.Tick(), false, Time.realtimeSinceStartup) },
            { "Profiles", new UpdateTaskTime(() => 2.0f, () =>
                {
                    AICoreMod.Starting?.Idle();
                    AICoreMod.Profiles?.Tick();
                }, false, Time.realtimeSinceStartup) },
            // stored texts in another language than the game's, carried into it quietly while the job client is idle
            { "Translations", new UpdateTaskTime(() => 2.0f, () => AICoreMod.Profiles?.Translations.Tick(), false, Time.realtimeSinceStartup) },
            // a sign-in or Claude Code setup asked for by the welcome begins once that server is up, whether or not the
            // settings page is open
            { "SignIn", new UpdateTaskTime(() => 0.5f, PumpSignIn, false, Time.realtimeSinceStartup) },
        };

    // The status chip's text is translated when a state is published, so a language change words it again.
    private static void RefreshLanguage()
    {
        var before = UpdateLanguage.ActiveLanguage;
        UpdateLanguage.Refresh();
        if (UpdateLanguage.ActiveLanguage != before) AICoreMod.Runtime?.RefreshSnapshot();
    }

    private static void PumpSignIn()
    {
        if (AICoreMod.Runtime is not { } runtime) return;
        AICoreMod.ChatGptAccount?.Pump(runtime.State);
        AICoreMod.ClaudeCodeAccount?.Pump(runtime.State);
    }

    public static void Postfix()
    {
        // The feed stamps every record with the game thread and the tick; this runs on that thread each frame.
        if (DevLog.MainThreadId < 0) DevLog.MainThreadId = Environment.CurrentManagedThreadId;
        DevLog.Tick = Current.Game?.tickManager?.TicksGame ?? -1;
        GameThread.Drain();

        float currentTime = Time.realtimeSinceStartup;

        foreach (UpdateTaskTime task in updateTasks.Values)
        {
            if (currentTime >= task.NextUpdateTime)
            {
                task.NextUpdateTime = currentTime + task.UpdateIntervalFunc();
                task.Action();
            }
        }
    }
}
