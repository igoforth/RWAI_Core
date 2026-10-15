using UnityEngine;

namespace AICore.Tests;

public class SettingsRowLayoutTests
{
    private static Rect Row => new(10f, 50f, 400f, 30f);

    [Fact]
    public void The_info_icon_sits_in_a_fixed_column_at_the_right_edge_whatever_the_control()
    {
        var checkbox = SettingsRowLayout.Compute(Row, 0f, 24f);
        var picker = SettingsRowLayout.Compute(Row, 0.4f, 30f);
        var field = SettingsRowLayout.Compute(Row, 0.5f, 22f);

        foreach (var layout in new[] { checkbox, picker, field })
        {
            Assert.Equal(Row.xMax - SettingsRowLayout.IconSize, layout.Info.x);
            Assert.Equal(Row.center.y, layout.Info.center.y);
            Assert.Equal(SettingsRowLayout.IconSize, layout.Info.width);
            Assert.Equal(Row.xMax - SettingsRowLayout.InfoColumn, layout.Control.xMax);
            Assert.Equal(Row.center.y, layout.Control.center.y);
            Assert.Equal(Row.x, layout.Label.x);
            Assert.Equal(layout.Control.x - SettingsRowLayout.Gap, layout.Label.xMax);
        }
        Assert.Equal(SettingsRowLayout.IconSize, checkbox.Control.width);
        Assert.Equal((Row.width - SettingsRowLayout.InfoColumn) * 0.4f, picker.Control.width);
        Assert.Equal(22f, field.Control.height);
    }

    [Fact]
    public void A_narrow_row_never_gives_the_label_a_negative_width()
    {
        var layout = SettingsRowLayout.Compute(new Rect(0f, 0f, 20f, 30f), 0.5f, 30f);
        Assert.Equal(0f, layout.Label.width);
    }
}
