using UnityEngine;

namespace AICore.Tests;

public class DevLogLayoutTests
{
    private static Rect Window => new(0f, 0f, 1084f, 584f);

    [Fact]
    public void Rows_stack_tabs_toolbar_filter_then_the_listing_takes_the_rest()
    {
        var layout = DevLogLayout.Compute(Window, detailOpen: false, DevLogLayout.DefaultDetailHeight);

        Assert.Equal(0f, layout.Tabs.y);
        Assert.Equal(layout.Tabs.yMax + DevLogLayout.Gap, layout.Toolbar.y);
        Assert.Equal(layout.Toolbar.yMax + DevLogLayout.Gap, layout.Filter.y);
        Assert.Equal(layout.Filter.yMax + DevLogLayout.Gap, layout.Listing.y);
        Assert.Equal(Window.yMax, layout.Listing.yMax);
        Assert.Equal(0f, layout.DetailBorder.height);
        Assert.Equal(0f, layout.Detail.height);
        Assert.All([layout.Tabs, layout.Toolbar, layout.Filter, layout.Listing], r => Assert.Equal(Window.width, r.width));
    }

    [Fact]
    public void An_open_detail_pane_takes_its_height_from_the_bottom_behind_a_border()
    {
        var layout = DevLogLayout.Compute(Window, detailOpen: true, 140f);

        Assert.Equal(140f, layout.Detail.height);
        Assert.Equal(Window.yMax, layout.Detail.yMax);
        Assert.Equal(DevLogLayout.DetailBorderHeight, layout.DetailBorder.height);
        Assert.Equal(layout.Listing.yMax, layout.DetailBorder.y);
        Assert.Equal(layout.DetailBorder.yMax, layout.Detail.y);
    }

    [Fact]
    public void The_detail_pane_leaves_the_listing_its_minimum()
    {
        var layout = DevLogLayout.Compute(Window, detailOpen: true, 5000f);

        Assert.Equal(DevLogLayout.ListingMinHeight, layout.Listing.height);
        Assert.Equal(DevLogLayout.DetailMinHeight, DevLogLayout.Compute(Window, true, 1f).Detail.height);
    }

    [Fact]
    public void Visible_rows_follow_the_scroll_position_with_one_row_of_slack()
    {
        Assert.Equal((0, 0), DevLogLayout.VisibleRows(0f, 200f, 0));
        Assert.Equal((0, 5), DevLogLayout.VisibleRows(0f, 200f, 5));
        Assert.Equal((0, 13), DevLogLayout.VisibleRows(0f, 200f, 1000));
        Assert.Equal((10, 13), DevLogLayout.VisibleRows(10 * DevLogLayout.RowHeight, 200f, 1000));
        Assert.Equal((995, 5), DevLogLayout.VisibleRows(995 * DevLogLayout.RowHeight, 200f, 1000));
        Assert.Equal((999, 1), DevLogLayout.VisibleRows(1e9f, 200f, 1000));
        Assert.Equal((0, 1), DevLogLayout.VisibleRows(1e9f, 200f, 1));
        Assert.Equal((0, 3), DevLogLayout.VisibleRows(0f, 5000f, 3));
        Assert.Equal((0, 0), DevLogLayout.VisibleRows(50f, 0f, 10));
        Assert.Equal((0, 10), DevLogLayout.VisibleRows(-50f, 200f, 10));
        Assert.Equal((0, 0), DevLogLayout.VisibleRows(0f, 200f, -3));
        Assert.Equal(1000 * DevLogLayout.RowHeight, DevLogLayout.ContentHeight(1000));
    }

    [Fact]
    public void A_row_sits_at_its_index_inside_the_scroll_view()
    {
        var listing = new Rect(0f, 100f, 800f, 300f);

        var row = DevLogLayout.RowRect(listing, 7);

        Assert.Equal(7 * DevLogLayout.RowHeight, row.y);
        Assert.Equal(800f - DevLogLayout.ScrollbarWidth, row.width);
        Assert.Equal(DevLogLayout.RowHeight, row.height);
    }

    [Fact]
    public void Columns_run_left_to_right_and_the_message_is_indented_by_depth()
    {
        var row = new Rect(0f, 0f, 800f, DevLogLayout.RowHeight);

        var plain = DevLogColumns.Compute(row, 0, hasFold: false);
        var nested = DevLogColumns.Compute(row, 3, hasFold: true);

        Assert.Equal(DevLogColumns.Spacing, plain.Time.x);
        Assert.Equal(plain.Time.xMax + DevLogColumns.Spacing, plain.Tick.x);
        Assert.Equal(plain.Level.xMax + DevLogColumns.Spacing, plain.Message.x);
        Assert.Equal(0f, plain.Fold.width);
        Assert.Equal(row.xMax, plain.Message.xMax);
        Assert.Equal(plain.Level.xMax + DevLogColumns.Spacing + (3 * DevLogColumns.Indent), nested.Fold.x);
        Assert.Equal(DevLogColumns.FoldWidth, nested.Fold.width);
        Assert.Equal(nested.Fold.xMax + DevLogColumns.Spacing, nested.Message.x);
        Assert.True(nested.Message.width < plain.Message.width);
    }
}

public class DevLogWindowTests
{
    [Fact]
    public void At_bottom_means_within_one_row_of_the_end_of_the_content()
    {
        var viewport = 200f;
        var rows = 100;
        var end = DevLogLayout.ContentHeight(rows) - viewport;

        Assert.True(DevLogWindow.AtBottom(end, viewport, rows));
        Assert.True(DevLogWindow.AtBottom(end - DevLogLayout.RowHeight, viewport, rows));
        Assert.False(DevLogWindow.AtBottom(end - DevLogLayout.RowHeight - 1f, viewport, rows));
        Assert.True(DevLogWindow.AtBottom(0f, viewport, 3));
        Assert.True(DevLogWindow.AtBottom(0f, viewport, 0));
    }
}
