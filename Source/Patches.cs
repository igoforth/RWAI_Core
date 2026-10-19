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

// Transpile our fancy gui into the bottom right
//
[HarmonyPatch(typeof(GlobalControls), nameof(GlobalControls.GlobalControlsOnGUI))]
public static class GlobalControls_GlobalControlsOnGUI_Patch
{
    private static readonly MethodInfo m_GenUI_DrawTextWinterShadow = AccessTools.Method(
        typeof(GenUI),
        nameof(GenUI.DrawTextWinterShadow)
    );
    private static readonly MethodInfo m_GlobalControlsUtility_DoPlaySettings = AccessTools.Method(
        typeof(GlobalControlsUtility),
        nameof(GlobalControlsUtility.DoPlaySettings)
    );
    private static readonly MethodInfo m_PlayGUIServerStatusPatch = AccessTools.Method(
        typeof(GlobalControls_GlobalControlsOnGUI_Patch),
        nameof(PlayGUIServerStatusPatch)
    );

    public static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        List<CodeInstruction> codes = [.. instructions];

        // first find `GenUI.DrawTextWinterShadow`
        // then insert after `stloc.1`
        if (
            m_GenUI_DrawTextWinterShadow is null
            || m_PlayGUIServerStatusPatch is null
            || m_GlobalControlsUtility_DoPlaySettings is null
        )
        {
            goto transpiler_error;
        }

        int i = codes.FindIndex(instruction => instruction.Calls(m_GenUI_DrawTextWinterShadow));
        if (i == -1)
        {
            goto transpiler_error;
        }

        int j = codes.FindIndex(i, instruction => instruction.opcode == OpCodes.Stloc_1);
        if (j == -1)
        {
            goto transpiler_error;
        }

        if (j - i != 4)
        {
            goto transpiler_error;
        }

        int k = codes.FindIndex(instruction =>
            instruction.Calls(m_GlobalControlsUtility_DoPlaySettings)
        );
        if (k == -1)
        {
            goto transpiler_error;
        }

        // assert num2 -= 4;
        IEnumerable<CodeInstruction>? gadget_ScreenHeightDecrement =
            (
                new[]
                {
                    OpCodes.Ldloc,
                    OpCodes.Ldloc_0,
                    OpCodes.Ldloc_1,
                    OpCodes.Ldloc_2,
                    OpCodes.Ldloc_3,
                }.Contains(codes[i + 1].opcode)
                && codes[i + 2].opcode == OpCodes.Ldc_R4
                && codes[i + 3].opcode == OpCodes.Sub
                && new[]
                {
                    OpCodes.Stloc,
                    OpCodes.Stloc_0,
                    OpCodes.Stloc_1,
                    OpCodes.Stloc_2,
                    OpCodes.Stloc_3,
                }.Contains(codes[i + 4].opcode)
            )
                ?
                [
                    codes[i + 1].Clone(),
                    codes[i + 2].Clone(),
                    codes[i + 3].Clone(),
                    codes[i + 4].Clone(),
                ]
                : null;
        if (gadget_ScreenHeightDecrement is null)
        {
            goto transpiler_error;
        }

        // assert num2 is last arg of DoPlaySettings
        IEnumerable<CodeInstruction>? gadget_ScreenHeightReference =
            (codes[k - 1].opcode == OpCodes.Ldloca_S) ? [codes[k - 1].Clone()] : null;
        if (gadget_ScreenHeightReference is null)
        {
            goto transpiler_error;
        }

        // ldloca.s  V_1	// load address of local 1 (as arg)
        // call      void AICore.GlobalControls_GlobalControlsOnGUI_Patch::PlayGUIServerStatusPatch(float32&)
        // ldloc.1		    // load local 1
        // ldc.r4    4	    // load immediate 4
        // sub		        // subtract
        // stloc.1		    // store local 1
        IEnumerable<CodeInstruction> newInstructions = gadget_ScreenHeightReference
            .Concat([new CodeInstruction(OpCodes.Call, m_PlayGUIServerStatusPatch)])
            .Concat(gadget_ScreenHeightDecrement);

        // Insert new instructions after the found index `j`
        codes.InsertRange(j + 1, newInstructions);

        DevLog.UI.Trace($"GlobalControlsOnGUI around the chip call:\n{string.Join('\n', codes.GetRange(i, 15))}");

    transpiler_return:
        return codes.AsEnumerable();

    transpiler_error:
        LogTool.Error(
            $"Cannot find {m_GenUI_DrawTextWinterShadow} in GlobalControls.GlobalControlsOnGUI!"
        );
        goto transpiler_return;
    }

    private static void PlayGUIServerStatusPatch(ref float num2) => StatusChip.DrawPlayScreen(ref num2);
}

// Every save goes through SaveGame (manual, autosave, permadeath). The file name is held for the duration so the
// ledger's save point, taken in GameComponent_RWAI.ExposeData while the file is written, can record it.
//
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
            { "Profiles", new UpdateTaskTime(() => 2.0f, () => AICoreMod.Profiles?.Tick(), false, Time.realtimeSinceStartup) },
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
