namespace AICore.Tests;

public class ToolsTests
{
    [Theory]
    [InlineData(999, "999")]
    [InlineData(1500, "1.5K")]
    [InlineData(150000, "150K")]
    [InlineData(2500000, "2.5M")]
    [InlineData(3000000000, "3B")]
    public void FormatNumber_abbreviates_by_magnitude(long value, string expected)
    {
        Assert.Equal(expected, Tools.FormatNumber(value));
    }

    [Theory]
    [InlineData("sculpture", "sculptures")]
    [InlineData("box", "boxes")]
    [InlineData("brush", "brushes")]
    [InlineData("berry", "berries")]
    [InlineData("day", "days")]
    [InlineData("knife", "knives")]
    [InlineData("wolf", "wolves")]
    public void SimplePluralize_applies_common_english_rules(string noun, string expected)
    {
        Assert.Equal(expected, Tools.SimplePluralize(noun));
    }

    [Theory]
    [InlineData("apple", "an")]
    [InlineData("Orchid", "an")]
    [InlineData("sculpture", "a")]
    [InlineData("  umbrella", "an")]
    [InlineData("", "")]
    [InlineData("   ", "")]
    public void GetIndefiniteArticleFor_uses_first_letter(string noun, string expected)
    {
        Assert.Equal(expected, Tools.GetIndefiniteArticleFor(noun));
    }

    [Fact]
    public void NonEmpty_is_false_for_null_and_empty()
    {
        Assert.False(((string?)null)!.NonEmpty());
        Assert.False("".NonEmpty());
        Assert.True("x".NonEmpty());
    }
}
