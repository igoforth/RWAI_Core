using AICore.Profiles;
using UnityEngine;

namespace AICore.Tests;

public class StartingStoryLayoutTests
{
    [Fact]
    public void The_chip_sits_in_the_bottom_row_between_back_and_the_middle()
    {
        var page = new Rect(0f, 0f, 1000f, 700f);
        var chip = StartingStoryLayout.ChipRect(page)!.Value;
        Assert.Equal(StartingStoryLayout.ButtonWidth + StartingStoryLayout.Gap, chip.x);
        Assert.Equal(page.yMax, chip.yMax);
        Assert.Equal(StartingStoryLayout.ButtonHeight, chip.height);
        Assert.True(chip.xMax <= page.center.x - (StartingStoryLayout.ButtonWidth / 2f));
        Assert.True(chip.width <= StartingStoryLayout.MaxWidth);
    }

    [Fact]
    public void A_page_too_narrow_gets_no_chip()
    {
        Assert.Null(StartingStoryLayout.ChipRect(new Rect(0f, 0f, 500f, 700f)));
    }

    [Fact]
    public void The_pulse_stays_visible()
    {
        for (var t = 0f; t < 5f; t += 0.05f)
        {
            var alpha = StartingStoryLayout.Pulse(t);
            Assert.InRange(alpha, 0.35f, 1f);
        }
    }
}
