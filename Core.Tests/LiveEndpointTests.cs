namespace AICore.Tests;

// Talks to GitHub for real. Runs only when RWAI_NETWORK_TESTS is set, so the default suite stays offline; run it
// before a release to confirm the catalog still matches reality.
public class LiveEndpointTests
{
    private static bool Enabled => Environment.GetEnvironmentVariable("RWAI_NETWORK_TESTS") is not null;

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(RuntimeCatalog.UserAgent);
        return client;
    }

    [Fact]
    public async Task The_pinned_llamafile_release_is_published()
    {
        if (!Enabled) return;
        using var http = CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Head, RuntimeCatalog.Llamafile.Url);
        using var response = await http.SendAsync(request, CancellationToken.None);

        Assert.True(response.IsSuccessStatusCode, $"{RuntimeCatalog.Llamafile.Url} answered {(int)response.StatusCode}");
        Assert.True(response.Content.Headers.ContentLength is > 100_000_000, "llamafile is hundreds of megabytes");
    }
}
