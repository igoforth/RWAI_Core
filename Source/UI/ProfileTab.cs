using AICore.Profiles;
using RimWorld;
using UnityEngine;
using Verse;

namespace AICore;

// Where the profile tab's parts go for a given content rect: the pawn's name, the line that says who wrote the
// profile and when, the scrolled text filling the middle, and one button at the bottom right.
public sealed record ProfileTabLayout(Rect Title, Rect Status, Rect Body, Rect Button)
{
    public const float TitleHeight = 32f;
    public const float StatusHeight = 24f;
    public const float Gap = 8f;

    public static ProfileTabLayout Compute(Rect inRect)
    {
        Rect title = new(inRect.x, inRect.y, inRect.width, TitleHeight);
        Rect status = new(inRect.x, title.yMax, inRect.width, StatusHeight);
        Rect button = new(inRect.xMax - NoticeLayout.ButtonWidth, inRect.yMax - NoticeLayout.ButtonHeight, NoticeLayout.ButtonWidth, NoticeLayout.ButtonHeight);
        var bodyTop = status.yMax + Gap;
        Rect body = new(inRect.x, bodyTop, inRect.width, Math.Max(0f, button.y - Gap - bodyTop));
        return new ProfileTabLayout(title, status, body, button);
    }
}

// The Profile tab on every humanlike pawn and its corpse: the pawn's current profile as the ledger holds it, who
// wrote it and when, and an Edit button that opens the editor; without a profile, a plain note and a Write button.
// It reads through the session's write-through cache, so a just-saved edit shows at once.
public sealed class ITab_Profile : ITab
{
    public const float Width = 520f;
    public const float Height = 460f;
    public const float Margin = 17f;

    private Vector2 scroll;

    public ITab_Profile()
    {
        labelKey = "RWAI_ProfileTab";
        size = new Vector2(Width, Height);
    }

    private Pawn? Shown => SelPawn ?? (SelThing as Corpse)?.InnerPawn;

    public override bool IsVisible => Shown is { RaceProps.Humanlike: true } && AICoreMod.Profiles is not null;

    public override void FillTab()
    {
        if (Shown is not { } pawn || AICoreMod.Profiles is not { } profiles) return;
        var layout = ProfileTabLayout.Compute(new Rect(0f, 0f, size.x, size.y).ContractedBy(Margin));
        var name = pawn.Name?.ToStringFull ?? pawn.LabelCap;
        var row = profiles.Read(pawn.thingIDNumber);

        var font = Text.Font;
        Text.Font = GameFont.Medium;
        Widgets.Label(layout.Title, name);
        Text.Font = GameFont.Small;
        GUI.color = Color.gray;
        Widgets.Label(layout.Status, row is null ? "RWAI_ProfileNone".Translate(name).ToString() : StatusLine(row));
        GUI.color = Color.white;

        var body = row?.Text ?? "RWAI_ProfileNoneHint".Translate().ToString();
        var width = layout.Body.width - 16f;
        Rect view = new(0f, 0f, width, Text.CalcHeight(body, width));
        Widgets.BeginScrollView(layout.Body, ref scroll, view);
        Widgets.Label(view, body);
        Widgets.EndScrollView();

        if (Widgets.ButtonText(layout.Button, (row is null ? "RWAI_ProfileWrite" : "RWAI_ProfileEdit").Translate()))
            Find.WindowStack.Add(new ProfileEditor(pawn.thingIDNumber, name, row?.Text ?? ""));
        Text.Font = font;
    }

    public static string StatusLine(ProfileRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        var when = GameTime.Ago(Math.Max(0, Find.TickManager.TicksGame - row.Tick));
        return (row.Source == ProfileSource.Player ? "RWAI_ProfileByPlayer" : "RWAI_ProfileByStoryteller").Translate(when);
    }
}

// The editor: a scrolled text area with the profile, Save and Cancel. Save writes the text as a new profile row
// with the player as its source; Cancel and Escape drop the edit.
public sealed class ProfileEditor(int pawn, string name, string text) : Window
{
    private string text = text;
    private Vector2 scroll;

    public override Vector2 InitialSize => new(600f, 520f);

    public override void PreOpen()
    {
        base.PreOpen();
        layer = WindowLayer.Dialog;
        absorbInputAroundWindow = true;
        forcePause = true;
        doCloseX = false;
        closeOnCancel = true;
        closeOnAccept = false;
    }

    public override void DoWindowContents(Rect inRect)
    {
        var layout = NoticeLayout.Compute(inRect, null, hasTitle: true, 0f, ["", ""], _ => 0f);
        var font = Text.Font;
        Text.Font = GameFont.Medium;
        Widgets.Label(layout.Title, "RWAI_ProfileEditTitle".Translate(name));
        Text.Font = GameFont.Small;

        var width = layout.Body.width - 16f;
        Rect view = new(0f, 0f, width, Math.Max(layout.Body.height, Text.CalcHeight(text, width) + 30f));
        Widgets.BeginScrollView(layout.Body, ref scroll, view);
        text = Widgets.TextArea(view, text);
        Widgets.EndScrollView();

        var canSave = AICoreMod.Profiles?.Session is not null;
        if (Widgets.ButtonText(layout.Buttons[0], "RWAI_ProfileSave".Translate(), active: canSave))
        {
            _ = AICoreMod.Profiles?.Write(pawn, text, ProfileSource.Player);
            Close();
        }
        if (Widgets.ButtonText(layout.Buttons[1], "RWAI_Cancel".Translate())) Close();
        if (!canSave)
        {
            GUI.color = Color.gray;
            Widgets.Label(new Rect(inRect.x, layout.Buttons[0].y - 24f, inRect.width, 24f), "RWAI_ProfileUnavailable".Translate());
            GUI.color = Color.white;
        }
        Text.Font = font;
    }
}

// Adds the Profile tab to every humanlike race and its corpse in code, after the defs have resolved their tabs, so
// races that replace the inherited tab list are covered too.
[StaticConstructorOnStartup]
public static class ProfileTabs
{
    static ProfileTabs() => Install(DefDatabase<ThingDef>.AllDefsListForReading);

    public static int Install(IEnumerable<ThingDef> defs)
    {
        ArgumentNullException.ThrowIfNull(defs);
        var added = 0;
        foreach (var def in defs)
        {
            if (def.race?.Humanlike != true) continue;
            if (Add(def)) added++;
            if (def.race.corpseDef is { } corpse && Add(corpse)) added++;
        }
        LogTool.Debug($"Profile tab added to {added} defs");
        return added;
    }

    private static bool Add(ThingDef def)
    {
        def.inspectorTabs ??= [];
        if (def.inspectorTabs.Contains(typeof(ITab_Profile))) return false;
        def.inspectorTabs.Add(typeof(ITab_Profile));
        def.inspectorTabsResolved ??= [];
        def.inspectorTabsResolved.Add(InspectTabManager.GetSharedInstance(typeof(ITab_Profile)));
        return true;
    }
}
