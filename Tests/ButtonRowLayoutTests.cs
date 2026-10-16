using UnityEngine;

namespace AICore.Tests;

public class ButtonRowLayoutTests
{
    // Ten units per character stands in for Text.CalcSize.
    private static float Measure(string label) => label.Length * 10f;

    private static Rect Row => new(0f, 100f, 600f, 30f);

    [Fact]
    public void Each_button_is_as_wide_as_its_label_plus_padding_and_at_least_the_minimum()
    {
        var layout = ButtonRowLayout.Compute(["Continue with ChatGPT", "Cancel"], Measure, Row, gap: 8f, minWidth: 120f, padding: 16f);

        Assert.Equal(["Continue with ChatGPT", "Cancel"], layout.Labels);
        Assert.Equal((21 * 10f) + 32f, layout.Buttons[0].width);
        Assert.Equal(120f, layout.Buttons[1].width);
        Assert.All(layout.Buttons, button =>
        {
            Assert.Equal(Row.y, button.y);
            Assert.Equal(Row.height, button.height);
        });
    }

    [Fact]
    public void A_signed_in_account_row_packs_manage_usage_before_sign_out_at_the_edge()
    {
        var layout = ButtonRowLayout.Compute(["Manage usage", "Sign out"], Measure, Row, gap: 8f, minWidth: 90f, padding: 12f);

        Assert.Equal(["Manage usage", "Sign out"], layout.Labels);
        Assert.Equal(Row.xMax, layout.Buttons[1].xMax);
        Assert.Equal(layout.Buttons[1].x - 8f, layout.Buttons[0].xMax);
        Assert.Equal((12 * 10f) + 24f, layout.Buttons[0].width);
        Assert.Equal((8 * 10f) + 24f, layout.Buttons[1].width);
    }

    [Fact]
    public void Buttons_pack_against_the_right_edge_in_order_with_the_last_at_the_edge()
    {
        var layout = ButtonRowLayout.Compute(["Sign in", "Sign out", "Cancel"], Measure, Row);

        Assert.Equal(Row.xMax, layout.Buttons[2].xMax);
        Assert.Equal(layout.Buttons[2].x - ButtonRowLayout.Gap, layout.Buttons[1].xMax);
        Assert.Equal(layout.Buttons[1].x - ButtonRowLayout.Gap, layout.Buttons[0].xMax);
        Assert.True(layout.Buttons[0].x < layout.Buttons[1].x && layout.Buttons[1].x < layout.Buttons[2].x);
    }

    [Fact]
    public void A_row_too_narrow_for_the_labels_shrinks_the_buttons_evenly_and_clips_with_an_ellipsis()
    {
        var labels = new[] { "A rather long label indeed", "Another long label here" };
        var fit = ButtonRowLayout.Compute(labels, Measure, new Rect(0f, 0f, 2000f, 30f), gap: 8f, minWidth: 120f, padding: 16f);
        var narrow = ButtonRowLayout.Compute(labels, Measure, new Rect(0f, 0f, 300f, 30f), gap: 8f, minWidth: 120f, padding: 16f);

        Assert.Equal(labels, fit.Labels);
        Assert.Equal(300f, narrow.Buttons[1].xMax);
        Assert.Equal(0f, narrow.Buttons[0].x, 3);
        Assert.Equal(300f - 8f, narrow.Buttons[0].width + narrow.Buttons[1].width, 3);
        // the shrink is even: the ratio between the two widths is the ratio between their full widths
        Assert.Equal(fit.Buttons[0].width / fit.Buttons[1].width, narrow.Buttons[0].width / narrow.Buttons[1].width, 3);
        Assert.All(narrow.Labels, shown => Assert.EndsWith(ButtonRowLayout.Ellipsis, shown, StringComparison.Ordinal));
        for (var i = 0; i < 2; i++)
            Assert.True(Measure(narrow.Labels[i]) <= narrow.Buttons[i].width - 32f, narrow.Labels[i]);
        Assert.StartsWith("A rather", narrow.Labels[0], StringComparison.Ordinal);
    }

    [Fact]
    public void Clip_keeps_the_label_when_it_fits_and_at_least_one_character_otherwise()
    {
        Assert.Equal("Cancel", ButtonRowLayout.Clip("Cancel", 60f, Measure));
        Assert.Equal("Can...", ButtonRowLayout.Clip("Cancel it now", 60f, Measure));
        Assert.Equal("C...", ButtonRowLayout.Clip("Cancel", 0f, Measure));
    }

    [Fact]
    public void An_empty_row_has_no_buttons()
    {
        var layout = ButtonRowLayout.Compute([], Measure, Row);
        Assert.Empty(layout.Buttons);
        Assert.Empty(layout.Labels);
    }
}
