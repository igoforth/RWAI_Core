using UnityEngine;

namespace AICore;

// Where the feed window's parts go, with no drawing: the tab row, the toolbar, the filter row, the listing, and
// below it the drag border and detail pane when a row is selected. Rows are a fixed height, so the listing draws
// only the rows the scroll position shows (VisibleRows) and the content height is arithmetic.
public sealed record DevLogLayout(Rect Tabs, Rect Toolbar, Rect Filter, Rect Listing, Rect DetailBorder, Rect Detail)
{
    public const float TabHeight = 24f;
    public const float ToolbarHeight = 24f;
    public const float FilterHeight = 24f;
    public const float RowHeight = 18f;
    public const float Gap = 4f;
    public const float DetailBorderHeight = 7f;
    public const float DetailMinHeight = 60f;
    public const float ListingMinHeight = 80f;
    public const float DefaultDetailHeight = 140f;
    public const float ScrollbarWidth = 16f;

    public static DevLogLayout Compute(Rect inRect, bool detailOpen, float detailHeight)
    {
        Rect tabs = new(inRect.x, inRect.y, inRect.width, TabHeight);
        Rect toolbar = new(inRect.x, tabs.yMax + Gap, inRect.width, ToolbarHeight);
        Rect filter = new(inRect.x, toolbar.yMax + Gap, inRect.width, FilterHeight);
        var listingTop = filter.yMax + Gap;
        var detail = detailOpen ? ClampDetail(detailHeight, inRect, listingTop) : 0f;
        var listingBottom = inRect.yMax - (detailOpen ? detail + DetailBorderHeight : 0f);
        Rect listing = new(inRect.x, listingTop, inRect.width, Math.Max(0f, listingBottom - listingTop));
        Rect border = new(inRect.x, listing.yMax, inRect.width, detailOpen ? DetailBorderHeight : 0f);
        Rect detailRect = new(inRect.x, border.yMax, inRect.width, detail);
        return new DevLogLayout(tabs, toolbar, filter, listing, border, detailRect);
    }

    // The detail pane keeps its minimum and leaves the listing its minimum.
    public static float ClampDetail(float wanted, Rect inRect, float listingTop)
    {
        var most = inRect.yMax - listingTop - ListingMinHeight - DetailBorderHeight;
        return Math.Clamp(wanted, DetailMinHeight, Math.Max(DetailMinHeight, most));
    }

    public static float ContentHeight(int rowCount) => rowCount * RowHeight;

    // The rows a viewport shows at a scroll position: the first index and how many, clipped to the row count.
    public static (int First, int Count) VisibleRows(float scrollY, float viewportHeight, int rowCount)
    {
        if (rowCount <= 0 || viewportHeight <= 0f) return (0, 0);
        var first = Math.Clamp((int)(scrollY / RowHeight), 0, rowCount - 1);
        var count = Math.Min(rowCount - first, (int)Math.Ceiling(viewportHeight / RowHeight) + 1);
        return (first, count);
    }

    public static Rect RowRect(Rect listing, int index) => new(0f, index * RowHeight, listing.width - ScrollbarWidth, RowHeight);
}

// The columns of one feed row, left to right; the message takes the rest and is indented by the span depth.
public sealed record DevLogColumns(Rect Time, Rect Tick, Rect Thread, Rect Category, Rect Level, Rect Fold, Rect Message)
{
    public const float TimeWidth = 76f;
    public const float TickWidth = 54f;
    public const float ThreadWidth = 40f;
    public const float CategoryWidth = 82f;
    public const float LevelWidth = 50f;
    public const float FoldWidth = 14f;
    public const float Indent = 12f;
    public const float Spacing = 4f;

    public static DevLogColumns Compute(Rect row, int depth, bool hasFold)
    {
        var x = row.x + Spacing;
        Rect time = new(x, row.y, TimeWidth, row.height);
        x = time.xMax + Spacing;
        Rect tick = new(x, row.y, TickWidth, row.height);
        x = tick.xMax + Spacing;
        Rect thread = new(x, row.y, ThreadWidth, row.height);
        x = thread.xMax + Spacing;
        Rect category = new(x, row.y, CategoryWidth, row.height);
        x = category.xMax + Spacing;
        Rect level = new(x, row.y, LevelWidth, row.height);
        x = level.xMax + Spacing + (depth * Indent);
        Rect fold = new(x, row.y, hasFold ? FoldWidth : 0f, row.height);
        x = fold.xMax + (hasFold ? Spacing : 0f);
        Rect message = new(x, row.y, Math.Max(0f, row.xMax - x), row.height);
        return new DevLogColumns(time, tick, thread, category, level, fold, message);
    }
}
