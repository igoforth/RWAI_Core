using UnityEngine;

namespace AICore.Tests;

public class StatusBarLayoutTests
{
    private static Rect Bar => new(0f, 0f, 864f, ShelfLayout.BarHeight);

    private static float Measure(string label) => label.Length * 8f;

    private static readonly string[] Two = ["Start", "Stop"];

    [Fact]
    public void Icon_sits_inside_the_left_padding_and_is_vertically_centred()
    {
        var layout = StatusBarLayout.Compute(Bar, Two, Measure, hasOverflow: true);

        Assert.Equal(Bar.x + StatusBarLayout.Padding, layout.Icon.x);
        Assert.Equal(Bar.center.y, layout.Icon.center.y);
        Assert.Equal(StatusBarLayout.IconSize, layout.Icon.width);
    }

    [Fact]
    public void Overflow_hugs_the_right_edge_with_the_buttons_before_it()
    {
        var layout = StatusBarLayout.Compute(Bar, Two, Measure, hasOverflow: true);

        Assert.Equal(Bar.xMax - StatusBarLayout.Padding, layout.Overflow.xMax);
        Assert.Equal(StatusBarLayout.OverflowWidth, layout.Overflow.width);
        Assert.Equal(layout.Overflow.x - StatusBarLayout.Gap, layout.Buttons[1].xMax);
        Assert.Equal(layout.Buttons[1].x - StatusBarLayout.Gap, layout.Buttons[0].xMax);
        Assert.All(layout.Buttons, button =>
        {
            Assert.Equal(StatusBarLayout.ButtonMinWidth, button.width);
            Assert.Equal(StatusBarLayout.ButtonHeight, button.height);
            Assert.Equal(Bar.center.y, button.center.y);
        });
    }

    [Fact]
    public void Without_overflow_the_last_button_takes_the_right_edge()
    {
        var layout = StatusBarLayout.Compute(Bar, ["Start"], Measure, hasOverflow: false);

        Assert.Equal(0f, layout.Overflow.width);
        Assert.Equal(Bar.xMax - StatusBarLayout.Padding, layout.Buttons[0].xMax);
    }

    [Fact]
    public void Text_fills_the_space_between_the_icon_and_the_first_button()
    {
        var layout = StatusBarLayout.Compute(Bar, Two, Measure, hasOverflow: true);

        Assert.Equal(layout.Icon.xMax + StatusBarLayout.Padding, layout.Text.x);
        Assert.Equal(layout.Buttons[0].x - StatusBarLayout.Gap, layout.Text.xMax);
        Assert.Equal(Bar.height, layout.Text.height);
    }

    [Fact]
    public void Text_width_never_goes_negative_in_a_narrow_bar()
    {
        var layout = StatusBarLayout.Compute(new Rect(0f, 0f, 200f, ShelfLayout.BarHeight), Two, Measure, hasOverflow: true);

        Assert.Equal(0f, layout.Text.width);
    }

    [Fact]
    public void A_hosted_provider_online_lays_out_pause_and_restart_before_the_overflow()
    {
        var layout = StatusBarLayout.Compute(Bar, ["Pause", "Restart"], Measure, hasOverflow: true);

        Assert.Equal(["Pause", "Restart"], layout.Labels);
        Assert.Equal(2, layout.Buttons.Count);
        Assert.Equal(layout.Overflow.x - StatusBarLayout.Gap, layout.Buttons[1].xMax);
        Assert.Equal(layout.Buttons[1].x - StatusBarLayout.Gap, layout.Buttons[0].xMax);
        Assert.All(layout.Buttons, button => Assert.Equal(StatusBarLayout.ButtonMinWidth, button.width));
    }

    [Fact]
    public void A_long_action_label_widens_its_button()
    {
        var layout = StatusBarLayout.Compute(Bar, ["Check for updates now please", "Stop"], Measure, hasOverflow: false);

        Assert.Equal(("Check for updates now please".Length * 8f) + (2 * ButtonRowLayout.Padding), layout.Buttons[0].width);
        Assert.Equal(StatusBarLayout.ButtonMinWidth, layout.Buttons[1].width);
        Assert.Equal(Bar.xMax - StatusBarLayout.Padding, layout.Buttons[1].xMax);
        Assert.Equal(layout.Buttons[0].x - StatusBarLayout.Gap, layout.Text.xMax);
    }
}
