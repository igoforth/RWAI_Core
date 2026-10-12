using System.Net;
using System.Net.Http.Headers;

namespace AICore.Tests;

// In-memory HTTP server for the download code: routes by absolute URL, serves byte payloads with
// Range support, and records every request it saw.
internal sealed class FakeHttpHandler : HttpMessageHandler
{
    private readonly Dictionary<string, Func<HttpRequestMessage, HttpResponseMessage>> _routes = new(StringComparer.Ordinal);

    public List<HttpRequestMessage> Requests { get; } = [];

    public FakeHttpHandler Json(Uri url, string json) =>
        Route(url, _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json") });

    public FakeHttpHandler Bytes(Uri url, byte[] payload, bool supportRange = true) =>
        Route(url, request =>
        {
            var range = request.Headers.Range?.Ranges.FirstOrDefault();
            if (supportRange && range?.From is long from && from > 0 && from < payload.Length)
            {
                var slice = payload[(int)from..];
                var partial = new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = new ByteArrayContent(slice) };
                partial.Content.Headers.ContentLength = slice.Length;
                partial.Content.Headers.ContentRange = new ContentRangeHeaderValue(from, payload.Length - 1, payload.Length);
                return partial;
            }
            var full = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(payload) };
            full.Content.Headers.ContentLength = payload.Length;
            return full;
        });

    public FakeHttpHandler Status(Uri url, HttpStatusCode status) =>
        Route(url, _ => new HttpResponseMessage(status));

    public FakeHttpHandler Route(Uri url, Func<HttpRequestMessage, HttpResponseMessage> respond)
    {
        _routes[url.AbsoluteUri] = respond;
        return this;
    }

    public HttpClient CreateClient()
    {
        var client = new HttpClient(this, disposeHandler: false);
        client.DefaultRequestHeaders.UserAgent.ParseAdd(RuntimeCatalog.UserAgent);
        return client;
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Requests.Add(request);
        var key = request.RequestUri!.AbsoluteUri;
        return _routes.TryGetValue(key, out var respond)
            ? Task.FromResult(respond(request))
            : Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound) { ReasonPhrase = "no fake route for " + key });
    }
}
