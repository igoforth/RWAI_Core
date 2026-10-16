using AICore.Ledger;
using AICore.Profiles;
using UnityEngine;

namespace AICore.Tests;

public class ProfileTabLayoutTests
{
    [Fact]
    public void Title_status_and_body_stack_inside_the_rect()
    {
        var layout = ProfileTabLayout.Compute(new Rect(10f, 20f, 400f, 300f));
        Assert.Equal(new Rect(10f, 20f, 400f, ProfileTabLayout.TitleHeight), layout.Title);
        Assert.Equal(new Rect(10f, 52f, 400f, ProfileTabLayout.StatusHeight), layout.Status);
        Assert.Equal(76f + ProfileTabLayout.Gap, layout.Body.y);
        Assert.Equal(320f, layout.Body.yMax);
        Assert.Equal(400f, layout.Body.width);
    }

    [Fact]
    public void A_short_rect_leaves_no_negative_body()
    {
        var layout = ProfileTabLayout.Compute(new Rect(0f, 0f, 200f, 60f));
        Assert.Equal(0f, layout.Body.height);
    }

    [Fact]
    public void A_header_puts_its_button_against_the_right_edge()
    {
        var (label, button) = ProfileTabLayout.Header(300f, 40f);
        Assert.Equal(300f, button.xMax);
        Assert.Equal(ProfileTabLayout.SmallButtonWidth, button.width);
        Assert.Equal(42f, button.y);
        Assert.Equal(0f, label.x);
        Assert.Equal(button.x - ProfileTabLayout.Gap, label.xMax);
        Assert.Equal(ProfileTabLayout.HeaderHeight, label.height);
    }
}

public class BioTabTests
{
    [Fact]
    public void The_switch_sits_after_the_first_title_and_inside_the_section()
    {
        var leftRect = new Rect(10f, 100f, 250f, 300f);
        var rect = BioToggleLayout.Compute(leftRect, 80f, 0f)!.Value;
        Assert.Equal(10f + BioToggleLayout.TitleX + 80f + BioToggleLayout.TitlePadding + BioToggleLayout.Gap, rect.x);
        Assert.Equal(101f, rect.y);
        Assert.Equal(BioToggleLayout.Size, rect.width);
        var wide = BioToggleLayout.Compute(leftRect, 400f, 0f)!.Value;
        Assert.Equal(leftRect.xMax, wide.xMax);
    }

    [Fact]
    public void The_switch_follows_the_scroll_and_hides_when_scrolled_away()
    {
        var leftRect = new Rect(0f, 100f, 250f, 300f);
        Assert.Null(BioToggleLayout.Compute(leftRect, 80f, 5f));
        Assert.Null(BioToggleLayout.Compute(new Rect(0f, 100f, 250f, 10f), 80f, 0f));
    }

    [Fact]
    public void Only_the_opening_description_is_replaced()
    {
        const string vanilla = "Ana grew up in a cave.";
        var full = vanilla + "\n\nShooting:   +2\nCooking disabled";
        Assert.Equal("Raised by wolves.\n\nShooting:   +2\nCooking disabled", BioBackstory.Replace(full, vanilla, "Raised by wolves."));
        Assert.Equal("Another mod's text.", BioBackstory.Replace("Another mod's text.", vanilla, "Raised by wolves."));
        Assert.Equal(full, BioBackstory.Replace(full, "", "Raised by wolves."));
    }
}

public class ProfileServiceTests
{
    [Fact]
    public void Profiled_ids_come_from_numeric_keys_only()
    {
        StateRow[] rows =
        [
            new(1, "t", ProfileRow.Kind, "711", "{}"),
            new(2, "t", ProfileRow.Kind, ProfileRow.ColonyKey, "{}"),
            new(3, "t", ProfileRow.Kind, "38925", "{}"),
        ];
        Assert.Equal([711, 38925], ProfileService.ProfiledIds(rows));
    }
}
