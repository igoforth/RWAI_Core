using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AICore;

public sealed record GitHubAsset(string Name, Uri DownloadUrl);

public sealed record GitHubRelease(string TagName, IReadOnlyList<GitHubAsset> Assets, bool Draft = false, bool Prerelease = false)
{
    public Uri ResolveAsset(Regex namePattern)
    {
        ArgumentNullException.ThrowIfNull(namePattern);
        foreach (var asset in Assets)
            if (namePattern.IsMatch(asset.Name)) return asset.DownloadUrl;
        throw new ReleaseAssetNotFoundException(TagName, namePattern.ToString());
    }

    public bool HasAsset(Regex namePattern)
    {
        ArgumentNullException.ThrowIfNull(namePattern);
        return Assets.Any(asset => namePattern.IsMatch(asset.Name));
    }
}

// Which server release the installer takes. GitHub's "latest" is the newest release that is not a prerelease,
// and the 1.5 mod's installer relies on that, so 1.7 servers are published as prereleases while 1.5 lives;
// the choice is made from the release list instead: the highest version whose tag parses, that is not a draft,
// that carries the server archive, and that is a prerelease only when the player asked for test versions.
public static class ServerReleases
{
    public static GitHubRelease? Choose(IEnumerable<GitHubRelease> releases, bool includePrereleases)
    {
        ArgumentNullException.ThrowIfNull(releases);
        GitHubRelease? best = null;
        NuGet.Versioning.SemanticVersion? bestVersion = null;
        foreach (var release in releases)
        {
            if (release.Draft || (release.Prerelease && !includePrereleases)) continue;
            if (!release.HasAsset(RuntimeCatalog.Server.NamePattern)) continue;
            NuGet.Versioning.SemanticVersion version;
            try
            {
                version = RuntimeInstall.ParseVersion(release.TagName);
            }
            catch (ArgumentException)
            {
                continue;
            }
            if (bestVersion is null || version > bestVersion)
            {
                best = release;
                bestVersion = version;
            }
        }
        return best;
    }
}

#pragma warning disable CA1032 // the only way to construct this is with the release and pattern that failed
public sealed class ReleaseAssetNotFoundException(string tagName, string pattern)
    : Exception($"Release {tagName} has no asset matching {pattern}");
#pragma warning restore CA1032

public sealed class GitHubReleaseClient(HttpClient http)
{
    // One page of the release list is plenty: the newest releases come first.
    public const int ReleasesPageSize = 30;

    public static Uri LatestReleaseUrl(string repo) => new($"https://api.github.com/repos/{repo}/releases/latest");

    public static Uri ReleasesUrl(string repo) => new($"https://api.github.com/repos/{repo}/releases?per_page={ReleasesPageSize}");

    // The newest release that is not a prerelease, as GitHub defines "latest".
    public async Task<GitHubRelease> GetLatestAsync(string repo, CancellationToken token)
    {
        using var json = await GetJsonAsync(LatestReleaseUrl(repo), token).ConfigureAwait(false);
        return Parse(json.RootElement);
    }

    // The newest page of releases, prereleases and drafts included, newest first.
    public async Task<IReadOnlyList<GitHubRelease>> GetReleasesAsync(string repo, CancellationToken token)
    {
        using var json = await GetJsonAsync(ReleasesUrl(repo), token).ConfigureAwait(false);
        return [.. json.RootElement.EnumerateArray().Select(Parse)];
    }

    private async Task<JsonDocument> GetJsonAsync(Uri url, CancellationToken token)
    {
        using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        _ = response.EnsureSuccessStatusCode();
        var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        await using (stream.ConfigureAwait(false))
        {
            return await JsonDocument.ParseAsync(stream, cancellationToken: token).ConfigureAwait(false);
        }
    }

    public static GitHubRelease Parse(JsonElement release)
    {
        var tag = release.GetProperty("tag_name").GetString()
            ?? throw new JsonException("release has no tag_name");
        var draft = release.TryGetProperty("draft", out var draftFlag) && draftFlag.ValueKind == JsonValueKind.True;
        var prerelease = release.TryGetProperty("prerelease", out var prereleaseFlag) && prereleaseFlag.ValueKind == JsonValueKind.True;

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
        return new GitHubRelease(tag, assets, draft, prerelease);
    }
}
