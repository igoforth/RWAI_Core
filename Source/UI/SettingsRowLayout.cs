using UnityEngine;

namespace AICore;

// Where a settings row's parts go, with no drawing: the label on the left, the control (a checkbox, a picker
// button or a text field) before a fixed column at the row's right edge that holds the info icon, so every
// icon on the page sits at the same x and the label stays a plain label. A row without an icon keeps the
// column empty, so controls line up down the page.
public sealed record SettingsRowLayout(Rect Label, Rect Control, Rect Info)
{
    public const float IconSize = 24f;
    public const float Gap = 6f;
    public const float InfoColumn = IconSize + Gap;

    // controlFraction is the share of the width left of the column that the control takes (0 for a checkbox,
    // which is as wide as the icon).
    public static SettingsRowLayout Compute(Rect row, float controlFraction, float controlHeight)
    {
        Rect info = new(row.xMax - IconSize, row.y + ((row.height - IconSize) / 2f), IconSize, IconSize);
        var usable = Math.Max(0f, row.width - InfoColumn);
        var controlWidth = controlFraction > 0f ? usable * controlFraction : IconSize;
        Rect control = new(row.x + usable - controlWidth, row.y + ((row.height - controlHeight) / 2f), controlWidth, controlHeight);
        Rect label = new(row.x, row.y, Math.Max(0f, control.x - Gap - row.x), row.height);
        return new SettingsRowLayout(label, control, info);
    }
}
