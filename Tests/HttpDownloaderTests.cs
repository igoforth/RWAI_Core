using System.Net;

namespace AICore.Tests;

public class HttpDownloaderTests : IDisposable
{
    private static readonly Uri Url = new("https://example.test/file.bin");
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "rwai-dl-" + Guid.NewGuid().ToString("N"));
    private string Destination => Path.Combine(_dir, "file.bin");

    public HttpDownloaderTests() => Directory.CreateDirectory(_dir);

    private static byte[] Payload(int length) => [.. Enumerable.Range(0, length).Select(i => (byte)(i % 251))];

    [Fact]
    public async Task Writes_the_file_and_removes_the_partial()
    {
        var payload = Payload(200_000);
        var handler = new FakeHttpHandler().Bytes(Url, payload);
        using var http = handler.CreateClient();
        var seen = new List<int>();
        var progress = new DownloadProgress([1], seen.Add);

        await new HttpDownloader(http).DownloadFileAsync(Url, Destination, progress: progress, token: CancellationToken.None);

        Assert.Equal(payload, await File.ReadAllBytesAsync(Destination));
        Assert.False(File.Exists(Destination + ".part"));
        Assert.Equal(100, seen[^1]);
        Assert.Null(Assert.Single(handler.Requests).Headers.Range);
    }

    [Fact]
    public async Task Failure_without_resume_leaves_nothing_behind()
    {
        var handler = new FakeHttpHandler().Status(Url, HttpStatusCode.InternalServerError);
        using var http = handler.CreateClient();

        await Assert.ThrowsAsync<HttpRequestException>(() => new HttpDownloader(http).DownloadFileAsync(Url, Destination, token: CancellationToken.None));

        Assert.False(File.Exists(Destination));
        Assert.False(File.Exists(Destination + ".part"));
    }

    [Fact]
    public async Task Resume_continues_an_existing_partial_with_a_range_request()
    {
        var payload = Payload(100_000);
        await File.WriteAllBytesAsync(Destination + ".part", payload[..40_000]);
        var handler = new FakeHttpHandler().Bytes(Url, payload);
        using var http = handler.CreateClient();
        var progress = new DownloadProgress([1], _ => { });

        await new HttpDownloader(http).DownloadFileAsync(Url, Destination, resume: true, progress: progress, token: CancellationToken.None);

        Assert.Equal(40_000, Assert.Single(handler.Requests).Headers.Range!.Ranges.Single().From);
        Assert.Equal(payload, await File.ReadAllBytesAsync(Destination));
        Assert.Equal(100, progress.Percent);
    }

    [Fact]
    public async Task Resume_restarts_when_the_server_ignores_the_range()
    {
        var payload = Payload(50_000);
        await File.WriteAllBytesAsync(Destination + ".part", new byte[20_000]);
        var handler = new FakeHttpHandler().Bytes(Url, payload, supportRange: false);
        using var http = handler.CreateClient();

        await new HttpDownloader(http).DownloadFileAsync(Url, Destination, resume: true, token: CancellationToken.None);

        Assert.Equal(payload, await File.ReadAllBytesAsync(Destination));
    }

    [Fact]
    public async Task Without_resume_a_stale_partial_is_discarded_first()
    {
        var payload = Payload(1000);
        await File.WriteAllBytesAsync(Destination + ".part", new byte[999]);
        var handler = new FakeHttpHandler().Bytes(Url, payload);
        using var http = handler.CreateClient();

        await new HttpDownloader(http).DownloadFileAsync(Url, Destination, token: CancellationToken.None);

        Assert.Null(Assert.Single(handler.Requests).Headers.Range);
        Assert.Equal(payload, await File.ReadAllBytesAsync(Destination));
    }

    [Fact]
    public async Task Cancellation_keeps_the_partial_only_in_resume_mode()
    {
        var payload = Payload(500_000);
        using var cts = new CancellationTokenSource();
        var handler = new FakeHttpHandler().Route(Url, _ =>
        {
            cts.Cancel();
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(payload) };
        });
        using var http = handler.CreateClient();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new HttpDownloader(http).DownloadFileAsync(Url, Destination, resume: true, token: cts.Token));
        Assert.False(File.Exists(Destination));

        using var cts2 = new CancellationTokenSource();
        var handler2 = new FakeHttpHandler().Route(Url, _ =>
        {
            cts2.Cancel();
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(payload) };
        });
        using var http2 = handler2.CreateClient();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new HttpDownloader(http2).DownloadFileAsync(Url, Destination, token: cts2.Token));
        Assert.False(File.Exists(Destination + ".part"));
    }

    [Fact]
    public async Task GetStringAsync_returns_the_body()
    {
        var handler = new FakeHttpHandler().Json(Url, "{\"ok\":true}");
        using var http = handler.CreateClient();
        Assert.Equal("{\"ok\":true}", await new HttpDownloader(http).GetStringAsync(Url, CancellationToken.None));
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
        GC.SuppressFinalize(this);
    }
}
