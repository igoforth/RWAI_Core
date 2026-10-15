namespace AICore.Tests;

public class StableHashTests
{
    [Theory]
    [InlineData("", 0x811c9dc5u)]
    [InlineData("a", 0xe40c292cu)]
    [InlineData("foobar", 0xbf9cf968u)]
    public void Matches_published_fnv1a_32_vectors(string text, uint expected)
    {
        Assert.Equal(unchecked((int)expected), StableHash.Fnv1a32(text));
    }

    [Fact]
    public void Is_deterministic_and_distinguishes_thing_ids()
    {
        Assert.Equal(StableHash.Fnv1a32("SculptureGrand5070"), StableHash.Fnv1a32("SculptureGrand5070"));
        Assert.NotEqual(StableHash.Fnv1a32("SculptureGrand5070"), StableHash.Fnv1a32("SculptureGrand5071"));
    }

    [Fact]
    public void Hashes_utf8_bytes()
    {
        Assert.NotEqual(StableHash.Fnv1a32("雕塑"), StableHash.Fnv1a32("??"));
    }

    [Fact]
    public void Rejects_null()
    {
        Assert.Throws<ArgumentNullException>(() => StableHash.Fnv1a32(null!));
    }
}
