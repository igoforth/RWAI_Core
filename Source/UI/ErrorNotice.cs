using UnityEngine;
using Verse;

namespace AICore;

// What the player reads when a sign-in or a server check did not finish: the title, the reason in plain words,
// and the technical text under a Details heading in its own scroll view, with Close. The inline lines on the
// settings page stay short and point here.
public sealed class ErrorNotice(string title, string reason, string details) : Notice
{
    private const float DetailsHeight = 150f;
    private Vector2 detailsScroll;

    public override Vector2 InitialSize => new(560f, 420f);
    protected override string? Title => title;
    protected override string Body => reason;
    protected override IReadOnlyList<NoticeButton> Buttons { get; } = [new NoticeButton("RWAI_Close".Translate(), () => { })];
    protected override NoticeButton? CancelButton => Buttons[0];
    protected override float ExtraContentHeight => details.Length > 0 ? DetailsHeight : 0f;

    public static void Show(string title, string reason, string details) =>
        Find.WindowStack.Add(new ErrorNotice(title, reason, details));

    protected override void DoExtraContents(Rect rect)
    {
        var heading = new Rect(rect.x, rect.y, rect.width, Text.LineHeight);
        GUI.color = ColoredText.SubtleGrayColor;
        Widgets.Label(heading, "RWAI_Details".Translate());
        GUI.color = Color.white;
        var outRect = new Rect(rect.x, heading.yMax + 2f, rect.width, rect.height - heading.height - 2f);
        var width = outRect.width - 16f;
        var font = Text.Font;
        Text.Font = GameFont.Tiny;
        Rect view = new(0f, 0f, width, Text.CalcHeight(details, width));
        Widgets.DrawBoxSolid(outRect, new Color(0f, 0f, 0f, 0.3f));
        Widgets.BeginScrollView(outRect, ref detailsScroll, view);
        Widgets.Label(view, details);
        Widgets.EndScrollView();
        Text.Font = font;
    }
}
