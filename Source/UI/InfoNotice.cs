using RimWorld;
using UnityEngine;
using Verse;
using Verse.Sound;

namespace AICore;

// A read-only card: title, description, Close. Opened from the game's own info icon placed next to the
// thing it explains, so settings can carry explanations without crowding the page.
public sealed class InfoNotice(string title, string body) : Notice
{
    public const float IconSize = 19f;

    public override Vector2 InitialSize => new(480f, 320f);
    protected override string? Title { get; } = title;
    protected override string Body { get; } = body;
    protected override IReadOnlyList<NoticeButton> Buttons { get; } = [new NoticeButton("RWAI_Close".Translate(), () => { })];
    protected override NoticeButton? CancelButton => Buttons[0];

    public static void Show(string title, string body) => Find.WindowStack.Add(new InfoNotice(title, body));

    // The vanilla info icon; opens the card when clicked. Returns true on that click.
    public static bool Button(Rect rect, string title, string body)
    {
        MouseoverSounds.DoRegion(rect);
        TooltipHandler.TipRegionByKey(rect, "RWAI_Info");
        if (!Widgets.ButtonImage(rect, TexButton.Info, GUI.color)) return false;
        Show(title, body);
        return true;
    }

    // The icon in the row's info column, at the right edge after the control (SettingsRowLayout), so every icon on
    // the page lines up. Rows whose own widget reads the mouse through events can draw it first; checkbox rows go
    // through CheckboxWithInfo instead.
    public static void ButtonAtRowEnd(Rect row, string title, string body) =>
        _ = Button(SettingsRowLayout.Compute(row, 0f, IconSize).Info, title, body);

    // A labelled checkbox before the info column. Vanilla's checkbox toggles from anywhere on the row and polls the
    // mouse directly (Widgets.ButtonInvisibleDraggable reads Input, not the event), so consuming the icon's click
    // cannot stop it; instead the row is toggled from the part left of the icon.
    public static void CheckboxWithInfo(Listing_Standard listing, string label, ref bool checkOn, string title, string body)
    {
        ArgumentNullException.ThrowIfNull(listing);
        var row = listing.GetRect(Text.CalcHeight(label, listing.ColumnWidth));
        var layout = SettingsRowLayout.Compute(row, 0f, 24f);
        var anchor = Text.Anchor;
        Text.Anchor = TextAnchor.MiddleLeft;
        Widgets.Label(layout.Label, label);
        Text.Anchor = anchor;
        _ = Button(layout.Info, title, body);
        Widgets.ToggleInvisibleDraggable(new Rect(row.x, row.y, layout.Info.x - SettingsRowLayout.Gap - row.x, row.height), ref checkOn, doMouseoverSound: true);
        Widgets.CheckboxDraw(layout.Control.x, layout.Control.y, checkOn, disabled: false);
        listing.Gap(listing.verticalSpacing);
    }
}
