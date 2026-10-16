using System.Text.Json.Nodes;

namespace AICore.Bridge.Tests;

public class McpProtocolTests
{
    private sealed class FakeHost : IMcpToolHost
    {
        public List<(string Name, string Arguments)> Calls { get; } = [];

        public Func<string, McpToolOutcome> Reply { get; set; } = _ => new McpToolOutcome(false, "{\"success\":true}");

        public IReadOnlyList<McpToolInfo> ListTools() =>
        [
            new("rwai/get_memory", "Memory", "A pawn's memory", [new McpToolParameter("pawn", "System.Int32", "The pawn id", true, null)]),
            new("rimbridge/get_bridge_status", "Status", "The bridge", []),
        ];

        public Task<McpToolOutcome> CallAsync(string bridgeName, string argumentsJson, CancellationToken cancellationToken)
        {
            Calls.Add((bridgeName, argumentsJson));
            return Task.FromResult(Reply(bridgeName));
        }
    }

    private static McpHttpRequest Post(string body, params (string Name, string Value)[] headers)
    {
        var all = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Host"] = "127.0.0.1:15175" };
        foreach (var (name, value) in headers) all[name] = value;
        return new McpHttpRequest("POST", "/mcp", all, body);
    }

    private static async Task<(McpHttpResponse Response, JsonObject? Body)> Send(McpProtocol protocol, McpHttpRequest request)
    {
        var response = await protocol.HandleAsync(request, CancellationToken.None);
        var body = response.Body is { } text && response.ContentType == McpHttpResponse.Json ? JsonNode.Parse(text) as JsonObject : null;
        return (response, body);
    }

    [Fact]
    public async Task Initialize_echoes_a_supported_version_and_offers_tools()
    {
        var protocol = new McpProtocol(new FakeHost(), "1.2.3");

        var (response, body) = await Send(protocol, Post("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"t","version":"0"}}}"""));

        Assert.Equal(200, response.Status);
        Assert.Equal(1, (int)body!["id"]!);
        var result = body["result"]!;
        Assert.Equal("2025-06-18", (string)result["protocolVersion"]!);
        Assert.False((bool)result["capabilities"]!["tools"]!["listChanged"]!);
        Assert.Equal(McpProtocol.ServerName, (string)result["serverInfo"]!["name"]!);
        Assert.Equal("1.2.3", (string)result["serverInfo"]!["version"]!);
    }

    [Fact]
    public async Task Initialize_with_an_unknown_version_answers_with_the_latest()
    {
        var (_, body) = await Send(new McpProtocol(new FakeHost(), "0"), Post("""{"jsonrpc":"2.0","id":"a","method":"initialize","params":{"protocolVersion":"2031-01-01"}}"""));

        Assert.Equal(McpProtocol.LatestVersion, (string)body!["result"]!["protocolVersion"]!);
        Assert.Equal("a", (string)body["id"]!);
    }

    [Fact]
    public async Task Notifications_and_client_responses_are_accepted_without_a_body()
    {
        var protocol = new McpProtocol(new FakeHost(), "0");

        var (initialized, _) = await Send(protocol, Post("""{"jsonrpc":"2.0","method":"notifications/initialized"}"""));
        var (response, _) = await Send(protocol, Post("""{"jsonrpc":"2.0","id":5,"result":{}}"""));

        Assert.Equal((202, null), (initialized.Status, initialized.Body));
        Assert.Equal(202, response.Status);
    }

    [Fact]
    public async Task Ping_answers_an_empty_result()
    {
        var (response, body) = await Send(new McpProtocol(new FakeHost(), "0"), Post("""{"jsonrpc":"2.0","id":2,"method":"ping"}""", ("MCP-Protocol-Version", "2025-11-25")));

        Assert.Equal(200, response.Status);
        Assert.Empty(body!["result"]!.AsObject());
    }

    [Fact]
    public async Task Tools_list_names_every_tool_safely_with_its_schema()
    {
        var (_, body) = await Send(new McpProtocol(new FakeHost(), "0"), Post("""{"jsonrpc":"2.0","id":3,"method":"tools/list"}"""));

        var tools = body!["result"]!["tools"]!.AsArray();
        Assert.Equal(["rwai_get_memory", "rimbridge_get_bridge_status"], tools.Select(t => (string)t!["name"]!));
        var schema = tools[0]!["inputSchema"]!;
        Assert.Equal("object", (string)schema["type"]!);
        Assert.Equal("integer", (string)schema["properties"]!["pawn"]!["type"]!);
        Assert.Equal(["pawn"], schema["required"]!.AsArray().Select(r => (string)r!));
        Assert.Equal("A pawn's memory", (string)tools[0]!["description"]!);
    }

    [Fact]
    public async Task Tools_call_routes_by_the_listed_name_and_returns_the_reply_as_text()
    {
        var host = new FakeHost();
        var protocol = new McpProtocol(host, "0");

        var (response, body) = await Send(protocol, Post("""{"jsonrpc":"2.0","id":4,"method":"tools/call","params":{"name":"rwai_get_memory","arguments":{"pawn":12}}}"""));

        Assert.Equal(200, response.Status);
        Assert.Equal(("rwai/get_memory", """{"pawn":12}"""), Assert.Single(host.Calls));
        var result = body!["result"]!;
        Assert.False((bool)result["isError"]!);
        Assert.Equal("text", (string)result["content"]![0]!["type"]!);
        Assert.Equal("""{"success":true}""", (string)result["content"]![0]!["text"]!);
    }

    [Fact]
    public async Task A_failed_tool_is_an_error_result_and_a_throwing_one_too()
    {
        var host = new FakeHost { Reply = _ => new McpToolOutcome(true, "{\"success\":false}") };
        var protocol = new McpProtocol(host, "0");

        var (_, failed) = await Send(protocol, Post("""{"jsonrpc":"2.0","id":6,"method":"tools/call","params":{"name":"rimbridge_get_bridge_status"}}"""));
        host.Reply = _ => throw new InvalidOperationException("bridge not ready");
        var (_, thrown) = await Send(protocol, Post("""{"jsonrpc":"2.0","id":7,"method":"tools/call","params":{"name":"rimbridge_get_bridge_status"}}"""));

        Assert.True((bool)failed!["result"]!["isError"]!);
        Assert.Equal("{}", host.Calls[0].Arguments);
        Assert.True((bool)thrown!["result"]!["isError"]!);
        Assert.Contains("bridge not ready", (string)thrown["result"]!["content"]![0]!["text"]!, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{"jsonrpc":"2.0","id":8,"method":"tools/call","params":{"name":"nope"}}""", McpProtocol.InvalidParams)]
    [InlineData("""{"jsonrpc":"2.0","id":8,"method":"tools/call","params":{}}""", McpProtocol.InvalidParams)]
    [InlineData("""{"jsonrpc":"2.0","id":8,"method":"tools/call","params":{"name":"rwai_get_memory","arguments":[1]}}""", McpProtocol.InvalidParams)]
    [InlineData("""{"jsonrpc":"2.0","id":8,"method":"resources/list"}""", McpProtocol.MethodNotFound)]
    public async Task Bad_calls_and_unknown_methods_are_json_rpc_errors(string request, int code)
    {
        var (response, body) = await Send(new McpProtocol(new FakeHost(), "0"), Post(request));

        Assert.Equal(200, response.Status);
        Assert.Equal(code, (int)body!["error"]!["code"]!);
        Assert.Equal(8, (int)body["id"]!);
    }

    [Theory]
    [InlineData("{not json", McpProtocol.ParseError)]
    [InlineData("[]", McpProtocol.InvalidRequest)]
    [InlineData("""{"jsonrpc":"2.0","id":1}""", McpProtocol.InvalidRequest)]
    public async Task Malformed_bodies_are_bad_requests(string request, int code)
    {
        var (response, body) = await Send(new McpProtocol(new FakeHost(), "0"), Post(request));

        Assert.Equal(400, response.Status);
        Assert.Equal(code, (int)body!["error"]!["code"]!);
    }

    // A 2026-07-28 client tries its stateless shape first and falls back to initialize on a 400 that carries no
    // JSON-RPC error.
    [Fact]
    public async Task An_unsupported_protocol_version_header_is_a_plain_bad_request()
    {
        var (response, body) = await Send(new McpProtocol(new FakeHost(), "0"), Post("""{"jsonrpc":"2.0","id":9,"method":"tools/list"}""", ("MCP-Protocol-Version", "2026-07-28")));

        Assert.Equal(400, response.Status);
        Assert.Equal(McpHttpResponse.Text, response.ContentType);
        Assert.Null(body);
    }

    [Theory]
    [InlineData("evil.example:15175", null, 403)]
    [InlineData("127.0.0.1:15175", "http://evil.example", 403)]
    [InlineData("127.0.0.1:15175", "null", 403)]
    [InlineData("localhost:5175", "http://localhost:3000", 200)]
    [InlineData("[::1]:5175", "https://127.0.0.1", 200)]
    public async Task Only_loopback_hosts_and_origins_are_served(string host, string? origin, int status)
    {
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Host"] = host };
        if (origin is not null) headers["Origin"] = origin;

        var response = await new McpProtocol(new FakeHost(), "0").HandleAsync(new McpHttpRequest("POST", "/mcp", headers, """{"jsonrpc":"2.0","id":1,"method":"ping"}"""), CancellationToken.None);

        Assert.Equal(status, response.Status);
    }

    [Theory]
    [InlineData("GET", "/mcp", 405)]
    [InlineData("DELETE", "/mcp", 405)]
    [InlineData("POST", "/other", 404)]
    [InlineData("POST", "/mcp/", 200)]
    [InlineData("POST", "/mcp?x=1", 200)]
    public async Task Only_post_to_the_endpoint_is_served(string method, string path, int status)
    {
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Host"] = "127.0.0.1" };

        var response = await new McpProtocol(new FakeHost(), "0").HandleAsync(new McpHttpRequest(method, path, headers, """{"jsonrpc":"2.0","id":1,"method":"ping"}"""), CancellationToken.None);

        Assert.Equal(status, response.Status);
    }

    [Theory]
    [InlineData("127.0.0.1", true)]
    [InlineData("LOCALHOST:80", true)]
    [InlineData("[::1]", true)]
    [InlineData("127.0.0.1:notaport", false)]
    [InlineData("127.0.0.2", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Loopback_hosts(string? host, bool loopback) => Assert.Equal(loopback, McpProtocol.IsLoopbackHost(host));
}
