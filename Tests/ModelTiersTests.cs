namespace AICore.Tests;

public class ModelTiersTests
{
    [Fact]
    public void Custom_and_mini_are_always_offered()
    {
        var tiers = ModelTiers.Available(0);
        Assert.Equal([AICoreSettings.ModelSize.MINI, AICoreSettings.ModelSize.CUSTOM], tiers.Keys.Order());
    }

    [Theory]
    [InlineData(4000, false, false, false)]
    [InlineData(4001, true, false, false)]
    [InlineData(8000, true, false, false)]
    [InlineData(8001, true, true, false)]
    [InlineData(20000, true, true, false)]
    [InlineData(20001, true, true, true)]
    public void Larger_tiers_unlock_above_their_vram_threshold(int vramMb, bool small, bool medium, bool large)
    {
        var tiers = ModelTiers.Available(vramMb);
        Assert.Equal(small, tiers.ContainsKey(AICoreSettings.ModelSize.SMALL));
        Assert.Equal(medium, tiers.ContainsKey(AICoreSettings.ModelSize.MEDIUM));
        Assert.Equal(large, tiers.ContainsKey(AICoreSettings.ModelSize.LARGE));
    }

    [Fact]
    public void Every_tier_has_a_translation_key_suffix_and_falls_back_to_the_enum_name()
    {
        var tiers = ModelTiers.Available(int.MaxValue);
        Assert.Equal(Enum.GetValues<AICoreSettings.ModelSize>().Order(), tiers.Keys.Order());
        Assert.Equal("Large", ModelTiers.NameOf(tiers, AICoreSettings.ModelSize.LARGE));
        Assert.Equal("LARGE", ModelTiers.NameOf(ModelTiers.Available(0), AICoreSettings.ModelSize.LARGE));
    }
}
