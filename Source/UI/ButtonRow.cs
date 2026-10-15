using UnityEngine;
using Verse;

namespace AICore;

// Where a row of buttons goes, each sized to its label, with no drawing: the IMGUI counterpart of a flex row.
// Buttons pack against the row's right edge in registration order (the last button at the edge, the way the
// notices lay theirs out), each as wide as its label plus padding and at least MinWidth. When the row cannot
// hold them all they shrink evenly to fit, and a label that no longer fits its button is clipped with an ellipsis.
public sealed record ButtonRowLayout(IReadOnlyList<Rect> Buttons, IReadOnlyList<string> Labels)
{
    public const float Gap = 8f;
    public const float MinWidth = 120f;
    public const float Padding = 16f;
    public const string Ellipsis = "...";

    public static ButtonRowLayout Compute(
        IReadOnlyList<string> labels,
        Func<string, float> measure,
        Rect row,
        float gap = Gap,
        float minWidth = MinWidth,
        float padding = Padding)
    {
        ArgumentNullException.ThrowIfNull(labels);
        ArgumentNullException.ThrowIfNull(measure);
        var count = labels.Count;
        if (count == 0) return new ButtonRowLayout([], []);

        var widths = new float[count];
        for (var i = 0; i < count; i++)
            widths[i] = Math.Max(minWidth, measure(labels[i]) + (2 * padding));

        var shown = new string[count];
        var available = row.width - (gap * (count - 1));
        var total = widths.Sum();
        if (total > available && available > 0f)
        {
            var scale = available / total;
            for (var i = 0; i < count; i++)
            {
                widths[i] *= scale;
                shown[i] = Clip(labels[i], widths[i] - (2 * padding), measure);
            }
        }
        else
        {
            for (var i = 0; i < count; i++) shown[i] = labels[i];
        }

        var rects = new Rect[count];
        var right = row.xMax;
        for (var i = count - 1; i >= 0; i--)
        {
            rects[i] = new Rect(right - widths[i], row.y, widths[i], row.height);
            right = rects[i].x - gap;
        }
        return new ButtonRowLayout(rects, shown);
    }

    // The label, or as much of it as fits the width with an ellipsis; at least one character stays.
    public static string Clip(string label, float width, Func<string, float> measure)
    {
        ArgumentNullException.ThrowIfNull(label);
        ArgumentNullException.ThrowIfNull(measure);
        if (measure(label) <= width) return label;
        for (var keep = label.Length - 1; keep >= 1; keep--)
        {
            var candidate = label[..keep].TrimEnd() + Ellipsis;
            if (measure(candidate) <= width) return candidate;
        }
        return label[..1] + Ellipsis;
    }
}

// One button in a row: its label, what a press does, whether it is enabled, and an optional tint (the notices'
// destructive red).
public sealed record ButtonSpec(string Label, Action OnClick, bool Active = true, Color? Tint = null);

// Draws a ButtonRowLayout with the game's buttons, measuring labels with the current font.
public static class ButtonRow
{
    public static ButtonRowLayout Layout(Rect row, IReadOnlyList<ButtonSpec> buttons, float gap = ButtonRowLayout.Gap, float minWidth = ButtonRowLayout.MinWidth, float padding = ButtonRowLayout.Padding)
    {
        ArgumentNullException.ThrowIfNull(buttons);
        return ButtonRowLayout.Compute([.. buttons.Select(b => b.Label)], label => Text.CalcSize(label).x, row, gap, minWidth, padding);
    }

    // Draws the row and runs the pressed button's action; returns true when one was pressed.
    public static bool Draw(Rect row, IReadOnlyList<ButtonSpec> buttons, float gap = ButtonRowLayout.Gap, float minWidth = ButtonRowLayout.MinWidth, float padding = ButtonRowLayout.Padding)
    {
        ArgumentNullException.ThrowIfNull(buttons);
        var layout = Layout(row, buttons, gap, minWidth, padding);
        var pressed = false;
        for (var i = 0; i < buttons.Count; i++)
        {
            var button = buttons[i];
            if (button.Tint is { } tint) GUI.color = tint;
            var hit = Widgets.ButtonText(layout.Buttons[i], layout.Labels[i], active: button.Active);
            GUI.color = Color.white;
            if (!hit) continue;
            pressed = true;
            button.OnClick();
        }
        return pressed;
    }
}
