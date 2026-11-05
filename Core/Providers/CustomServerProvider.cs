using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using AICore.Diagnostics;

namespace AICore.Providers;

// The record for a server the player runs: the address, the key, the model, and what the endpoint was found to
// accept (a shape from CustomServerProvider.Shapes once known, and whether it is llama.cpp, whose grammar extension
// shapes replies). Kept at providers/custom.json with owner-only permissions, never in the settings file.
public sealed record CustomServerConfig([property: JsonPropertyName("url")] string Address = "", string Key = "", string Model = "", string? Shape = null, bool? Grammar = null)
{
    public const string FileName = "custom.json";

    // A field the record spells in another type is read as unset, so an edited file still loads.
    public static CustomServerConfig Load(string path)
    {
        try
        {
            if (!File.Exists(path)) return new CustomServerConfig();
            if (JsonNode.Parse(File.ReadAllText(path)) is not JsonObject read) return new CustomServerConfig();
            var shape = Text(read["shape"]);
            return new CustomServerConfig(
                Text(read["url"]) ?? "",
                Text(read["key"]) ?? "",
                Text(read["model"]) ?? "",
                CustomServerProvider.Shapes.Contains(shape ?? "", StringComparer.Ordinal) ? shape : null,
                read["grammar"] is JsonValue flag && flag.GetValueKind() is JsonValueKind.True or JsonValueKind.False ? flag.GetValue<bool>() : null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            LogTool.Warning($"custom server record ignored: {ex.Message}");
            return new CustomServerConfig();
        }
    }

    private static string? Text(JsonNode? node) => node is JsonValue value && value.GetValueKind() == JsonValueKind.String ? value.GetValue<string>() : null;

    // Written atomically with owner-only permissions.
    public void Save(string path)
    {
        var directory = Path.GetDirectoryName(path);
        if (directory is not null) _ = Directory.CreateDirectory(directory);
        var temporary = path + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(this, CustomServerJsonContext.Default.CustomServerConfig));
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(temporary, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        File.Move(temporary, path, overwrite: true);
    }

    // What the settings UI may show: everything but the key itself.
    [JsonIgnore]
    public ProviderConfigResult Public => new(Address, Model, Key.Length > 0, Shape, Grammar);

    // The server's base URL: http(s)://host[:port][/path] with any /v1, /chat/completions and trailing slash removed.
    public static string NormalizeAddress(string text)
    {
        var candidate = (text ?? "").Trim();
        if (candidate.Length == 0) throw new ProviderException("enter the server's address", ProviderErrorCodes.BadRequest);
        if (!candidate.Contains("://", StringComparison.Ordinal)) candidate = "http://" + candidate;
        if (!Uri.TryCreate(candidate, UriKind.Absolute, out var uri)) throw new ProviderException("the address is not a URL", ProviderErrorCodes.BadRequest);
        if (uri.Scheme is not ("http" or "https")) throw new ProviderException("the address must start with http:// or https://", ProviderErrorCodes.BadRequest);
        if (uri.Host.Length == 0) throw new ProviderException("the address has no host", ProviderErrorCodes.BadRequest);
        var path = uri.AbsolutePath.TrimEnd('/');
        foreach (var suffix in new[] { "/chat/completions", "/v1" })
            if (path.EndsWith(suffix, StringComparison.Ordinal)) path = path[..^suffix.Length];
        return uri.Scheme + "://" + uri.Authority + path;
    }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower, WriteIndented = true)]
[JsonSerializable(typeof(CustomServerConfig))]
internal sealed partial class CustomServerJsonContext : JsonSerializerContext;

// What the settings UI asks of a server the player runs: read the record, save new fields while checking the
// endpoint, and follow the status and model list.
public interface ICustomServerSetup
{
    ProviderStatus Status { get; }

    ProviderConfigResult Record { get; }

    IReadOnlyList<ProviderModelWire> Models { get; }

    Task LoadAsync(CancellationToken token);

    // Key null keeps the saved key, an empty string clears it.
    Task<ProviderStatus> ConfigureAsync(string address, string? key, string model, CancellationToken token);
}

// Any endpoint that speaks the OpenAI chat API (llama.cpp's server, llamafile, vLLM, Ollama, LM Studio, a box of
// the player's elsewhere). The reply's shape is forced by whatever the endpoint supports, probed on first use and
// remembered in the record: llama.cpp's grammar extension when /props says the server is llama.cpp, else
// response_format of type json_schema, else a strict function tool, else plain text with the schema spelled out.
// Sampling is the endpoint's own, with Qwen's non-thinking settings when the model name says Qwen.
public sealed class CustomServerProvider(string providersDirectory, HttpClient http, Func<string, string>? jsonOnlyFrame = null) : IProvider, ICustomServerSetup
{
    public static IReadOnlyList<string> Shapes { get; } = ["json_schema", "tool", "json"];
    public const string GrammarShape = "grammar";
    private static readonly TimeSpan CheckTimeout = TimeSpan.FromSeconds(5);
    // a 4xx that means "this request body is not understood" moves the ladder on; auth and not-found do not
    private static readonly HashSet<int> ShapeRejected = [400, 422];

    private readonly string path = Path.Combine(providersDirectory, CustomServerConfig.FileName);
    private readonly Func<string, string> jsonOnly = jsonOnlyFrame ?? DefaultJsonOnlyFrame;
    private readonly Lock gate = new();
    private CustomServerConfig config = new();
    private IReadOnlyList<ProviderModelWire> models = [];
    private ProviderStatus status = new(ModelProviders.WireName(ModelProvider.CustomServer), false, "", "", NeedsLogin: true);

    // The json-only frame in English; the mod installs the translated one.
    public static string DefaultJsonOnlyFrame(string schema) =>
        "Reply with one JSON object only, nothing before or after it, matching this JSON schema exactly:\n" + schema;

    public string Name => ModelProviders.WireName(ModelProvider.CustomServer);

    public int MaxConcurrentJobs => 1;

    public bool ConstrainsReplies
    {
        get
        {
            lock (gate) return config.Grammar == true;
        }
    }

    public ProviderStatus Status
    {
        get
        {
            lock (gate) return status;
        }
    }

    public Action<ProviderStatus>? StatusChanged { get; set; }

    public ProviderConfigResult Record
    {
        get
        {
            lock (gate) return config.Public;
        }
    }

    public IReadOnlyList<ProviderModelWire> Models
    {
        get
        {
            lock (gate) return models;
        }
    }

    internal CustomServerConfig Config
    {
        get
        {
            lock (gate) return config;
        }
    }

    // Reads the record; a saved address is checked.
    public async Task StartAsync(CancellationToken token)
    {
        lock (gate) config = CustomServerConfig.Load(path);
        if (Config.Address.Length > 0) _ = await CheckAsync(token).ConfigureAwait(false);
        else Publish(false);
    }

    public Task LoadAsync(CancellationToken token)
    {
        lock (gate) config = CustomServerConfig.Load(path);
        return Task.CompletedTask;
    }

    public Task<ProviderStatus> ConfigureAsync(string address, string? key, string model, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(model);
        var normalized = CustomServerConfig.NormalizeAddress(address);
        lock (gate)
        {
            var changed = !string.Equals(normalized, config.Address, StringComparison.Ordinal);
            config = new CustomServerConfig(normalized, key ?? config.Key, model.Trim(), changed ? null : config.Shape, changed ? null : config.Grammar);
            config.Save(path);
        }
        return CheckAsync(token);
    }

    // Reaches the endpoint: its model list, whether it is llama.cpp, and whether the key is accepted.
    public async Task<ProviderStatus> CheckAsync(CancellationToken token)
    {
        var current = Config;
        if (current.Address.Length == 0)
        {
            Publish(false);
            return Status;
        }
        HttpStatusCode code;
        string body;
        try
        {
            using var bounded = CancellationTokenSource.CreateLinkedTokenSource(token);
            bounded.CancelAfter(CheckTimeout);
            using var request = Request(HttpMethod.Get, current, OpenAiChat.Models);
            using var response = await http.SendAsync(request, bounded.Token).ConfigureAwait(false);
            code = response.StatusCode;
            body = await response.Content.ReadAsStringAsync(bounded.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException || (ex is OperationCanceledException && !token.IsCancellationRequested))
        {
            Fail(ProviderLimit.Unavailable, $"cannot reach {current.Address}: {Describe(ex)}");
            Publish(false);
            return Status;
        }
        if (code is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            Fail(ProviderLimit.Ok, "the key was refused");
            Publish(false);
            return Status;
        }
        // a chat endpoint without a model list still works; the model is typed in
        var listed = code == HttpStatusCode.OK ? ParseModels(body) : [];
        lock (gate) models = listed;
        if (current.Grammar is null) await DetectLlamaCppAsync(current, token).ConfigureAwait(false);
        lock (gate)
        {
            if (config.Model.Length == 0 && listed.Count > 0)
            {
                config = config with { Model = listed[0].Slug };
                config.Save(path);
            }
            status = status with { Limit = ProviderLimit.Ok, LimitDetail = "", LastError = "" };
        }
        Publish(Config.Model.Length > 0);
        if (Config.Model.Length == 0) Fail(ProviderLimit.Ok, "enter the model's name");
        return Status;
    }

    // llama.cpp's server (and llamafile) answer /props; only then is the grammar extension trusted.
    private async Task DetectLlamaCppAsync(CustomServerConfig current, CancellationToken token)
    {
        var found = false;
        try
        {
            using var bounded = CancellationTokenSource.CreateLinkedTokenSource(token);
            bounded.CancelAfter(CheckTimeout);
            using var request = Request(HttpMethod.Get, current, "/props");
            using var response = await http.SendAsync(request, bounded.Token).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.OK)
            {
                var body = await response.Content.ReadAsStringAsync(bounded.Token).ConfigureAwait(false);
                found = JsonNode.Parse(body) is JsonObject props && props.ContainsKey("default_generation_settings");
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException || (ex is OperationCanceledException && !token.IsCancellationRequested))
        {
            found = false;
        }
        lock (gate)
        {
            config = config with { Grammar = found };
            config.Save(path);
        }
        if (found) LogTool.Message($"{current.Address} is llama.cpp; grammars will constrain its replies");
    }

    private static IReadOnlyList<ProviderModelWire> ParseModels(string body)
    {
        try
        {
            return OpenAiChat.ListedModels(JsonNode.Parse(body));
        }
        catch (JsonException)
        {
            return [];
        }
    }

    public async Task<StructuredReply> CompleteAsync(StructuredRequest request, string prompt, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(prompt);
        var current = Config;
        if (current.Address.Length == 0) throw new ProviderException("no server address is set", ProviderErrorCodes.Unconfigured);
        if (current.Model.Length == 0) throw new ProviderException("no model is chosen", ProviderErrorCodes.NoModel);
        if (current.Grammar == true) return await ChatAsync(request, Body(request, prompt, current, GrammarShape), current, token).ConfigureAwait(false);

        var shapes = current.Shape is { } known ? [known] : Shapes;
        for (var index = 0; index < shapes.Count; index++)
        {
            var shape = shapes[index];
            try
            {
                var reply = await ChatAsync(request, Body(request, prompt, current, shape), current, token).ConfigureAwait(false);
                lock (gate)
                {
                    if (!string.Equals(config.Shape, shape, StringComparison.Ordinal))
                    {
                        config = config with { Shape = shape };
                        config.Save(path);
                    }
                }
                return reply;
            }
            catch (ProviderException error) when (ShapeRejected.Contains(error.HttpStatus) && index < shapes.Count - 1)
            {
                LogTool.Message($"{current.Address} rejected the {shape} shape ({error.Message}); trying the next");
            }
        }
        throw new ProviderException("the server accepted none of the reply shapes", ProviderErrorCodes.NoShape);
    }

    // The request body for one shape: the system text (with the schema spelled out for the json shape), the prompt,
    // Qwen's sampling for a Qwen model, and the shape's own fields.
    public JsonObject Body(StructuredRequest request, string prompt, CustomServerConfig current, string shape)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(current);
        var schema = request.Shape.ToSchema();
        _ = schema.Remove("$schema");
        var instructions = request.Instructions;
        if (string.Equals(shape, "json", StringComparison.Ordinal))
        {
            var spelled = jsonOnly(schema.ToJsonString());
            instructions = instructions.Length > 0 ? instructions + "\n\n" + spelled : spelled;
        }
        var messages = new JsonArray();
        if (instructions.Length > 0) messages.Add(new JsonObject { ["role"] = "system", ["content"] = instructions });
        messages.Add(new JsonObject { ["role"] = "user", ["content"] = prompt });
        var body = new JsonObject { ["model"] = current.Model, ["messages"] = messages, ["max_tokens"] = request.MaxTokens };
        if (current.Model.Contains("qwen", StringComparison.OrdinalIgnoreCase))
        {
            body["temperature"] = 0.7;
            body["top_p"] = 0.8;
            body["presence_penalty"] = 1.5;
            if (current.Grammar == true)
            {
                body["top_k"] = 20;
                body["repeat_penalty"] = 1.0;
            }
        }
        switch (shape)
        {
            case GrammarShape:
                body["grammar"] = request.Shape.ToGrammar();
                break;
            case "json_schema":
                body["response_format"] = new JsonObject
                {
                    ["type"] = "json_schema",
                    ["json_schema"] = new JsonObject { ["name"] = request.Name, ["schema"] = schema, ["strict"] = true },
                };
                break;
            case "tool":
                body["tools"] = new JsonArray(new JsonObject
                {
                    ["type"] = "function",
                    ["function"] = new JsonObject { ["name"] = request.Name, ["parameters"] = schema, ["strict"] = true },
                });
                body["tool_choice"] = new JsonObject { ["type"] = "function", ["function"] = new JsonObject { ["name"] = request.Name } };
                break;
            default:
                break;
        }
        return body;
    }

    private async Task<StructuredReply> ChatAsync(StructuredRequest request, JsonObject body, CustomServerConfig current, CancellationToken token)
    {
        var clock = Stopwatch.StartNew();
        using var span = DevLog.Provider.Method($"{request.Name} {current.Model}");
        HttpStatusCode code;
        string text;
        try
        {
            using var bounded = CancellationTokenSource.CreateLinkedTokenSource(token);
            bounded.CancelAfter(request.Timeout);
            using var message = Request(HttpMethod.Post, current, OpenAiChat.Completions);
            message.Content = OpenAiChat.Body(body);
            using var response = await http.SendAsync(message, bounded.Token).ConfigureAwait(false);
            code = response.StatusCode;
            text = await response.Content.ReadAsStringAsync(bounded.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw Failed(span, ProviderLimit.Unavailable, $"{current.Address} did not answer within {request.Timeout.TotalSeconds:0}s", ProviderErrorCodes.Timeout);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            throw Failed(span, ProviderLimit.Unavailable, $"cannot reach {current.Address}: {Describe(ex)}", ProviderErrorCodes.Unreachable);
        }
        var statusCode = (int)code;
        if (code is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            throw Failed(span, ProviderLimit.Ok, "the key was refused", ProviderErrorCodes.KeyRefused, statusCode);
        if (code == HttpStatusCode.NotFound)
            throw Failed(span, ProviderLimit.Ok, $"{current.Address} has no chat endpoint", ProviderErrorCodes.NotFound, statusCode);
        if (statusCode >= 500)
            throw Failed(span, ProviderLimit.Unavailable, $"{current.Address} answered {statusCode}", ProviderErrorCodes.ServerError, statusCode);
        if (code != HttpStatusCode.OK)
        {
            var error = new ProviderException($"{current.Address} answered {statusCode}: {OpenAiChat.ErrorMessage(text)}", ProviderErrorCodes.BadRequest, statusCode);
            _ = span.Fail(error);
            throw error;
        }
        try
        {
            var data = OpenAiChat.Parse(text);
            var reply = OpenAiChat.Text(data);
            var usage = OpenAiChat.UsageOf(data);
            ProviderStatus counted;
            lock (gate)
            {
                status = status.Counting(usage) with { Limit = ProviderLimit.Ok, LimitDetail = "" };
                counted = status;
            }
            StatusChanged?.Invoke(counted);
            DevLog.Provider.Debug($"{request.Name} on {current.Model}: {clock.Elapsed.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture)} s, prompt {usage.InputTokens?.ToString(CultureInfo.InvariantCulture) ?? "?"} tokens, completion {usage.OutputTokens?.ToString(CultureInfo.InvariantCulture) ?? "?"} tokens");
            return span.Return(new StructuredReply(reply, usage, current.Model));
        }
        catch (ProviderException error) when (span.Fail(error))
        {
            throw;
        }
    }

    private ProviderException Failed(TraceSpan span, ProviderLimit limit, string message, string code, int httpStatus = 0)
    {
        Fail(limit, message);
        var error = new ProviderException(message, code, httpStatus);
        _ = span.Fail(error);
        return error;
    }

    private static HttpRequestMessage Request(HttpMethod method, CustomServerConfig current, string path)
    {
        var request = new HttpRequestMessage(method, new Uri(current.Address + path));
        if (current.Key.Length > 0) request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", current.Key);
        return request;
    }

    private static string Describe(Exception ex) => $"{ex.GetType().Name}: {ex.Message}".TrimEnd(':', ' ');

    private void Fail(ProviderLimit limit, string message)
    {
        LogTool.Warning($"custom server: {message}");
        ProviderStatus failed;
        lock (gate)
        {
            status = status with { Limit = limit, LimitDetail = limit == ProviderLimit.Ok ? "" : message, LastError = message };
            failed = status;
        }
        StatusChanged?.Invoke(failed);
    }

    private void Publish(bool ready)
    {
        ProviderStatus published;
        lock (gate)
        {
            status = status with { Ready = ready, Account = config.Address, Model = config.Model, NeedsLogin = config.Address.Length == 0 };
            published = status;
        }
        StatusChanged?.Invoke(published);
    }
}
