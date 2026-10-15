using AICore.Ledger;
using AICore.Profiles;
using UnityEngine;

namespace AICore.Tests;

public class ProfileTabLayoutTests
{
    [Fact]
    public void Title_status_body_and_button_stack_inside_the_rect()
    {
        var layout = ProfileTabLayout.Compute(new Rect(10f, 20f, 400f, 300f));
        Assert.Equal(new Rect(10f, 20f, 400f, ProfileTabLayout.TitleHeight), layout.Title);
        Assert.Equal(new Rect(10f, 52f, 400f, ProfileTabLayout.StatusHeight), layout.Status);
        Assert.Equal(new Rect(410f - NoticeLayout.ButtonWidth, 320f - NoticeLayout.ButtonHeight, NoticeLayout.ButtonWidth, NoticeLayout.ButtonHeight), layout.Button);
        Assert.Equal(76f + ProfileTabLayout.Gap, layout.Body.y);
        Assert.Equal(layout.Button.y - ProfileTabLayout.Gap, layout.Body.yMax);
        Assert.Equal(400f, layout.Body.width);
    }

    [Fact]
    public void A_short_rect_leaves_no_negative_body()
    {
        var layout = ProfileTabLayout.Compute(new Rect(0f, 0f, 200f, 60f));
        Assert.Equal(0f, layout.Body.height);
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
