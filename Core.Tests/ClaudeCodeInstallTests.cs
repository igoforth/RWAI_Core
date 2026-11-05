using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using AICore.Providers;

namespace AICore.Tests;

public class ClaudeCodeInstallTests : IDisposable
{
    private const string Base = "https://releases.test/claude-code-releases";
    private const string Key = "linux-x64";
    private readonly string _root = Path.Combine(Path.GetTempPath(), "rwai-claude-install-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    private RuntimeLayout Layout => new(_root);

    // A fake of the release bucket: the channel files, each version's manifest and its binaries, with ranges.
    private sealed class Releases : HttpMessageHandler
    {
        public Dictionary<string, byte[]> Versions { get; } = new(StringComparer.Ordinal);

        public string Stable { get; set; } = "";

        public string? ChecksumOverride { get; set; }

        public List<string> Paths { get; } = [];

        public List<HttpRequestMessage> Requests { get; } = [];

        private JsonObject Manifest(string version)
        {
            var body = Versions[version];
            return new JsonObject
            {
                ["version"] = version,
                ["platforms"] = new JsonObject
                {
                    [Key] = new JsonObject { ["binary"] = "claude", ["checksum"] = ChecksumOverride ?? Convert.ToHexStringLower(SHA256.HashData(body)), ["size"] = body.Length },
                    ["win32-x64"] = new JsonObject { ["binary"] = "claude.exe", ["checksum"] = new string('0', 64), ["size"] = 1 },
                },
            };
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            var path = request.RequestUri!.AbsolutePath["/claude-code-releases/".Length..];
            Paths.Add(request.RequestUri.AbsolutePath);
            if (path is "stable" or "latest") return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Stable + "\n") });
            var slash = path.IndexOf('/', StringComparison.Ordinal);
            var version = slash < 0 ? path : path[..slash];
            var rest = slash < 0 ? "" : path[(slash + 1)..];
            if (!Versions.TryGetValue(version, out var body)) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            if (string.Equals(rest, "manifest.json", StringComparison.Ordinal))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Manifest(version).ToJsonString(), System.Text.Encoding.UTF8, "application/json") });
            if (string.Equals(rest, Key + "/claude", StringComparison.Ordinal))
            {
                if (request.Headers.Range?.Ranges.FirstOrDefault()?.From is long from)
                {
                    var slice = body[(int)from..];
                    var partial = new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = new ByteArrayContent(slice) };
                    partial.Content.Headers.ContentLength = slice.Length;
                    partial.Content.Headers.ContentRange = new ContentRangeHeaderValue(from, body.Length - 1, body.Length);
                    return Task.FromResult(partial);
                }
                var full = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body) };
                full.Content.Headers.ContentLength = body.Length;
                return Task.FromResult(full);
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }

    private static (Releases Bucket, HttpClient Http) Bucket(string stable, params (string Version, byte[] Body)[] versions)
    {
        var bucket = new Releases { Stable = stable };
        foreach (var (version, body) in versions) bucket.Versions[version] = body;
        return (bucket, new HttpClient(bucket, disposeHandler: true));
    }

    private ClaudeCodeInstaller Installer(HttpClient http) => new(Layout, http, Key, new Uri(Base));

    private string Binary => Path.Combine(_root, "bin", "claude", "claude");

    private static byte[] Random(int length) => RandomNumberGenerator.GetBytes(length);

    [Theory]
    [InlineData("Linux", "x86_64", false, false, "linux-x64")]
    [InlineData("Linux", "aarch64", false, false, "linux-arm64")]
    [InlineData("Linux", "x86_64", true, false, "linux-x64-musl")]
    [InlineData("Darwin", "arm64", false, false, "darwin-arm64")]
    [InlineData("Darwin", "x86_64", false, false, "darwin-x64")]
    [InlineData("Darwin", "x86_64", false, true, "darwin-arm64")]
    [InlineData("Windows", "AMD64", false, false, "win32-x64")]
    [InlineData("Windows", "ARM64", false, false, "win32-arm64")]
    [InlineData("Windows", "X64", false, false, "win32-x64")]
    public void The_platform_is_named_as_the_installer_script_names_it(string system, string machine, bool musl, bool rosetta, string expected)
    {
        Assert.Equal(expected, ClaudeCodePlatform.Key(system, machine, musl, rosetta));
        Assert.Equal(system == "Windows" ? "claude.exe" : "claude", ClaudeCodeManaged.BinaryName(expected));
    }

    [Fact]
    public void A_platform_without_a_build_is_refused()
    {
        var processor = Assert.Throws<ClaudeInstallException>(() => ClaudeCodePlatform.Key("Linux", "riscv64", musl: false));
        Assert.Contains("processor", processor.Message, StringComparison.Ordinal);
        var system = Assert.Throws<ClaudeInstallException>(() => ClaudeCodePlatform.Key("FreeBSD", "x86_64"));
        Assert.Contains("FreeBSD", system.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_channels_version_is_downloaded_verified_and_recorded()
    {
        var body = Random(300_000);
        var (bucket, http) = Bucket("2.1.292", ("2.1.292", body));
        using var owned = http;
        using var worker = Installer(http);

        var record = await worker.InstallAsync();

        Assert.Equal(body, File.ReadAllBytes(Binary));
        if (!OperatingSystem.IsWindows()) Assert.True(File.GetUnixFileMode(Binary).HasFlag(UnixFileMode.UserExecute));
        Assert.Equal(("2.1.292", Key, (long)body.Length, "stable"), (record.Version, record.Platform, record.Size, record.Channel));
        var saved = JsonNode.Parse(File.ReadAllText(Path.Combine(_root, "bin", "claude", "install.json")))!.AsObject();
        Assert.Equal(["version", "platform", "checksum", "size", "channel", "installed_at"], saved.Select(p => p.Key));
        Assert.Equal("2.1.292", saved["version"]!.GetValue<string>());
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(body)), saved["checksum"]!.GetValue<string>());
        Assert.Equal(record, ClaudeCodeManaged.Installed(Layout));
        Assert.Empty(Directory.GetFiles(Path.Combine(_root, "bin", "claude"), "*.part"));
        Assert.Equal(["/claude-code-releases/stable", "/claude-code-releases/2.1.292/manifest.json", "/claude-code-releases/2.1.292/linux-x64/claude"], bucket.Paths);
    }

    [Fact]
    public async Task A_download_that_does_not_match_the_checksum_is_discarded()
    {
        var (bucket, http) = Bucket("2.1.292", ("2.1.292", "tampered"u8.ToArray()));
        bucket.ChecksumOverride = new string('a', 64);
        using var owned = http;
        using var worker = Installer(http);

        var error = await Assert.ThrowsAsync<ClaudeInstallException>(() => worker.InstallAsync());

        Assert.Contains("did not verify", error.Message, StringComparison.Ordinal);
        Assert.Null(ClaudeCodeManaged.Installed(Layout));
        Assert.False(File.Exists(Binary));
        Assert.Empty(Directory.GetFiles(Path.Combine(_root, "bin", "claude"), "*.part"));
    }

    [Fact]
    public async Task A_cut_download_resumes_from_its_part_file()
    {
        var body = Random(100_000);
        var (bucket, http) = Bucket("2.1.292", ("2.1.292", body));
        using var owned = http;
        var part = Path.Combine(_root, "bin", "claude", "claude.2.1.292.part");
        _ = Directory.CreateDirectory(Path.GetDirectoryName(part)!);
        File.WriteAllBytes(part, body[..40_000]);
        using var worker = Installer(http);

        _ = await worker.InstallAsync();

        Assert.Equal(body, File.ReadAllBytes(Binary));
        var download = bucket.Requests[^1];
        Assert.Equal(40_000, download.Headers.Range!.Ranges.Single().From);
    }

    [Fact]
    public async Task An_install_stays_until_an_update_is_asked_for()
    {
        var old = "old build"u8.ToArray();
        var fresh = "new build!"u8.ToArray();
        var (bucket, http) = Bucket("2.1.290", ("2.1.290", old), ("2.1.292", fresh));
        using var owned = http;
        using var worker = Installer(http);
        _ = await worker.InstallAsync();

        bucket.Stable = "2.1.292";
        var kept = await worker.InstallAsync();
        Assert.Equal("2.1.290", kept.Version);
        Assert.Equal(old, File.ReadAllBytes(Binary));

        var updated = await worker.InstallAsync(update: true);
        Assert.Equal("2.1.292", updated.Version);
        Assert.Equal(fresh, File.ReadAllBytes(Binary));
        Assert.Equal("2.1.292", ClaudeCodeManaged.Installed(Layout)!.Version);
    }

    [Fact]
    public async Task A_record_whose_binary_is_missing_or_the_wrong_size_is_no_install()
    {
        var (_, http) = Bucket("2.1.292", ("2.1.292", "build"u8.ToArray()));
        using var owned = http;
        using var worker = Installer(http);
        _ = await worker.InstallAsync();

        File.WriteAllBytes(Binary, "bui"u8.ToArray());
        Assert.Null(ClaudeCodeManaged.Installed(Layout));
        File.Delete(Binary);
        Assert.Null(ClaudeCodeManaged.Installed(Layout));
    }

    [Fact]
    public async Task The_channel_and_the_manifest_are_checked_before_anything_is_fetched()
    {
        var (bucket, http) = Bucket("<html>blocked</html>");
        using var owned = http;
        using var worker = Installer(http);
        var noVersion = await Assert.ThrowsAsync<ClaudeInstallException>(() => worker.InstallAsync());
        Assert.Contains("named no version", noVersion.Message, StringComparison.Ordinal);

        bucket.Stable = "9.9.9";
        var noManifest = await Assert.ThrowsAsync<ClaudeInstallException>(() => worker.InstallAsync());
        Assert.Contains("manifest for 9.9.9 answered 404", noManifest.Message, StringComparison.Ordinal);
        var noChannel = await Assert.ThrowsAsync<ClaudeInstallException>(() => worker.InstallAsync("nightly"));
        Assert.Contains("unknown Claude Code channel", noChannel.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_task_reports_progress_and_the_outcome()
    {
        var body = Random(600_000);
        var (bucket, http) = Bucket("2.1.292", ("2.1.292", body));
        using var owned = http;
        using var worker = Installer(http);
        var told = 0;
        worker.Installed = () => told++;

        Assert.True(worker.Start());
        Assert.False(worker.Start(), "one install at a time");
        await worker.WaitAsync();

        Assert.Equal(new ProviderInstallStatusResult("done", 100, body.Length, body.Length, "2.1.292", ""), worker.Status.ToResult());
        Assert.Equal(1, told);

        bucket.ChecksumOverride = new string('b', 64);
        bucket.Versions["2.1.293"] = "x"u8.ToArray();
        bucket.Stable = "2.1.293";
        _ = worker.Start(update: true);
        await worker.WaitAsync();
        Assert.Equal(ClaudeInstallState.Failed, worker.Status.State);
        Assert.Contains("did not verify", worker.Status.Error, StringComparison.Ordinal);
        Assert.Equal("2.1.293", worker.Status.Version);
        Assert.Equal(1, told);
    }
}
