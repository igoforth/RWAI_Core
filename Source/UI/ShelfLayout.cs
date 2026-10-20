using UnityEngine;

namespace AICore;

// The parts of one card: the banner across the top, the name and status lines under it, and the attention
// dot in the banner's top-right corner.
public sealed record CardParts(Rect Banner, Rect Name, Rect Status, Rect Dot);

// An open card's page: the back button and the card's title on one row, the page below.
public sealed record PageLayout(Rect Back, Rect Title, Rect Page);

// Where the settings page's parts go, with no drawing: the status bar across the top, and under it either
// the shelf (a grid of equal cards in as many columns as fit, scrolled when the rows overflow) or an open
// card's page. Card rects are in the scroll view's own coordinates, so the first card sits at the origin.
public sealed record ShelfLayout(Rect View, int Columns, IReadOnlyList<Rect> Cards, Rect Hint)
{
    public const float BarHeight = 36f;
    public const float Gap = 8f;
    public const float BannerHeight = 90f;
    public const float NameHeight = 24f;
    public const float StatusHeight = 22f;
    public const float CardPadding = 6f;
    public const float CardHeight = BannerHeight + NameHeight + StatusHeight + (2 * CardPadding);
    public const float Gutter = 12f;
    public const float ScrollbarWidth = 16f;
    public const float MinCardWidth = 300f;
    public const float HintHeight = 22f;
    public const float DotSize = 11f;
    public const float BackRowHeight = 30f;
    public const float BackButtonWidth = 100f;

    public float CardWidth => Cards.Count > 0 ? Cards[0].width : View.width;

    public const float AccountRowHeight = 26f;

    // The status bar across the top and the content rect below it.
    public static (Rect Bar, Rect Content) Split(Rect inRect)
    {
        var (bar, _, content) = Split(inRect, 0);
        return (bar, content);
    }

    // The status bar, the accounts strip (one row per hosted provider, nothing when there are none) and the content.
    public static (Rect Bar, Rect Accounts, Rect Content) Split(Rect inRect, int accountRows)
    {
        Rect bar = new(inRect.x, inRect.y, inRect.width, BarHeight);
        var accountsHeight = accountRows > 0 ? accountRows * AccountRowHeight : 0f;
        Rect accounts = new(inRect.x, bar.yMax + (accountRows > 0 ? Gap : 0f), inRect.width, accountsHeight);
        var contentY = (accountRows > 0 ? accounts.yMax : bar.yMax) + Gap;
        Rect content = new(inRect.x, contentY, inRect.width, Math.Max(0f, inRect.yMax - contentY));
        return (bar, accounts, content);
    }

    // The grid for cardCount cards in the shelf rect. withHint adds a line under the last row; a scrollbar
    // is reserved only when the rows overflow the shelf.
    public static ShelfLayout Compute(Rect shelf, int cardCount, bool withHint, float minCardWidth = MinCardWidth)
    {
        var layout = Grid(shelf.width, cardCount, withHint, minCardWidth);
        return layout.View.height > shelf.height
            ? Grid(shelf.width - ScrollbarWidth, cardCount, withHint, minCardWidth)
            : layout;
    }

    public static CardParts Parts(Rect card)
    {
        Rect banner = new(card.x, card.y, card.width, BannerHeight);
        Rect name = new(card.x + CardPadding, banner.yMax + CardPadding, card.width - (2 * CardPadding), NameHeight);
        Rect status = new(name.x, name.yMax, name.width, StatusHeight);
        Rect dot = new(banner.xMax - CardPadding - DotSize, banner.y + CardPadding, DotSize, DotSize);
        return new CardParts(banner, name, status, dot);
    }

    // The part of a banner texture that fills the banner rect at its own aspect: the full height and the left
    // part of a wider image, or the full width and the middle band of a taller one. In Unity's texture
    // coordinates, which run from 0 to 1 with y upwards, for GUI.DrawTextureWithTexCoords.
    public static Rect BannerCrop(Rect banner, float textureWidth, float textureHeight)
    {
        if (banner.width <= 0f || banner.height <= 0f || textureWidth <= 0f || textureHeight <= 0f)
            return new Rect(0f, 0f, 1f, 1f);
        var rectAspect = banner.width / banner.height;
        var textureAspect = textureWidth / textureHeight;
        if (textureAspect >= rectAspect) return new Rect(0f, 0f, rectAspect / textureAspect, 1f);
        var height = textureAspect / rectAspect;
        return new Rect(0f, (1f - height) / 2f, 1f, height);
    }

    public static PageLayout Page(Rect content)
    {
        Rect back = new(content.x, content.y, BackButtonWidth, BackRowHeight);
        Rect title = new(back.xMax + Gap, content.y, Math.Max(0f, content.width - back.width - Gap), BackRowHeight);
        Rect page = new(content.x, back.yMax + Gap, content.width, Math.Max(0f, content.yMax - back.yMax - Gap));
        return new PageLayout(back, title, page);
    }

    private static ShelfLayout Grid(float width, int cardCount, bool withHint, float minCardWidth)
    {
        var columns = Math.Max(1, (int)Math.Floor((width + Gutter) / (minCardWidth + Gutter)));
        var cardWidth = (width - ((columns - 1) * Gutter)) / columns;

        var cards = new Rect[cardCount];
        for (var i = 0; i < cardCount; i++)
        {
            var column = i % columns;
            var row = i / columns;
            cards[i] = new Rect(column * (cardWidth + Gutter), row * (CardHeight + Gutter), cardWidth, CardHeight);
        }

        var rows = (cardCount + columns - 1) / columns;
        var rowsHeight = rows == 0 ? 0f : (rows * CardHeight) + ((rows - 1) * Gutter);
        Rect hint = new(0f, rows == 0 ? 0f : rowsHeight + Gutter, width, withHint ? HintHeight : 0f);
        var viewHeight = withHint ? hint.yMax : rowsHeight;
        return new ShelfLayout(new Rect(0f, 0f, width, viewHeight), columns, cards, hint);
    }
}
