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
    public static void ButtonAfterLabel(Rect row, string label, string title, string body)
    {
        var x = row.x + Text.CalcSize(label).x + 6f;
        _ = Button(new Rect(x, row.y + ((row.height - IconSize) / 2f), IconSize, IconSize), title, body);
    }
}
