using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AICore.Bridge;

// One HTTP request as the endpoint sees it; header names compare case-insensitively.
public sealed record McpHttpRequest(string Method, string Path, IReadOnlyDictionary<string, string> Headers, string Body)
{
    public string? Header(string name) => Headers.TryGetValue(name, out var value) ? value : null;
}

// One HTTP response: a status, a body (null for none) and its content type.
public sealed record McpHttpResponse(int Status, string? Body, string ContentType = McpHttpResponse.Json)
{
    public const string Json = "application/json";
    public const string Text = "text/plain; charset=utf-8";

    public static McpHttpResponse Accepted { get; } = new(202, null);
}

// A bridge tool as MCP lists it: the bridge's own name (what a call is routed by), its title and description,
// and its parameters with their CLR type names.
public sealed record McpToolInfo(string BridgeName, string Title, string Description, IReadOnlyList<McpToolParameter> Parameters);

public sealed record McpToolParameter(string Name, string ClrType, string Description, bool Required, object? DefaultValue);

// A tool call's outcome: the text the client reads (the bridge's JSON) and whether it reports a failure.
public sealed record McpToolOutcome(bool IsError, string Text);

// What the endpoint asks the game: the tools to list and a call by the bridge's name with the arguments as JSON.
public interface IMcpToolHost
{
    IReadOnlyList<McpToolInfo> ListTools();

    Task<McpToolOutcome> CallAsync(string bridgeName, string argumentsJson, CancellationToken cancellationToken);
}

// MCP's Streamable HTTP transport at one endpoint, in the initialize-based shape of protocol versions 2025-03-26
// to 2025-11-25: initialize, notifications/initialized, ping, tools/list and tools/call, every request answered
// with a single JSON object, no session id and no GET stream. A request whose MCP-Protocol-Version this endpoint
// does not speak (a 2026-07-28 client trying the stateless shape first) gets a 400 without a JSON-RPC body, which
// is the signal such a client falls back to initialize on. Every request must come from a loopback Host and,
// when it carries one, a loopback Origin: the DNS-rebinding guard the transport asks for.
public sealed class McpProtocol(IMcpToolHost host, string serverVersion)
{
    public const string EndpointPath = "/mcp";
    public const string ServerName = "rwai-bridge";
    public const string LatestVersion = "2025-11-25";

    public const int ParseError = -32700;
    public const int InvalidRequest = -32600;
    public const int MethodNotFound = -32601;
    public const int InvalidParams = -32602;
    public const int InternalError = -32603;

    public static IReadOnlyList<string> SupportedVersions { get; } = [LatestVersion, "2025-06-18", "2025-03-26"];

    private readonly Lock gate = new();
    private Dictionary<string, string> routes = new(StringComparer.Ordinal);

    public async Task<McpHttpResponse> HandleAsync(McpHttpRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!IsLoopbackHost(request.Header("Host")))
            return new McpHttpResponse(403, "Host must be localhost, 127.0.0.1 or [::1]", McpHttpResponse.Text);
        if (request.Header("Origin") is { } origin && !IsLoopbackOrigin(origin))
            return new McpHttpResponse(403, ErrorBody(null, InvalidRequest, "Origin must be a loopback address").ToJsonString());
        if (!string.Equals(PathOnly(request.Path), EndpointPath, StringComparison.Ordinal))
            return new McpHttpResponse(404, "Not found; the MCP endpoint is " + EndpointPath, McpHttpResponse.Text);
        if (!string.Equals(request.Method, "POST", StringComparison.Ordinal))
            return new McpHttpResponse(405, "This endpoint takes POST only", McpHttpResponse.Text);

        JsonNode? message;
        try
        {
            message = JsonNode.Parse(request.Body);
        }
        catch (JsonException ex)
        {
            return new McpHttpResponse(400, ErrorBody(null, ParseError, "Parse error: " + ex.Message).ToJsonString());
        }
        if (message is not JsonObject body)
            return new McpHttpResponse(400, ErrorBody(null, InvalidRequest, "The body must be one JSON-RPC object").ToJsonString());

        var id = body["id"]?.DeepClone();
        var method = body["method"] is JsonValue methodValue && methodValue.TryGetValue<string>(out var name) ? name : null;
        if (method is null)
        {
            // A client's response to a request this server never sends, or a malformed message.
            return body.ContainsKey("result") || body.ContainsKey("error")
                ? McpHttpResponse.Accepted
                : new McpHttpResponse(400, ErrorBody(id, InvalidRequest, "A request needs a method").ToJsonString());
        }
        if (!body.ContainsKey("id")) return McpHttpResponse.Accepted;

        if (!string.Equals(method, "initialize", StringComparison.Ordinal)
            && request.Header("MCP-Protocol-Version") is { } version
            && !SupportedVersions.Contains(version, StringComparer.Ordinal))
        {
            return new McpHttpResponse(400, $"Unsupported MCP-Protocol-Version {version}; this server speaks {string.Join(", ", SupportedVersions)} after initialize", McpHttpResponse.Text);
        }

        var parameters = body["params"] as JsonObject;
        var reply = method switch
        {
            "initialize" => Result(id, Initialize(parameters)),
            "ping" => Result(id, []),
            "tools/list" => Result(id, ListTools()),
            "tools/call" => await CallToolAsync(id, parameters, cancellationToken).ConfigureAwait(false),
            _ => ErrorBody(id, MethodNotFound, $"Method not found: {method}"),
        };
        return new McpHttpResponse(200, reply.ToJsonString());
    }

    private JsonObject Initialize(JsonObject? parameters)
    {
        var requested = parameters?["protocolVersion"] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
        var version = requested is not null && SupportedVersions.Contains(requested, StringComparer.Ordinal) ? requested : LatestVersion;
        return new JsonObject
        {
            ["protocolVersion"] = version,
            ["capabilities"] = new JsonObject { ["tools"] = new JsonObject { ["listChanged"] = false } },
            ["serverInfo"] = new JsonObject { ["name"] = ServerName, ["title"] = "RimWorld bridge (RWAI)", ["version"] = serverVersion },
            ["instructions"] = "Every RimBridgeServer tool of the running RimWorld, the rwai_* ones among them. Each reply is the bridge's JSON; tools that touch the game run on its main thread.",
        };
    }

    private JsonObject ListTools()
    {
        var tools = host.ListTools();
        var listed = McpTools.Name(tools);
        lock (gate) routes = listed.ToDictionary(t => t.McpName, t => t.Tool.BridgeName, StringComparer.Ordinal);
        return new JsonObject { ["tools"] = new JsonArray([.. listed.Select(t => (JsonNode)McpTools.Definition(t.McpName, t.Tool))]) };
    }

    private async Task<JsonObject> CallToolAsync(JsonNode? id, JsonObject? parameters, CancellationToken cancellationToken)
    {
        if (parameters?["name"] is not JsonValue nameValue || !nameValue.TryGetValue<string>(out var name))
            return ErrorBody(id, InvalidParams, "tools/call needs a name");
        var arguments = parameters["arguments"];
        if (arguments is not null and not JsonObject)
            return ErrorBody(id, InvalidParams, "arguments must be an object");
        if (Route(name) is not { } bridgeName)
            return ErrorBody(id, InvalidParams, $"Unknown tool: {name}");

        McpToolOutcome outcome;
        try
        {
            outcome = await host.CallAsync(bridgeName, arguments?.ToJsonString() ?? "{}", cancellationToken).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // a failing call is the tool's error for the client to read, not the endpoint's
        catch (Exception ex)
#pragma warning restore CA1031
        {
            outcome = new McpToolOutcome(true, $"{ex.GetType().Name}: {ex.Message}");
        }
        return Result(id, new JsonObject
        {
            ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = outcome.Text }),
            ["isError"] = outcome.IsError,
        });
    }

    // The bridge name behind an MCP name; the table is rebuilt from the host when the name is not in the last list.
    private string? Route(string mcpName)
    {
        lock (gate)
        {
            if (routes.TryGetValue(mcpName, out var known)) return known;
        }
        var listed = McpTools.Name(host.ListTools());
        lock (gate)
        {
            routes = listed.ToDictionary(t => t.McpName, t => t.Tool.BridgeName, StringComparer.Ordinal);
            return routes.TryGetValue(mcpName, out var found) ? found : null;
        }
    }

    private static JsonObject Result(JsonNode? id, JsonObject result) => new()
    {
        ["jsonrpc"] = "2.0",
        ["id"] = id,
        ["result"] = result,
    };

    public static JsonObject ErrorBody(JsonNode? id, int code, string message) => new()
    {
        ["jsonrpc"] = "2.0",
        ["id"] = id,
        ["error"] = new JsonObject { ["code"] = code, ["message"] = message },
    };

    private static string PathOnly(string path)
    {
        var query = path.IndexOfAny(['?', '#']);
        var bare = query < 0 ? path : path[..query];
        return bare.Length > 1 ? bare.TrimEnd('/') : bare;
    }

    // "localhost", "127.0.0.1" or "[::1]", with or without a port (the client may reach it through a forward).
    public static bool IsLoopbackHost(string? host)
    {
        if (string.IsNullOrWhiteSpace(host)) return false;
        var value = host.Trim();
        string name;
        if (value.StartsWith('['))
        {
            var close = value.IndexOf(']', StringComparison.Ordinal);
            if (close < 0) return false;
            name = value[1..close];
            var rest = value[(close + 1)..];
            if (rest.Length > 0 && !IsPort(rest)) return false;
        }
        else
        {
            var colon = value.IndexOf(':', StringComparison.Ordinal);
            name = colon < 0 ? value : value[..colon];
            if (colon >= 0 && !IsPort(value[colon..])) return false;
        }
        return name.Equals("localhost", StringComparison.OrdinalIgnoreCase) || name is "127.0.0.1" or "::1";
    }

    public static bool IsLoopbackOrigin(string origin) =>
        Uri.TryCreate(origin, UriKind.Absolute, out var uri)
        && (string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.Ordinal) || string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.Ordinal))
        && IsLoopbackHost(uri.IsDefaultPort ? uri.Host : uri.Host + ":" + uri.Port.ToString(CultureInfo.InvariantCulture));

    private static bool IsPort(string colonAndPort) =>
        colonAndPort.Length > 1 && colonAndPort[0] == ':' && ushort.TryParse(colonAndPort.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out _);
}
