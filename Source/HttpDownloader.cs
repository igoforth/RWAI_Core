using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;

namespace AICore;

public sealed class HttpDownloader(HttpClient http)
{
    private const int BufferSize = 1 << 16;

    public async Task<string> GetStringAsync(Uri url, CancellationToken token)
    {
        using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        _ = response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
    }

    // Streams to "<destination>.part" and renames on success. With resume, an existing .part is
    // continued with a Range request and kept on failure; without it, any partial file is discarded.
    public async Task DownloadFileAsync(
        Uri url,
        string destination,
        bool resume = false,
        DownloadProgress? progress = null,
        int progressItem = 0,
        CancellationToken token = default)
    {
        var partial = destination + ".part";
        if (!resume && File.Exists(partial)) File.Delete(partial);

        long existing = resume && File.Exists(partial) ? new FileInfo(partial).Length : 0;

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            if (existing > 0)
                request.Headers.Range = new RangeHeaderValue(existing, null);

            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            _ = response.EnsureSuccessStatusCode();

            bool append = existing > 0 && response.StatusCode == HttpStatusCode.PartialContent;
            if (!append) existing = 0;

            var remaining = response.Content.Headers.ContentLength;
            if (remaining.HasValue)
                progress?.SetItemSize(progressItem, existing + remaining.Value);

            long written = existing;
            using (var source = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false))
            using (var target = new FileStream(partial, append ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.None, BufferSize, useAsync: true))
            {
                var buffer = new byte[BufferSize];
                int read;
                while ((read = await source.ReadAsync(buffer, token).ConfigureAwait(false)) > 0)
                {
                    await target.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
                    written += read;
                    progress?.Report(progressItem, written);
                }
            }

            File.Move(partial, destination, overwrite: true);
            progress?.Complete(progressItem);
        }
        catch when (!resume)
        {
            if (File.Exists(partial)) File.Delete(partial);
            throw;
        }
    }
}
