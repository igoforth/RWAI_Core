using UnityEngine;
using Verse;

namespace AICore;

// A button on a notice. Destructive buttons draw red; a button that closes the window does so after its action.
public sealed record NoticeButton(string Label, Action Action, bool Destructive = false, bool ClosesWindow = true);

// Where a notice's parts go for a given content rect, with no drawing: an optional header texture across
// the top, an optional title, the body filling the middle, an optional extra slot above the buttons, and
// the buttons right-aligned along the bottom edge, each sized to its label (ButtonRowLayout; Labels holds the
// label as it fits, clipped when the row is too narrow).
public sealed record NoticeLayout(Rect Header, Rect Title, Rect Body, Rect Extra, IReadOnlyList<Rect> Buttons, IReadOnlyList<string> Labels)
{
    public const float TitleHeight = 42f;
    public const float Gap = 10f;
    public const float ButtonWidth = 120f;
    public const float ButtonHeight = 35f;

    // headerAspect is the header's width over its height, or null for no header; extraHeight is 0 for no extra
    // slot; headerBleed is how far the header extends past the content rect on the top and sides (the window
    // margin, for a banner that reaches the window's edges).
    public static NoticeLayout Compute(Rect inRect, float? headerAspect, bool hasTitle, float extraHeight, IReadOnlyList<string> buttonLabels, Func<string, float> measure, float headerBleed = 0f)
    {
        ArgumentNullException.ThrowIfNull(buttonLabels);
        var y = inRect.y;

        var headerWidth = inRect.width + (2 * headerBleed);
        var headerHeight = headerAspect is > 0f ? headerWidth / headerAspect.Value : 0f;
        Rect header = new(inRect.x - headerBleed, y - headerBleed, headerWidth, headerHeight);
        if (headerHeight > 0f) y = header.yMax + Gap;

        Rect title = new(inRect.x, y, inRect.width, hasTitle ? TitleHeight : 0f);
        if (hasTitle) y += TitleHeight;

        var buttonsTop = inRect.yMax - ButtonHeight;
        var extraTop = extraHeight > 0f ? buttonsTop - Gap - extraHeight : buttonsTop;
        Rect extra = new(inRect.x, extraTop, inRect.width, extraHeight);

        Rect body = new(inRect.x, y, inRect.width, Math.Max(0f, extraTop - Gap - y));

        var row = ButtonRowLayout.Compute(buttonLabels, measure, new Rect(inRect.x, buttonsTop, inRect.width, ButtonHeight), Gap, ButtonWidth);
        return new NoticeLayout(header, title, body, extra, row.Buttons, row.Labels);
    }
}

// A modal notice in the style of the game's own startup dialogs: a Dialog-layer window that pauses the
// game and takes the input around it, with no close box, so the player answers it with its buttons.
public abstract class Notice : Window
{
    private Vector2 scrollPosition;

    protected Notice()
    {
        layer = WindowLayer.Dialog;
        absorbInputAroundWindow = true;
        forcePause = true;
        doCloseX = false;
        closeOnCancel = false;
        closeOnAccept = false;
    }

    protected virtual Texture2D? Header => null;

    // How far the header extends past the content rect; the window margin makes it reach the edges.
    protected virtual float HeaderBleed => 0f;
    protected virtual string? Title => null;
    protected abstract string Body { get; }
    protected virtual float ExtraContentHeight => 0f;
    protected abstract IReadOnlyList<NoticeButton> Buttons { get; }
    // The button Escape presses, if any.
    protected virtual NoticeButton? CancelButton => null;

    protected virtual void DoExtraContents(Rect rect)
    {
    }

    public override void DoWindowContents(Rect inRect)
    {
        var header = Header;
        var title = Title;
        var buttons = Buttons;
        var font = Text.Font;
        Text.Font = GameFont.Small;
        var layout = NoticeLayout.Compute(
            inRect,
            header is { height: > 0 } ? (float)header.width / header.height : null,
            !string.IsNullOrEmpty(title),
            ExtraContentHeight,
            [.. buttons.Select(b => b.Label)],
            label => Text.CalcSize(label).x,
            HeaderBleed);

        if (header != null) GUI.DrawTexture(layout.Header, header);
        if (!string.IsNullOrEmpty(title))
        {
            Text.Font = GameFont.Medium;
            Widgets.Label(layout.Title, title);
        }

        Text.Font = GameFont.Small;
        DrawBody(layout.Body);
        if (ExtraContentHeight > 0f) DoExtraContents(layout.Extra);
        for (var i = 0; i < buttons.Count; i++)
            DrawButton(layout.Buttons[i], layout.Labels[i], buttons[i]);
        Text.Font = font;
    }

    public override void OnCancelKeyPressed()
    {
        if (CancelButton is not { } cancel) return;
        Press(cancel);
        Event.current.Use();
    }

    private void DrawBody(Rect outRect)
    {
        var width = outRect.width - 16f;
        Rect view = new(0f, 0f, width, Text.CalcHeight(Body, width));
        Widgets.BeginScrollView(outRect, ref scrollPosition, view);
        Widgets.Label(view, Body);
        Widgets.EndScrollView();
    }

    private void DrawButton(Rect rect, string label, NoticeButton button)
    {
        if (button.Destructive) GUI.color = new Color(1f, 0.3f, 0.35f);
        var pressed = Widgets.ButtonText(rect, label);
        GUI.color = Color.white;
        if (pressed) Press(button);
    }

    private void Press(NoticeButton button)
    {
        button.Action();
        if (button.ClosesWindow) Close();
    }
}
