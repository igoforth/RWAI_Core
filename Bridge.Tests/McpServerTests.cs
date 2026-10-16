using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;

namespace AICore.Bridge.Tests;

public class McpServerTests
{
    private sealed class EchoHost : IMcpToolHost
    {
        public IReadOnlyList<McpToolInfo> ListTools() => [new("rwai/echo", "Echo", "Echoes", [])];

        public Task<McpToolOutcome> CallAsync(string bridgeName, string argumentsJson, CancellationToken cancellationToken) =>
            Task.FromResult(new McpToolOutcome(false, argumentsJson));
    }

    private static McpHttpReader Reader(string text) => new(new MemoryStream(Encoding.UTF8.GetBytes(text)));

    [Fact]
    public async Task A_request_with_content_length_is_read_and_the_next_one_follows()
    {
        var reader = Reader("POST /mcp HTTP/1.1\r\nHost: 127.0.0.1\r\ncontent-length: 2\r\n\r\n{}GET /x HTTP/1.1\r\nHost: a\r\n\r\n");

        var first = await McpHttpWire.ReadRequestAsync(reader, CancellationToken.None);
        var second = await McpHttpWire.ReadRequestAsync(reader, CancellationToken.None);
        var end = await McpHttpWire.ReadRequestAsync(reader, CancellationToken.None);

        Assert.Equal(("POST", "/mcp", "{}", "127.0.0.1"), (first!.Method, first.Path, first.Body, first.Header("HOST")));
        Assert.Equal(("GET", "/x", ""), (second!.Method, second.Path, second.Body));
        Assert.Null(end);
    }

    [Fact]
    public async Task A_chunked_body_is_joined()
    {
        var reader = Reader("POST /mcp HTTP/1.1\r\nTransfer-Encoding: chunked\r\nConnection: close\r\n\r\n3\r\n{\"a\r\n4;x=y\r\n\":1}\r\n0\r\n\r\n");

        var request = await McpHttpWire.ReadRequestAsync(reader, CancellationToken.None);

        Assert.Equal("{\"a\":1}", request!.Body);
        Assert.False(McpHttpWire.KeepAlive(request));
    }

    [Theory]
    [InlineData("BROKEN\r\n\r\n")]
    [InlineData("POST /mcp HTTP/1.1\r\nno colon\r\n\r\n")]
    [InlineData("POST /mcp HTTP/1.1\r\nContent-Length: 99999999999\r\n\r\n")]
    [InlineData("POST /mcp HTTP/1.1\r\nContent-Length: 10\r\n\r\n{}")]
    public async Task Malformed_requests_are_invalid_data(string text) =>
        await Assert.ThrowsAsync<InvalidDataException>(() => McpHttpWire.ReadRequestAsync(Reader(text), CancellationToken.None));

    [Fact]
    public async Task A_response_carries_status_type_length_and_connection()
    {
        using var stream = new MemoryStream();

        await McpHttpWire.WriteResponseAsync(stream, new McpHttpResponse(405, "no", McpHttpResponse.Text), keepAlive: false, CancellationToken.None);

        var text = Encoding.UTF8.GetString(stream.ToArray());
        Assert.StartsWith("HTTP/1.1 405 Method Not Allowed\r\n", text, StringComparison.Ordinal);
        Assert.Contains("Allow: POST\r\n", text, StringComparison.Ordinal);
        Assert.Contains("Content-Length: 2\r\n", text, StringComparison.Ordinal);
        Assert.Contains("Connection: close\r\n", text, StringComparison.Ordinal);
        Assert.EndsWith("\r\n\r\nno", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("6000", 6000)]
    [InlineData("", McpServer.DefaultPort)]
    [InlineData(null, McpServer.DefaultPort)]
    [InlineData("0", McpServer.DefaultPort)]
    [InlineData("70000", McpServer.DefaultPort)]
    public void The_port_comes_from_the_variable_when_it_is_one(string? value, int port) => Assert.Equal(port, McpServer.ConfiguredPort(value));

    // The listener end to end on a free loopback port: initialize, then tools/list and tools/call on one kept-alive
    // connection, as HttpClient sends them.
    [Fact]
    public async Task The_server_answers_over_loopback_http()
    {
        await using var server = new McpServer(new McpProtocol(new EchoHost(), "test"), 0);
        server.Start();
        using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{server.Port}") };

        async Task<JsonNode> Post(string body)
        {
            using var content = new StringContent(body, Encoding.UTF8, "application/json");
            using var response = await http.PostAsync(new Uri(McpProtocol.EndpointPath, UriKind.Relative), content);
            Assert.True(response.IsSuccessStatusCode, response.StatusCode.ToString());
            return JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        }

        var initialized = await Post("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-11-25"}}""");
        var listed = await Post("""{"jsonrpc":"2.0","id":2,"method":"tools/list"}""");
        var called = await Post("""{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"rwai_echo","arguments":{"x":"y"}}}""");
        using var get = await http.GetAsync(new Uri(McpProtocol.EndpointPath, UriKind.Relative));

        Assert.Equal("2025-11-25", (string)initialized["result"]!["protocolVersion"]!);
        Assert.Equal("rwai_echo", (string)listed["result"]!["tools"]![0]!["name"]!);
        Assert.Equal("""{"x":"y"}""", (string)called["result"]!["content"]![0]!["text"]!);
        Assert.Equal(405, (int)get.StatusCode);
        Assert.Equal(4, server.Requests);
        Assert.True(server.Running);
    }

    [Fact]
    public async Task Garbage_on_the_socket_gets_a_bad_request()
    {
        await using var server = new McpServer(new McpProtocol(new EchoHost(), "test"), 0);
        server.Start();
        using var client = new TcpClient();
        await client.ConnectAsync("127.0.0.1", server.Port);
        var stream = client.GetStream();

        await stream.WriteAsync(Encoding.ASCII.GetBytes("NONSENSE\r\n\r\n"));
        using var reader = new StreamReader(stream);
        var status = await reader.ReadLineAsync();

        Assert.Equal("HTTP/1.1 400 Bad Request", status);
    }
}
