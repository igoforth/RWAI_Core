using AICore.Bridge;

namespace AICore.Bridge.Tests;

public class BridgePagingTests
{
    private static readonly IReadOnlyList<int> Numbers = [.. Enumerable.Range(1, 50)];

    [Fact]
    public void A_page_starts_at_the_offset_and_stops_at_the_limit()
    {
        var (items, page) = BridgePaging.Take(Numbers, 10, 5, n => new { n });

        Assert.Equal(5, items.Count);
        Assert.Equal(new PageInfo(10, 5, 50, 15), page);
    }

    [Fact]
    public void The_last_page_has_no_next_offset()
    {
        var (items, page) = BridgePaging.Take(Numbers, 48, 10, n => n);

        Assert.Equal(2, items.Count);
        Assert.Null(page.NextOffset);
        Assert.Equal(50, page.Total);
    }

    [Fact]
    public void The_character_budget_cuts_a_page_but_always_keeps_one_item()
    {
        var big = new string('x', 500);
        IReadOnlyList<string> items = [big, big, big];

        var (page1, info1) = BridgePaging.Take(items, 0, 10, s => s, maxChars: 1100);
        var (page2, info2) = BridgePaging.Take(items, 0, 10, s => s, maxChars: 10);

        Assert.Equal(2, page1.Count);
        Assert.Equal(2, info1.NextOffset);
        Assert.Single(page2);
        Assert.Equal(1, info2.NextOffset);
    }

    [Fact]
    public void Out_of_range_inputs_are_clamped()
    {
        var (items, page) = BridgePaging.Take(Numbers, 500, -1, n => n);
        Assert.Empty(items);
        Assert.Equal(new PageInfo(50, 0, 50, null), page);

        var (first, _) = BridgePaging.Take(Numbers, -5, 3, n => n);
        Assert.Equal([1, 2, 3], first.Cast<int>());
    }
}
