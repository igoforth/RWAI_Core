using UnityEngine;

namespace AICore.Tests;

public class ShelfLayoutTests
{
    // The content rect Dialog_ModSettings hands the page, and the narrower one an inline host would.
    private static Rect Host => new(0f, 0f, 864f, 584f);
    private static Rect InlineHost => new(0f, 0f, 437f, 504f);

    [Fact]
    public void Bar_takes_the_top_and_the_content_follows_after_a_gap()
    {
        var (bar, content) = ShelfLayout.Split(Host);

        Assert.Equal(new Rect(0f, 0f, 864f, ShelfLayout.BarHeight), bar);
        Assert.Equal(bar.yMax + ShelfLayout.Gap, content.y);
        Assert.Equal(Host.yMax, content.yMax);
        Assert.Equal(Host.width, content.width);
    }

    [Theory]
    [InlineData(864f, 2)]
    [InlineData(437f, 1)]
    [InlineData(1000f, 3)]
    public void Columns_are_as_many_as_fit_the_minimum_card_width(float width, int columns)
    {
        var layout = ShelfLayout.Compute(new Rect(0f, 0f, width, 540f), 2, withHint: false);

        Assert.Equal(columns, layout.Columns);
    }

    [Fact]
    public void Cards_fill_the_width_in_equal_columns_with_a_gutter_between()
    {
        var layout = ShelfLayout.Compute(new Rect(0f, 0f, 864f, 540f), 2, withHint: false);

        Assert.Equal((864f - ShelfLayout.Gutter) / 2, layout.CardWidth);
        Assert.Equal(0f, layout.Cards[0].x);
        Assert.Equal(layout.Cards[0].xMax + ShelfLayout.Gutter, layout.Cards[1].x);
        Assert.Equal(864f, layout.Cards[1].xMax);
        Assert.All(layout.Cards, card => Assert.Equal(ShelfLayout.CardHeight, card.height));
    }

    [Fact]
    public void Rows_wrap_at_the_column_count_with_a_fixed_pitch()
    {
        var layout = ShelfLayout.Compute(new Rect(0f, 0f, 864f, 540f), 6, withHint: false);

        Assert.Equal(0f, layout.Cards[2].x);
        Assert.Equal(ShelfLayout.CardHeight + ShelfLayout.Gutter, layout.Cards[2].y);
        Assert.Equal(2 * (ShelfLayout.CardHeight + ShelfLayout.Gutter), layout.Cards[4].y);
        Assert.Equal(layout.Cards[5].yMax, layout.View.height);
    }

    [Fact]
    public void Six_cards_fit_the_dialog_without_scrolling()
    {
        var (_, content) = ShelfLayout.Split(Host);
        var layout = ShelfLayout.Compute(content, 6, withHint: false);

        Assert.Equal(2, layout.Columns);
        Assert.True(layout.View.height <= content.height);
        Assert.Equal(content.width, layout.View.width);
    }

    [Fact]
    public void Scrollbar_is_reserved_only_when_the_rows_overflow()
    {
        var (_, content) = ShelfLayout.Split(Host);
        var fits = ShelfLayout.Compute(content, 6, withHint: false);
        var overflows = ShelfLayout.Compute(content, 7, withHint: false);

        Assert.Equal(content.width, fits.View.width);
        Assert.Equal(content.width - ShelfLayout.ScrollbarWidth, overflows.View.width);
        Assert.True(overflows.View.height > content.height);
        Assert.Equal((content.width - ShelfLayout.ScrollbarWidth - ShelfLayout.Gutter) / 2, overflows.CardWidth);
    }

    [Fact]
    public void Narrow_host_gets_one_full_width_column()
    {
        var (_, content) = ShelfLayout.Split(InlineHost);
        var layout = ShelfLayout.Compute(content, 2, withHint: false);

        Assert.Equal(1, layout.Columns);
        Assert.Equal(content.width, layout.CardWidth);
        Assert.Equal(ShelfLayout.CardHeight + ShelfLayout.Gutter, layout.Cards[1].y);
    }

    [Fact]
    public void Hint_sits_under_the_last_row_and_extends_the_view()
    {
        var shelf = new Rect(0f, 0f, 864f, 540f);
        var without = ShelfLayout.Compute(shelf, 1, withHint: false);
        var with = ShelfLayout.Compute(shelf, 1, withHint: true);

        Assert.Equal(0f, without.Hint.height);
        Assert.Equal(without.Cards[0].yMax, without.View.height);
        Assert.Equal(with.Cards[0].yMax + ShelfLayout.Gutter, with.Hint.y);
        Assert.Equal(ShelfLayout.HintHeight, with.Hint.height);
        Assert.Equal(with.Hint.yMax, with.View.height);
    }

    [Fact]
    public void Empty_shelf_has_no_cards_and_a_zero_height_view()
    {
        var layout = ShelfLayout.Compute(new Rect(0f, 0f, 864f, 540f), 0, withHint: false);

        Assert.Empty(layout.Cards);
        Assert.Equal(0f, layout.View.height);
    }

    [Fact]
    public void Card_parts_stack_banner_name_and_status_inside_the_card()
    {
        var card = new Rect(10f, 20f, 418f, ShelfLayout.CardHeight);
        var parts = ShelfLayout.Parts(card);

        Assert.Equal(new Rect(10f, 20f, 418f, ShelfLayout.BannerHeight), parts.Banner);
        Assert.Equal(parts.Banner.yMax + ShelfLayout.CardPadding, parts.Name.y);
        Assert.Equal(card.x + ShelfLayout.CardPadding, parts.Name.x);
        Assert.Equal(parts.Name.yMax, parts.Status.y);
        Assert.Equal(card.yMax - ShelfLayout.CardPadding, parts.Status.yMax);
        Assert.Equal(parts.Banner.xMax - ShelfLayout.CardPadding, parts.Dot.xMax);
        Assert.Equal(parts.Banner.y + ShelfLayout.CardPadding, parts.Dot.y);
    }

    [Fact]
    public void Page_sits_under_the_back_row()
    {
        var (_, content) = ShelfLayout.Split(Host);
        var layout = ShelfLayout.Page(content);

        Assert.Equal(new Rect(content.x, content.y, ShelfLayout.BackButtonWidth, ShelfLayout.BackRowHeight), layout.Back);
        Assert.Equal(layout.Back.xMax + ShelfLayout.Gap, layout.Title.x);
        Assert.Equal(content.xMax, layout.Title.xMax);
        Assert.Equal(layout.Back.yMax + ShelfLayout.Gap, layout.Page.y);
        Assert.Equal(content.yMax, layout.Page.yMax);
        Assert.Equal(content.width, layout.Page.width);
    }

    [Fact]
    public void Heights_never_go_negative_in_a_tiny_host()
    {
        var (_, content) = ShelfLayout.Split(new Rect(0f, 0f, 300f, 20f));
        var page = ShelfLayout.Page(content);

        Assert.Equal(0f, content.height);
        Assert.Equal(0f, page.Page.height);
    }

    [Fact]
    public void Split_with_account_rows_puts_the_strip_between_the_bar_and_the_content()
    {
        var (bar, accounts, content) = ShelfLayout.Split(Host, 2);
        Assert.Equal(ShelfLayout.BarHeight, bar.height);
        Assert.Equal(bar.yMax + ShelfLayout.Gap, accounts.y);
        Assert.Equal(2 * ShelfLayout.AccountRowHeight, accounts.height);
        Assert.Equal(accounts.yMax + ShelfLayout.Gap, content.y);
        Assert.Equal(Host.yMax, content.yMax);

        var (bar0, accounts0, content0) = ShelfLayout.Split(Host, 0);
        Assert.Equal(0f, accounts0.height);
        var (plainBar, plainContent) = ShelfLayout.Split(Host);
        Assert.Equal((plainBar, plainContent), (bar0, content0));
    }

    [Fact]
    public void A_wide_banner_keeps_its_left_edge_and_full_height()
    {
        var crop = ShelfLayout.BannerCrop(new Rect(0f, 0f, 300f, 90f), 1024f, 200f);

        Assert.Equal(0f, crop.x);
        Assert.Equal(0f, crop.y);
        Assert.Equal(1f, crop.height);
        Assert.Equal(300f / 90f / (1024f / 200f), crop.width, 5);
    }

    [Fact]
    public void A_tall_banner_keeps_its_full_width_and_middle_band()
    {
        var crop = ShelfLayout.BannerCrop(new Rect(0f, 0f, 300f, 90f), 1024f, 1024f);

        Assert.Equal(0f, crop.x);
        Assert.Equal(1f, crop.width);
        Assert.Equal(0.3f, crop.height, 5);
        Assert.Equal(0.35f, crop.y, 5);
    }

    [Fact]
    public void A_banner_at_the_card_aspect_is_drawn_whole()
    {
        Assert.Equal(new Rect(0f, 0f, 1f, 1f), ShelfLayout.BannerCrop(new Rect(0f, 0f, 300f, 90f), 600f, 180f));
    }
}
