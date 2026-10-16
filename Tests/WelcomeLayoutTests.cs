using UnityEngine;

namespace AICore.Tests;

public class WelcomeLayoutTests
{
    private static Rect Extra => new(10f, 200f, 504f, 400f);

    private static readonly string[] Titles = ["This computer", "ChatGPT", "A server you run"];

    private static float Measure(string label) => label.Length * 8f;

    [Fact]
    public void Rows_stack_from_the_top_with_the_description_under_each_radio_line()
    {
        var layout = WelcomeLayout.Compute(Extra, Titles, pickerInFirstRow: false, Measure);

        Assert.Equal(3, layout.Rows.Count);
        var y = Extra.y;
        foreach (var row in layout.Rows)
        {
            Assert.Equal(new Rect(Extra.x, y, Extra.width - WelcomeLayout.SizeWidth, WelcomeLayout.RowHeight), row.Radio);
            Assert.Equal(new Rect(Extra.xMax - WelcomeLayout.SizeWidth, y, WelcomeLayout.SizeWidth, WelcomeLayout.RowHeight), row.Size);
            Assert.Equal(new Rect(Extra.x + WelcomeLayout.Indent, y + WelcomeLayout.RowHeight, Extra.width - WelcomeLayout.Indent, WelcomeLayout.DescriptionHeight), row.Description);
            Assert.Equal(Rect.zero, row.Picker);
            y += WelcomeLayout.RowHeight + WelcomeLayout.DescriptionHeight + WelcomeLayout.RowGap;
        }
        Assert.Equal(new Rect(Extra.x, y, Extra.width, WelcomeLayout.CheckboxHeight), layout.Checkbox);
        Assert.Equal(WelcomeLayout.Height(3, pickerShown: false), layout.Checkbox.yMax - Extra.y);
    }

    [Fact]
    public void The_tier_picker_takes_a_slot_under_the_first_row_only_while_that_row_is_chosen()
    {
        var layout = WelcomeLayout.Compute(Extra, Titles, pickerInFirstRow: true, Measure);

        var first = layout.Rows[0];
        Assert.Equal(new Rect(Extra.x + WelcomeLayout.Indent, first.Description.yMax, Extra.width - WelcomeLayout.Indent, WelcomeLayout.PickerHeight), first.Picker);
        Assert.Equal(first.Picker.yMax + (2 * WelcomeLayout.RowGap), layout.Rows[1].Radio.y);
        Assert.Equal(Rect.zero, layout.Rows[1].Picker);
        Assert.Equal(Rect.zero, layout.Rows[2].Picker);
        Assert.Equal(WelcomeLayout.Height(3, pickerShown: true), layout.Checkbox.yMax - Extra.y);
        Assert.Equal(WelcomeLayout.PickerHeight + WelcomeLayout.RowGap, WelcomeLayout.Height(3, true) - WelcomeLayout.Height(3, false));
    }

    [Fact]
    public void The_tag_starts_after_the_measured_title_and_stops_before_the_size_column()
    {
        var layout = WelcomeLayout.Compute(Extra, Titles, pickerInFirstRow: false, Measure);

        var row = layout.Rows[0];
        Assert.Equal(Extra.x + WelcomeLayout.Indent, row.Title.x);
        Assert.Equal(row.Title.x + Measure("This computer") + WelcomeLayout.TagGap, row.Tag.x);
        Assert.Equal(row.Radio.xMax, row.Tag.xMax);
        Assert.Equal(row.Radio.y, row.Tag.y);
    }

    [Fact]
    public void A_title_as_wide_as_the_row_leaves_an_empty_tag()
    {
        var layout = WelcomeLayout.Compute(Extra, ["A title that runs past the width of the row by a long way"], pickerInFirstRow: false, label => 1000f);

        Assert.Equal(0f, layout.Rows[0].Tag.width);
    }
}
