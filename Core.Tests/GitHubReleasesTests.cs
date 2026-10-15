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
}
