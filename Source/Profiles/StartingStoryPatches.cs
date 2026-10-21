using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace AICore.Profiles;

// The new-game screen's story mark, with no drawing.
public static class StartingStoryLayout
{
    // The busy icon's alpha while a story is being written: a slow pulse between 0.35 and 1.
    public static float Pulse(float seconds) => 0.35f + (0.65f * Math.Abs(MathF.Sin(seconds * 2.5f)));
}

// The selected pawn's story beside its backstory rows on its character card, where the Bio tab's switch goes in a game:
// the icon alone, pulsing while the story is written, lit once it is, the error icon (click to try again) when it failed.
public static class StartingStoryMark
{
    public static void Draw(Rect leftRect, Pawn pawn, Pawn_StoryTracker story)
    {
        ArgumentNullException.ThrowIfNull(pawn);
        ArgumentNullException.ThrowIfNull(story);
        if (AICoreMod.Settings?.ShowBackstories == false || AICoreMod.Starting is not { } starting || starting.StoryOf(pawn) is not { } written) return;
        if (written.Phase == StartingPhase.Waiting && !starting.Writable) return;
        try
        {
            var first = story.Childhood ?? story.Adulthood;
            if (first is null) return;
            var font = Text.Font;
            Text.Font = GameFont.Small;
            var titleWidth = Text.CalcSize(first.TitleCapFor(pawn.gender)).x;
            Text.Font = font;
            if (BioToggleLayout.Compute(leftRect, titleWidth, CharacterCardUtility.leftRectScrollPos.y) is not { } rect) return;
            var status = written.Phase switch
            {
                StartingPhase.Ready => ServerStatus.Online,
                StartingPhase.Failed => ServerStatus.Error,
                _ => ServerStatus.Busy,
            };
            if (StatusChip.Icon(status) is not { } icon) return;
            var color = GUI.color;
            if (status == ServerStatus.Busy) GUI.color = new Color(color.r, color.g, color.b, StartingStoryLayout.Pulse(Time.realtimeSinceStartup));
            GUI.DrawTexture(rect, icon);
            GUI.color = color;
            var data = Find.GameInitData;
            if (Mouse.IsOver(rect)) TooltipHandler.TipRegion(rect, Tip(starting, pawn, written, data?.startingPawnCount ?? 0));
            if (written.Phase == StartingPhase.Failed && Widgets.ButtonInvisible(rect)) starting.Retry(pawn);
        }
        catch (Exception ex)
        {
            LogTool.Warning($"Starting stories: the backstory mark failed: {ex.Message}");
        }
    }

    // The story as written (or what is happening to it), then what the screen does with stories and how many of the
    // starting pawns' stories are written.
    public static string Tip(StartingStories starting, Pawn pawn, StartingStory story, int startingCount)
    {
        ArgumentNullException.ThrowIfNull(starting);
        ArgumentNullException.ThrowIfNull(pawn);
        ArgumentNullException.ThrowIfNull(story);
        var name = pawn.LabelShort;
        var head = story.Phase switch
        {
            StartingPhase.Ready => starting.Origin(pawn)?.Text ?? "",
            StartingPhase.Failed => "RWAI_StartingFailedTip".Translate(name).Resolve(),
            _ => "RWAI_StartingWriting".Translate(name).Resolve(),
        };
        var pawns = Find.GameInitData?.startingAndOptionalPawns ?? [];
        var ready = pawns.Take(Math.Max(0, startingCount)).Count(p => p is not null && starting.StoryOf(p)?.Phase == StartingPhase.Ready);
        var total = pawns.Take(Math.Max(0, startingCount)).Count(p => p is not null && ProfileService.Eligible(p));
        var about = "RWAI_StartingTip".Translate(ready, total).Resolve();
        return head.Length == 0 ? about : head + "\n\n" + about;
    }
}

// The new-game screen's character page: each frame hands the listed pawns and the selected one to StartingStories,
// which writes their stories.
[PatchFeature("RWAI_FeatureStartingStories")]
[HarmonyPatch(typeof(Page_ConfigureStartingPawns), nameof(Page_ConfigureStartingPawns.DoWindowContents))]
public static class Page_ConfigureStartingPawns_DoWindowContents_Patch
{
    private static bool failed;

    public static void Postfix(Page_ConfigureStartingPawns __instance)
    {
        if (AICoreMod.Starting is not { } starting || __instance is null || !StartingStories.Configuring) return;
        try
        {
            var data = Find.GameInitData;
            var pawns = data.startingAndOptionalPawns;
            var index = __instance.curPawnIndex;
            var selected = index >= 0 && index < pawns.Count ? pawns[index] : null;
            starting.Update(pawns, data.startingPawnCount, selected);
        }
        catch (Exception ex)
        {
            if (failed) return;
            failed = true;
            LogTool.Error($"Starting stories: the new-game screen hook failed and is skipped where it fails again: {ex}");
        }
    }
}
