using NuGet.Versioning;

namespace AICore.Tests;

public class RuntimeInstallTests
{
    [Theory]
    [InlineData("v0.2.3-alpha", "0.2.3-alpha")]
    [InlineData("0.2.3-alpha", "0.2.3-alpha")]
    [InlineData("  v1.0.0\n", "1.0.0")]
    public void ParseVersion_strips_the_v_prefix_and_whitespace(string raw, string expected)
    {
        Assert.Equal(SemanticVersion.Parse(expected), RuntimeInstall.ParseVersion(raw));
    }

    [Fact]
    public void ParseVersion_orders_prereleases_before_releases()
    {
        Assert.True(RuntimeInstall.ParseVersion("v0.2.3-alpha") < RuntimeInstall.ParseVersion("v0.2.3"));
        Assert.True(RuntimeInstall.ParseVersion("v0.2.3") < RuntimeInstall.ParseVersion("v0.3.0-alpha"));
    }

    [Fact]
    public void ServerVersion_has_a_floor_before_install_and_reads_the_pin_after()
    {
        var root = Path.Combine(Path.GetTempPath(), "rwai-install-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var layout = new RuntimeLayout(root);
            Assert.Equal(SemanticVersion.Parse("0.1.0-alpha"), new RuntimeInstall(layout).ServerVersion);

            File.WriteAllText(layout.Version, "v0.4.0\n");
            Assert.Equal(SemanticVersion.Parse("0.4.0"), new RuntimeInstall(layout).ServerVersion);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task An_update_is_available_when_no_version_is_pinned()
    {
        var root = Path.Combine(Path.GetTempPath(), "rwai-install-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            Assert.True(await new RuntimeInstall(new RuntimeLayout(root)).UpdateAvailableAsync(CancellationToken.None));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Delete_empties_the_runtime_directory_and_forgets_the_version()
    {
        var root = Path.Combine(Path.GetTempPath(), "rwai-install-" + Guid.NewGuid().ToString("N"));
        var layout = new RuntimeLayout(root);
        Directory.CreateDirectory(layout.Bin);
        File.WriteAllText(layout.Version, "v0.4.0");
        var install = new RuntimeInstall(layout);
        Assert.Equal(SemanticVersion.Parse("0.4.0"), install.ServerVersion);
        try
        {
            install.Delete();

            Assert.True(Directory.Exists(root));
            Assert.False(Directory.Exists(layout.Bin));
            Assert.Equal(SemanticVersion.Parse("0.1.0-alpha"), install.ServerVersion);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
