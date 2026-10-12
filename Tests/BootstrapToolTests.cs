using NuGet.Versioning;

namespace AICore.Tests;

public class BootstrapToolTests
{
    [Theory]
    [InlineData("v0.2.3-alpha", "0.2.3-alpha")]
    [InlineData("0.2.3-alpha", "0.2.3-alpha")]
    [InlineData("  v1.0.0\n", "1.0.0")]
    public void ParseVersion_strips_the_v_prefix_and_whitespace(string raw, string expected)
    {
        Assert.Equal(SemanticVersion.Parse(expected), BootstrapTool.ParseVersion(raw));
    }

    [Fact]
    public void ParseVersion_orders_prereleases_before_releases()
    {
        Assert.True(BootstrapTool.ParseVersion("v0.2.3-alpha") < BootstrapTool.ParseVersion("v0.2.3"));
        Assert.True(BootstrapTool.ParseVersion("v0.2.3") < BootstrapTool.ParseVersion("v0.3.0-alpha"));
    }

    [Fact]
    public void ServerVersion_has_a_floor_before_bootstrap()
    {
        Assert.Equal(SemanticVersion.Parse("0.1.0-alpha"), BootstrapTool.ServerVersion);
    }
}
