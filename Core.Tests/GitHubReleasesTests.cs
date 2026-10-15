using System.Text.Json;
using System.Text.RegularExpressions;

namespace AICore.Tests;

public class GitHubReleasesTests
{
    private const string LlamafileRelease = """
        {
          "tag_name": "0.8.13",
          "assets": [
            { "name": "llamafile-bench-0.8.13", "browser_download_url": "https://example.test/bench" },
            { "name": "llamafile-0.8.13", "browser_download_url": "https://example.test/llamafile" },
            { "name": "llamafile-0.8.13.zip", "browser_download_url": "https://example.test/llamafile.zip" }
          ]
        }
        """;

    [Fact]
    public void Parse_reads_tag_and_assets_in_order()
    {
        using var json = JsonDocument.Parse(LlamafileRelease);
        var release = GitHubReleaseClient.Parse(json.RootElement);
        Assert.Equal("0.8.13", release.TagName);
        Assert.Equal(["llamafile-bench-0.8.13", "llamafile-0.8.13", "llamafile-0.8.13.zip"], release.Assets.Select(a => a.Name));
    }

    [Fact]
    public void ResolveAsset_returns_the_first_match()
    {
        using var json = JsonDocument.Parse(LlamafileRelease);
        var release = GitHubReleaseClient.Parse(json.RootElement);
        Assert.Equal(new Uri("https://example.test/llamafile"), release.ResolveAsset(RuntimeCatalog.Llamafile.NamePattern));
    }

    [Fact]
    public void ResolveAsset_throws_when_nothing_matches()
    {
        using var json = JsonDocument.Parse(LlamafileRelease);
        var release = GitHubReleaseClient.Parse(json.RootElement);
        var ex = Assert.Throws<ReleaseAssetNotFoundException>(() => release.ResolveAsset(new Regex("^AIServer")));
        Assert.Contains("0.8.13", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Parse_tolerates_a_release_without_assets()
    {
        using var json = JsonDocument.Parse("""{ "tag_name": "v1.0.0" }""");
        var release = GitHubReleaseClient.Parse(json.RootElement);
        Assert.Equal("v1.0.0", release.TagName);
        Assert.Empty(release.Assets);
    }

    [Fact]
    public async Task GetLatestAsync_calls_the_releases_endpoint_with_the_user_agent()
    {
        var handler = new FakeHttpHandler().Json(GitHubReleaseClient.LatestReleaseUrl("igoforth/RWAILib"), """{ "tag_name": "v0.9.0", "assets": [] }""");
        using var http = handler.CreateClient();
        var client = new GitHubReleaseClient(http);

        var release = await client.GetLatestAsync("igoforth/RWAILib", CancellationToken.None);

        Assert.Equal("v0.9.0", release.TagName);
        var request = Assert.Single(handler.Requests);
        Assert.Equal("https://api.github.com/repos/igoforth/RWAILib/releases/latest", request.RequestUri!.AbsoluteUri);
        Assert.Contains(request.Headers.UserAgent, ua => ua.Product?.Name == "igoforth" || ua.ToString().Contains("RWAILib", StringComparison.Ordinal));
    }

    [Fact]
    public async Task GetLatestAsync_surfaces_http_failures()
    {
        var handler = new FakeHttpHandler().Status(GitHubReleaseClient.LatestReleaseUrl("igoforth/RWAILib"), System.Net.HttpStatusCode.Forbidden);
        using var http = handler.CreateClient();
        var client = new GitHubReleaseClient(http);
        await Assert.ThrowsAsync<HttpRequestException>(() => client.GetLatestAsync("igoforth/RWAILib", CancellationToken.None));
    }

    private static GitHubRelease Release(string tag, bool prerelease = false, bool draft = false, bool withServer = true) =>
        new(tag, withServer ? [new GitHubAsset("AIServer.pyz", new Uri("https://example.test/" + tag))] : [new GitHubAsset("bootstrap.py", new Uri("https://example.test/b"))], draft, prerelease);

    [Fact]
    public void Choose_takes_the_highest_regular_release_and_skips_drafts_odd_tags_and_assetless_releases()
    {
        GitHubRelease[] releases =
        [
            Release("v1.2.0-beta.1", prerelease: true),
            Release("v1.1.0"),
            Release("v1.3.0", draft: true),
            Release("nightly-2026-10-15"),
            Release("v1.4.0", withServer: false),
            Release("v1.0.5"),
        ];
        Assert.Equal("v1.1.0", ServerReleases.Choose(releases, includePrereleases: false)!.TagName);
        Assert.Equal("v1.2.0-beta.1", ServerReleases.Choose(releases, includePrereleases: true)!.TagName);
        Assert.Null(ServerReleases.Choose([Release("v2.0.0", prerelease: true)], includePrereleases: false));
        Assert.Null(ServerReleases.Choose([], includePrereleases: true));
        // a regular release above a prerelease wins even with test versions on
        Assert.Equal("v1.5.0", ServerReleases.Choose([Release("v1.2.0-beta.1", prerelease: true), Release("v1.5.0")], includePrereleases: true)!.TagName);
    }

    [Fact]
    public async Task GetReleasesAsync_reads_the_list_with_its_flags()
    {
        var handler = new FakeHttpHandler().Json(GitHubReleaseClient.ReleasesUrl("igoforth/RWAILib"), """
            [ { "tag_name": "v0.9.1-alpha", "draft": false, "prerelease": true, "assets": [ { "name": "AIServer.pyz", "browser_download_url": "https://example.test/a" } ] },
              { "tag_name": "v0.9.0", "prerelease": false, "assets": [] },
              { "tag_name": "v0.9.2", "draft": true, "assets": [] } ]
            """);
        using var http = handler.CreateClient();

        var releases = await new GitHubReleaseClient(http).GetReleasesAsync("igoforth/RWAILib", CancellationToken.None);

        Assert.Equal(["v0.9.1-alpha", "v0.9.0", "v0.9.2"], releases.Select(r => r.TagName));
        Assert.Equal([true, false, false], releases.Select(r => r.Prerelease));
        Assert.Equal([false, false, true], releases.Select(r => r.Draft));
        Assert.True(releases[0].HasAsset(RuntimeCatalog.Server.NamePattern));
        Assert.Contains("per_page=30", handler.Requests.Single().RequestUri!.Query, StringComparison.Ordinal);
    }

    [Fact]
    public void The_llamafile_pattern_takes_the_bare_binary_only()
    {
        Assert.Matches(RuntimeCatalog.Llamafile.NamePattern, "llamafile-0.8.13");
        Assert.DoesNotMatch(RuntimeCatalog.Llamafile.NamePattern, "llamafile-0.8.13.zip");
        Assert.DoesNotMatch(RuntimeCatalog.Llamafile.NamePattern, "llamafile-0.8.13-thin");
    }
}
