namespace AICore.Tests;

public class SettingsCardsTests
{
    private sealed class FakeProvider(string title, int order = SettingsCards.DefaultOrder) : ISettingsCardProvider
    {
        public int Reads { get; private set; }

        public SettingsCard SettingsCard
        {
            get
            {
                Reads++;
                return new SettingsCard(title, null, () => "", null, order);
            }
        }
    }

    [Fact]
    public void Cards_sort_by_order_then_by_title()
    {
        var cards = SettingsCards.Collect(
        [
            new FakeProvider("Narrator"),
            new FakeProvider("Runtime", SettingsCards.RuntimeOrder),
            new FakeProvider("Backstories"),
            new FakeProvider("Items"),
        ]);

        Assert.Equal(["Runtime", "Backstories", "Items", "Narrator"], cards.Select(card => card.Title));
    }

    [Fact]
    public void Title_ties_break_ordinally_so_the_order_is_stable_across_cultures()
    {
        var cards = SettingsCards.Collect([new FakeProvider("b"), new FakeProvider("A"), new FakeProvider("a")]);

        Assert.Equal(["A", "a", "b"], cards.Select(card => card.Title));
    }

    [Fact]
    public void Each_provider_is_read_once()
    {
        var provider = new FakeProvider("Items");

        var cards = SettingsCards.Collect([provider, new FakeProvider("Runtime", SettingsCards.RuntimeOrder)]);

        Assert.Equal(1, provider.Reads);
        Assert.Equal(2, cards.Count);
    }

    private sealed class BrokenProvider : ISettingsCardProvider
    {
        public SettingsCard SettingsCard => throw new InvalidOperationException("not today");
    }

    [Fact]
    public void A_provider_that_throws_is_left_out()
    {
        var cards = SettingsCards.Collect([new BrokenProvider(), new FakeProvider("Items")]);

        Assert.Equal(["Items"], cards.Select(card => card.Title));
    }

    [Fact]
    public void No_providers_gives_an_empty_shelf()
    {
        Assert.Empty(SettingsCards.Collect([]));
    }

    [Fact]
    public void Cards_default_to_the_feature_order_with_no_attention_and_no_tooltip()
    {
        var card = new SettingsCard("Items", null, () => "", null);

        Assert.Equal(SettingsCards.DefaultOrder, card.Order);
        Assert.True(card.Order > SettingsCards.RuntimeOrder);
        Assert.Null(card.NeedsAttention);
        Assert.Null(card.Tooltip);
        Assert.Null(card.Page);
    }
}
