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
            Assert.Equal("0.1.0-alpha", new RuntimeInstall(layout).ServerVersion);

            File.WriteAllText(layout.Version, "v0.4.0\n");
            Assert.Equal("0.4.0", new RuntimeInstall(layout).ServerVersion);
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
        Assert.Equal("0.4.0", install.ServerVersion);
        try
        {
            install.Delete();

            Assert.True(Directory.Exists(root));
            Assert.False(Directory.Exists(layout.Bin));
            Assert.Equal("0.1.0-alpha", install.ServerVersion);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void A_hosted_provider_is_complete_with_the_runtime_files_alone()
    {
        var root = Path.Combine(Path.GetTempPath(), "rwai-install-" + Guid.NewGuid().ToString("N"));
        try
        {
            var layout = new RuntimeLayout(root);
            Directory.CreateDirectory(layout.Bin);
            Directory.CreateDirectory(layout.Models);
            foreach (var path in new[] { layout.Python, layout.Llamafile, layout.Server })
                File.WriteAllText(path, "x");
            File.WriteAllText(layout.Version, "v0.4.0");

            var provider = ModelProvider.ChatGpt;
            var install = new RuntimeInstall(layout, () => provider);
            Assert.True(install.HasRuntimeFiles);
            Assert.True(install.IsComplete(ModelSize.MINI));
            provider = ModelProvider.Local;
            Assert.False(install.IsComplete(ModelSize.MINI));
            Assert.False(new RuntimeInstall(layout).IsComplete(ModelSize.MINI));

            File.Delete(layout.Server);
            provider = ModelProvider.ChatGpt;
            Assert.False(install.IsComplete(ModelSize.MINI));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData("v0.9.0-alpha", false, false)] // a prerelease is installed, test versions off: v0.8.0 is below it, no downgrade
    [InlineData("v0.9.0-alpha", true, true)]   // test versions on: v0.9.1-beta is above
    [InlineData("v0.7.0", false, true)]        // a regular release above what is installed
    [InlineData("v0.8.0", false, false)]       // nothing newer among regular releases
    public async Task The_update_check_offers_only_what_the_installer_would_choose(string installed, bool includePrereleases, bool expected)
    {
        var root = Path.Combine(Path.GetTempPath(), "rwai-install-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var layout = new RuntimeLayout(root);
            File.WriteAllText(layout.Version, installed);
            var handler = new FakeHttpHandler().Json(GitHubReleaseClient.ReleasesUrl(RuntimeCatalog.ServerRepo), """
                [ { "tag_name": "v0.9.1-beta", "prerelease": true, "assets": [ { "name": "AIServer.pyz", "browser_download_url": "https://example.test/beta" } ] },
                  { "tag_name": "v0.8.0", "assets": [ { "name": "AIServer.pyz", "browser_download_url": "https://example.test/stable" } ] } ]
                """);
            using var http = handler.CreateClient();
            var install = new RuntimeInstall(layout, http, includePrereleases: () => includePrereleases);

            Assert.Equal(expected, await install.UpdateAvailableAsync(CancellationToken.None));
            Assert.Equal(installed.Contains("-alpha", StringComparison.Ordinal), install.IsPrerelease);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
