using System.Buffers;
using System.Globalization;
using System.Text;

namespace AICore.Bridge;

// The little of HTTP/1.1 the endpoint needs, over any stream: a request line, headers, a body by Content-Length
// or chunked, keep-alive unless the client closes. Limits keep a stray client from holding memory.
public static class McpHttpWire
{
    public const int MaxHeaderBytes = 32 * 1024;
    public const int MaxBodyBytes = 8 * 1024 * 1024;

    // The next request on the connection; null when the client closed it before sending one. One reader serves
    // the whole connection, so bytes read past a request stay for the next.
    public static async Task<McpHttpRequest?> ReadRequestAsync(McpHttpReader reader, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reader);
        var requestLine = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
        while (requestLine is { Length: 0 }) requestLine = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
        if (requestLine is null) return null;
        var parts = requestLine.Split(' ');
        if (parts.Length != 3 || !parts[2].StartsWith("HTTP/1.", StringComparison.Ordinal))
            throw new InvalidDataException("malformed request line");

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        while (true)
        {
            var line = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false) ?? throw new InvalidDataException("connection closed in the headers");
            if (line.Length == 0) break;
            var colon = line.IndexOf(':', StringComparison.Ordinal);
            if (colon <= 0) throw new InvalidDataException("malformed header");
            var name = line[..colon].Trim();
            var value = line[(colon + 1)..].Trim();
            headers[name] = headers.TryGetValue(name, out var earlier) ? earlier + ", " + value : value;
        }

        byte[] body;
        if (headers.TryGetValue("Transfer-Encoding", out var encoding) && encoding.Contains("chunked", StringComparison.OrdinalIgnoreCase))
        {
            body = await ReadChunkedAsync(reader, cancellationToken).ConfigureAwait(false);
        }
        else if (headers.TryGetValue("Content-Length", out var lengthText))
        {
            if (!int.TryParse(lengthText, NumberStyles.None, CultureInfo.InvariantCulture, out var length) || length > MaxBodyBytes)
                throw new InvalidDataException("bad Content-Length");
            body = await reader.ReadExactlyAsync(length, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            body = [];
        }
        return new McpHttpRequest(parts[0], parts[1], headers, Encoding.UTF8.GetString(body));
    }

    // Whether the connection stays open after answering this request.
    public static bool KeepAlive(McpHttpRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return request.Header("Connection") is not { } connection || !connection.Contains("close", StringComparison.OrdinalIgnoreCase);
    }

    public static async Task WriteResponseAsync(Stream stream, McpHttpResponse response, bool keepAlive, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(response);
        var body = response.Body is null ? [] : Encoding.UTF8.GetBytes(response.Body);
        var head = new StringBuilder()
            .Append("HTTP/1.1 ").Append(response.Status.ToString(CultureInfo.InvariantCulture)).Append(' ').Append(Reason(response.Status)).Append("\r\n");
        if (response.Body is not null) _ = head.Append("Content-Type: ").Append(response.ContentType).Append("\r\n");
        if (response.Status == 405) _ = head.Append("Allow: POST\r\n");
        _ = head.Append("Content-Length: ").Append(body.Length.ToString(CultureInfo.InvariantCulture)).Append("\r\n")
            .Append("Cache-Control: no-store\r\n")
            .Append(keepAlive ? "Connection: keep-alive\r\n" : "Connection: close\r\n")
            .Append("\r\n");
        await stream.WriteAsync(Encoding.ASCII.GetBytes(head.ToString()), cancellationToken).ConfigureAwait(false);
        if (body.Length > 0) await stream.WriteAsync(body, cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    public static string Reason(int status) => status switch
    {
        200 => "OK",
        202 => "Accepted",
        400 => "Bad Request",
        403 => "Forbidden",
        404 => "Not Found",
        405 => "Method Not Allowed",
        413 => "Content Too Large",
        500 => "Internal Server Error",
        _ => "Status",
    };

    private static async Task<byte[]> ReadChunkedAsync(McpHttpReader reader, CancellationToken cancellationToken)
    {
        using var body = new MemoryStream();
        while (true)
        {
            var sizeLine = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false) ?? throw new InvalidDataException("connection closed in a chunk");
            var semicolon = sizeLine.IndexOf(';', StringComparison.Ordinal);
            var sizeText = (semicolon < 0 ? sizeLine : sizeLine[..semicolon]).Trim();
            if (!int.TryParse(sizeText, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var size) || size < 0 || body.Length + size > MaxBodyBytes)
                throw new InvalidDataException("bad chunk size");
            if (size == 0)
            {
                while (await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false) is { Length: > 0 })
                {
                    // trailers are read and dropped
                }
                return body.ToArray();
            }
            var chunk = await reader.ReadExactlyAsync(size, cancellationToken).ConfigureAwait(false);
            body.Write(chunk);
            _ = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
        }
    }
}

// Reads CRLF lines (bounded by MaxHeaderBytes) and exact byte counts from one buffer over a connection's stream.
public sealed class McpHttpReader(Stream stream)
{
    private readonly byte[] buffer = new byte[8192];
    private int start;
    private int end;

    public async Task<string?> ReadLineAsync(CancellationToken cancellationToken)
    {
        var line = new ArrayBufferWriter<byte>();
        while (true)
        {
            if (start == end)
            {
                if (!await FillAsync(cancellationToken).ConfigureAwait(false))
                    return line.WrittenCount == 0 ? null : throw new InvalidDataException("connection closed mid-line");
            }
            var newline = Array.IndexOf(buffer, (byte)'\n', start, end - start);
            var stop = newline < 0 ? end : newline;
            line.Write(buffer.AsSpan(start, stop - start));
            if (line.WrittenCount > McpHttpWire.MaxHeaderBytes) throw new InvalidDataException("line too long");
            start = newline < 0 ? end : newline + 1;
            if (newline >= 0)
            {
                var text = Encoding.ASCII.GetString(line.WrittenSpan);
                return text.EndsWith('\r') ? text[..^1] : text;
            }
        }
    }

    public async Task<byte[]> ReadExactlyAsync(int count, CancellationToken cancellationToken)
    {
        var result = new byte[count];
        var filled = 0;
        while (filled < count)
        {
            if (start == end && !await FillAsync(cancellationToken).ConfigureAwait(false))
                throw new InvalidDataException("connection closed in the body");
            var take = Math.Min(count - filled, end - start);
            Array.Copy(buffer, start, result, filled, take);
            start += take;
            filled += take;
        }
        return result;
    }

    private async Task<bool> FillAsync(CancellationToken cancellationToken)
    {
        start = 0;
        end = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
        return end > 0;
    }
}
