using UnityEngine;

namespace AICore.Tests;

public class StatusChipLayoutTests
{
    [Theory]
    [InlineData(false, 160f)]
    [InlineData(true, 180f)]
    public void Chip_widens_while_a_percentage_is_shown(bool showsProgress, float width)
    {
        Assert.Equal(new Vector2(width, StatusChipLayout.Height), StatusChipLayout.Size(showsProgress));
    }

    [Fact]
    public void Icon_sits_inside_the_left_padding_and_is_vertically_centred()
    {
        var chip = new Rect(100f, 200f, 160f, 30f);
        var icon = StatusChipLayout.IconRect(chip);

        Assert.Equal(chip.x + StatusChipLayout.IconPadding, icon.x);
        Assert.Equal(chip.center.y, icon.center.y);
        Assert.Equal(StatusChipLayout.IconSize, icon.width);
        Assert.Equal(StatusChipLayout.IconSize, icon.height);
    }

    [Fact]
    public void Text_starts_after_the_icon_and_ends_before_the_right_padding()
    {
        var chip = new Rect(100f, 200f, 160f, 30f);
        var icon = StatusChipLayout.IconRect(chip);
        var text = StatusChipLayout.TextRect(chip);

        Assert.Equal(icon.xMax + StatusChipLayout.IconPadding, text.x);
        Assert.Equal(chip.xMax - StatusChipLayout.IconPadding, text.xMax);
        Assert.Equal(chip.height, text.height);
    }

    [Fact]
    public void Main_menu_chip_hugs_the_bottom_right_corner()
    {
        var size = StatusChipLayout.Size(false);
        var rect = StatusChipLayout.MainMenuRect(new Vector2(1920f, 1080f), size);

        Assert.Equal(1920f - StatusChipLayout.MainMenuMargin, rect.xMax);
        Assert.Equal(1080f - StatusChipLayout.MainMenuMargin, rect.yMax);
        Assert.Equal(size, rect.size);
    }

    [Fact]
    public void Play_screen_chip_hugs_the_right_edge_at_the_given_top()
    {
        var size = StatusChipLayout.Size(true);
        var rect = StatusChipLayout.PlayScreenRect(1920f, 700f, size);

        Assert.Equal(1920f - StatusChipLayout.PlayScreenMargin, rect.xMax);
        Assert.Equal(700f, rect.y);
        Assert.Equal(size, rect.size);
    }

    [Fact]
    public void Fallback_chip_sits_left_of_the_controls_column_at_its_foot()
    {
        var size = StatusChipLayout.Size(false);
        var rect = StatusChipLayout.FallbackRect(new Vector2(1920f, 1080f), size);

        Assert.Equal(1920f - StatusChipLayout.ColumnWidth - StatusChipLayout.PlayScreenMargin, rect.xMax);
        Assert.Equal(1080f - StatusChipLayout.BottomBar, rect.yMax);
        Assert.Equal(size, rect.size);
    }
}
