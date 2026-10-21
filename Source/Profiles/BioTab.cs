using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace AICore.Profiles;

// Which text a pawn's backstory rows show: the part split from its origin for the slot when the pawn has one (the
// childhood text on the childhood row, the adulthood text on the adulthood row; a slot without a part keeps the game's
// text), the global setting is on and the pawn's own switch has not kept the game's text. Game thread (the Bio tab draws there).
public static class BioBackstory
{
    public static bool Showing(Pawn pawn)
    {
        ArgumentNullException.ThrowIfNull(pawn);
        return AICoreMod.Settings?.ShowBackstories != false
            && AICoreMod.Profiles is { } profiles
            && profiles.Origin(pawn.thingIDNumber) is { HasParts: true }
            && !profiles.ShowsVanilla(pawn.thingIDNumber);
    }

    // The origin's part for the slot this backstory fills in the pawn, or null to keep the game's text. On the
    // new-game screen the part is the one written there for the pawn's backstories as they stand (StartingStories).
    public static string? PartFor(BackstoryDef backstory, Pawn pawn)
    {
        ArgumentNullException.ThrowIfNull(backstory);
        ArgumentNullException.ThrowIfNull(pawn);
        if (pawn.story is not { } story) return null;
        var adulthood = ReferenceEquals(story.Adulthood, backstory);
        if (!adulthood && !ReferenceEquals(story.Childhood, backstory)) return null;
        if (StartingStories.Configuring)
            return AICoreMod.Settings?.ShowBackstories != false && AICoreMod.Starting?.Origin(pawn) is { } starting ? starting.For(adulthood) : null;
        if (!Showing(pawn)) return null;
        // the part shows as stored; one in another language than the game's is queued for its translation
        AICoreMod.Profiles?.Translations.Notice(pawn.thingIDNumber);
        return AICoreMod.Profiles?.Origin(pawn.thingIDNumber)?.For(adulthood);
    }

    // The backstory tooltip with its opening description swapped for the origin's part; the skill gains, the
    // disabled work and the rest the game lists after it stay. Text another mod rewrote is left alone.
    public static string Replace(string full, string vanilla, string part)
    {
        ArgumentNullException.ThrowIfNull(full);
        ArgumentNullException.ThrowIfNull(vanilla);
        ArgumentNullException.ThrowIfNull(part);
        return vanilla.Length > 0 && full.StartsWith(vanilla, StringComparison.Ordinal) ? part + full[vanilla.Length..] : full;
    }
}

// Where the Bio tab's switch goes: just after the first backstory row's title box (the game draws it at 90 px from the
// left section's edge, as wide as the title plus 10), kept inside the section and moved with its scroll, or nowhere
// when the scroll has carried the row out of view.
public static class BioToggleLayout
{
    public const float Size = 20f;
    public const float TitleX = 90f;
    public const float TitlePadding = 10f;
    public const float Gap = 4f;
    public const float RowHeight = 22f;

    public static Rect? Compute(Rect leftRect, float titleWidth, float scrollY)
    {
        var x = Math.Min(leftRect.x + TitleX + titleWidth + TitlePadding + Gap, leftRect.xMax - Size);
        var y = leftRect.y + ((RowHeight - Size) / 2f) - scrollY;
        return y < leftRect.y || y + Size > leftRect.yMax ? null : new Rect(x, y, Size, Size);
    }
}

// The backstory row's tooltip is the only caller of FullDescriptionFor in the game (CharacterCardUtility draws the
// Childhood and Adulthood rows with the title and puts this text in the tooltip), so swapping its opening here
// changes nothing else; the title stays the game's, so what the backstory implies for skills and work stays readable.
[PatchFeature("RWAI_FeatureBioTab")]
[HarmonyPatch(typeof(BackstoryDef), nameof(BackstoryDef.FullDescriptionFor))]
public static class BackstoryDef_FullDescriptionFor_Patch
{
    public static void Postfix(BackstoryDef __instance, Pawn p, ref TaggedString __result)
    {
        if (p is null || __instance is null || !UnityData.IsInMainThread) return;
        try
        {
            if (BioBackstory.PartFor(__instance, p) is not { } part) return;
            var vanilla = __instance.description.Formatted(p.Named("PAWN")).AdjustedFor(p).Resolve();
            __result = BioBackstory.Replace(__result.RawText, vanilla, part);
        }
        catch (Exception ex)
        {
            LogTool.Warning($"Profiles: the backstory text for {p.LabelShort} could not be swapped: {ex.Message}");
        }
    }
}

// The per-pawn switch beside the backstory rows: a small RimWorldAI icon, lit while the origin shows and dim while the
// game's own text does; a click stores the choice as the pawn's profile_view row. Drawn only for a pawn whose origin
// has been split for the Bio tab, while the global setting is on, in a running game. On the new-game screen the same
// place shows how the pawn's story there is coming along (StartingStoryMark).
[PatchFeature("RWAI_FeatureBioTab")]
[HarmonyPatch(typeof(CharacterCardUtility), "DoLeftSection")]
public static class CharacterCardUtility_DoLeftSection_Patch
{
    public static void Postfix(Rect leftRect, Pawn pawn)
    {
        if (pawn?.story is not { } story) return;
        if (StartingStories.Configuring)
        {
            StartingStoryMark.Draw(leftRect, pawn, story);
            return;
        }
        if (Current.ProgramState != ProgramState.Playing) return;
        if (AICoreMod.Settings?.ShowBackstories == false || AICoreMod.Profiles is not { } profiles) return;
        try
        {
            var id = pawn.thingIDNumber;
            if (profiles.Origin(id) is not { HasParts: true }) return;
            var first = story.Childhood ?? story.Adulthood;
            if (first is null) return;
            var font = Text.Font;
            Text.Font = GameFont.Small;
            var titleWidth = Text.CalcSize(first.TitleCapFor(pawn.gender)).x;
            Text.Font = font;
            if (BioToggleLayout.Compute(leftRect, titleWidth, CharacterCardUtility.leftRectScrollPos.y) is not { } rect) return;
            var vanilla = profiles.ShowsVanilla(id);
            var icon = StatusChip.Icon(vanilla ? ServerStatus.Offline : ServerStatus.Online);
            var tip = (vanilla ? "RWAI_BioShowingVanilla" : "RWAI_BioShowingOrigin").Translate();
            if (icon is not null && Widgets.ButtonImage(rect, icon, vanilla ? Color.gray : Color.white, GenUI.MouseoverColor, tooltip: tip))
                _ = profiles.SetVanilla(id, !vanilla);
        }
        catch (Exception ex)
        {
            LogTool.Warning($"Profiles: the Bio tab switch failed: {ex.Message}");
        }
    }
}
