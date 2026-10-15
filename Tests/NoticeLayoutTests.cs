using UnityEngine;

namespace AICore.Tests;

public class NoticeLayoutTests
{
    private static Rect Content => new(0f, 0f, 504f, 594f);

    private static float Measure(string label) => label.Length * 8f;

    private static string[] Labels(int count) => [.. Enumerable.Range(0, count).Select(i => "Button " + i)];

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void Buttons_line_the_bottom_edge_from_the_right(int count)
    {
        var layout = NoticeLayout.Compute(Content, null, false, 0f, Labels(count), Measure);

        Assert.Equal(count, layout.Buttons.Count);
        Assert.Equal(Content.xMax, layout.Buttons[^1].xMax);
        Assert.All(layout.Buttons, button =>
        {
            Assert.Equal(Content.yMax, button.yMax);
            Assert.Equal(NoticeLayout.ButtonWidth, button.width);
            Assert.Equal(NoticeLayout.ButtonHeight, button.height);
        });
        for (var i = 1; i < count; i++)
            Assert.Equal(layout.Buttons[i - 1].xMax + NoticeLayout.Gap, layout.Buttons[i].x);
    }

    [Fact]
    public void Header_bleeds_past_the_content_to_the_window_edges()
    {
        var layout = NoticeLayout.Compute(Content, 1280f / 240f, false, 0f, Labels(1), Measure, headerBleed: 18f);

        Assert.Equal(Content.x - 18f, layout.Header.x);
        Assert.Equal(Content.y - 18f, layout.Header.y);
        Assert.Equal(Content.width + 36f, layout.Header.width);
        Assert.Equal((Content.width + 36f) * 240f / 1280f, layout.Header.height, 3);
        Assert.Equal(layout.Header.yMax + NoticeLayout.Gap, layout.Body.y);
        Assert.Equal(Content.x, layout.Body.x);
    }

    [Fact]
    public void Header_spans_the_width_at_its_own_aspect_ratio()
    {
        var layout = NoticeLayout.Compute(Content, 1280f / 240f, false, 0f, Labels(2), Measure);

        Assert.Equal(Content.width, layout.Header.width);
        Assert.Equal(Content.width * 240f / 1280f, layout.Header.height, 3);
        Assert.Equal(layout.Header.yMax + NoticeLayout.Gap, layout.Body.y);
    }

    [Fact]
    public void Without_header_or_title_the_body_starts_at_the_top()
    {
        var layout = NoticeLayout.Compute(Content, null, false, 0f, Labels(2), Measure);

        Assert.Equal(0f, layout.Header.height);
        Assert.Equal(0f, layout.Title.height);
        Assert.Equal(Content.y, layout.Body.y);
        Assert.Equal(0f, layout.Extra.height);
        Assert.Equal(layout.Buttons[0].y - NoticeLayout.Gap, layout.Body.yMax);
    }

    [Fact]
    public void Title_takes_a_fixed_band_below_the_header()
    {
        var layout = NoticeLayout.Compute(Content, 2f, true, 0f, Labels(1), Measure);

        Assert.Equal(NoticeLayout.TitleHeight, layout.Title.height);
        Assert.Equal(layout.Header.yMax + NoticeLayout.Gap, layout.Title.y);
        Assert.Equal(layout.Title.yMax, layout.Body.y);
    }

    [Fact]
    public void Extra_content_sits_between_body_and_buttons_and_shrinks_the_body()
    {
        var plain = NoticeLayout.Compute(Content, null, false, 0f, Labels(2), Measure);
        var withExtra = NoticeLayout.Compute(Content, null, false, 60f, Labels(2), Measure);

        Assert.Equal(60f, withExtra.Extra.height);
        Assert.Equal(withExtra.Buttons[0].y - NoticeLayout.Gap, withExtra.Extra.yMax);
        Assert.Equal(withExtra.Extra.y - NoticeLayout.Gap, withExtra.Body.yMax);
        Assert.Equal(plain.Body.height - 60f - NoticeLayout.Gap, withExtra.Body.height);
    }

    [Fact]
    public void Body_never_goes_negative_when_the_content_is_too_short()
    {
        var layout = NoticeLayout.Compute(new Rect(0f, 0f, 400f, 50f), 1f, true, 100f, Labels(1), Measure);

        Assert.Equal(0f, layout.Body.height);
    }

    [Fact]
    public void A_long_label_widens_its_button_past_the_minimum()
    {
        var layout = NoticeLayout.Compute(Content, null, false, 0f, ["Continue with ChatGPT", "Cancel"], Measure);

        Assert.Equal(("Continue with ChatGPT".Length * 8f) + (2 * ButtonRowLayout.Padding), layout.Buttons[0].width);
        Assert.Equal(NoticeLayout.ButtonWidth, layout.Buttons[1].width);
        Assert.Equal(Content.xMax, layout.Buttons[1].xMax);
        Assert.Equal(["Continue with ChatGPT", "Cancel"], layout.Labels);
    }
}
