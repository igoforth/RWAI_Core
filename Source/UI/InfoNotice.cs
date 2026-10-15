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

    // The icon placed right after a row's label text, vertically centred on the row.
    // The icon placed right after a row's label text, vertically centred on the row. Rows whose own widget reads
    // the mouse through events can draw it first; checkbox rows go through CheckboxWithInfo instead.
    public static Rect IconAfterLabel(Rect row, string label) =>
        new(row.x + Text.CalcSize(label).x + 6f, row.y + ((row.height - IconSize) / 2f), IconSize, IconSize);

    public static void ButtonAfterLabel(Rect row, string label, string title, string body) =>
        _ = Button(IconAfterLabel(row, label), title, body);

    // A labelled checkbox with the info icon after its label. Vanilla's checkbox toggles from anywhere on the row and
    // polls the mouse directly (Widgets.ButtonInvisibleDraggable reads Input, not the event), so consuming the icon's
    // click cannot stop it; instead the row is toggled from two zones that leave the icon out.
    public static void CheckboxWithInfo(Listing_Standard listing, string label, ref bool checkOn, string title, string body)
    {
        ArgumentNullException.ThrowIfNull(listing);
        var row = listing.GetRect(Text.CalcHeight(label, listing.ColumnWidth));
        var icon = IconAfterLabel(row, label);
        var anchor = Text.Anchor;
        Text.Anchor = TextAnchor.MiddleLeft;
        Widgets.Label(new Rect(row.x, row.y, row.width - 24f, row.height), label);
        Text.Anchor = anchor;
        _ = Button(icon, title, body);
        Widgets.ToggleInvisibleDraggable(new Rect(row.x, row.y, icon.x - row.x, row.height), ref checkOn, doMouseoverSound: true);
        Widgets.ToggleInvisibleDraggable(new Rect(icon.xMax, row.y, row.xMax - icon.xMax, row.height), ref checkOn, doMouseoverSound: true);
        Widgets.CheckboxDraw(row.xMax - 24f, row.y + ((row.height - 24f) / 2f), checkOn, disabled: false);
        listing.Gap(listing.verticalSpacing);
    }
}
