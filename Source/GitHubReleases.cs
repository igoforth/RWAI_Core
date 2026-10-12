using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AICore;

public sealed record GitHubAsset(string Name, Uri DownloadUrl);

public sealed record GitHubRelease(string TagName, IReadOnlyList<GitHubAsset> Assets)
{
    public Uri ResolveAsset(Regex namePattern)
    {
        foreach (var asset in Assets)
            if (namePattern.IsMatch(asset.Name)) return asset.DownloadUrl;
        throw new ReleaseAssetNotFoundException(TagName, namePattern.ToString());
    }
}

public sealed class ReleaseAssetNotFoundException(string tagName, string pattern)
    : Exception($"Release {tagName} has no asset matching {pattern}")
{
    public ReleaseAssetNotFoundException() : this("?", "?") { }
    public ReleaseAssetNotFoundException(string message) : this(message, "?") { }
    public ReleaseAssetNotFoundException(string message, Exception inner) : this(message, "?") { _ = inner; }
}

public sealed class GitHubReleaseClient(HttpClient http)
{
    public static Uri LatestReleaseUrl(string repo) => new($"https://api.github.com/repos/{repo}/releases/latest");

    public async Task<GitHubRelease> GetLatestAsync(string repo, CancellationToken token)
    {
        using var response = await http.GetAsync(LatestReleaseUrl(repo), HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        _ = response.EnsureSuccessStatusCode();
        using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        using var json = await JsonDocument.ParseAsync(stream, cancellationToken: token).ConfigureAwait(false);
        return Parse(json.RootElement);
    }

    public static GitHubRelease Parse(JsonElement release)
    {
        var tag = release.GetProperty("tag_name").GetString()
            ?? throw new JsonException("release has no tag_name");

        List<GitHubAsset> assets = [];
        if (release.TryGetProperty("assets", out var assetArray))
        {
            foreach (var asset in assetArray.EnumerateArray())
            {
                var name = asset.GetProperty("name").GetString();
                var url = asset.GetProperty("browser_download_url").GetString();
                if (name != null && url != null)
                    assets.Add(new GitHubAsset(name, new Uri(url)));
            }
        }
        return new GitHubRelease(tag, assets);
    }
}
