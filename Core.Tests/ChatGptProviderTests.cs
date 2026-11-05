using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using AICore.Providers;

namespace AICore.Tests;

// The Responses and token endpoints as a fake handler, scripted per test: Replies answers the responses URL in
// order (an SSE text, a response, or a function of the request), the token endpoint refreshes, the listing names
// the account's models.
internal sealed class FakeOpenAi
{
    public FakeHttpHandler Handler { get; } = new();

    public Queue<object> Replies { get; } = new();

    public List<JsonObject> Bodies { get; } = [];

    public List<string> Authorizations { get; } = [];

    public int Refreshes { get; private set; }

    public int Listings { get; private set; }

    // the listing fails this many times before answering
    public int ListingFailures { get; set; }

    public string ModelsJson { get; set; } = """{"models":[{"slug":"gpt-a","display_name":"A","visibility":"list"},{"slug":"gpt-hidden","visibility":"hidden"}]}""";

    public static string TieredModelsJson => """{"models":[{"slug":"gpt-6.1-sol","display_name":"GPT-6.1 Sol","visibility":"list"},{"slug":"gpt-6-astra","display_name":"GPT-6 Astra","visibility":"list"},{"slug":"gpt-5.6-luna","display_name":"GPT-5.6 Luna","visibility":"list"},{"slug":"gpt-6-luna","display_name":"GPT-6 Luna","visibility":"list"}]}""";

    public FakeOpenAi()
    {
        Handler.Route(new Uri(ChatGptAuth.TokenUrl), request =>
        {
            Refreshes++;
            var form = FakeOpenAiAuth.Form(request);
            if (form.GetValueOrDefault("refresh_token") == "stale") return FakeOpenAiAuth.JsonResponse(HttpStatusCode.BadRequest, """{"error":"refresh_token_expired"}""");
            return FakeOpenAiAuth.JsonResponse(HttpStatusCode.OK, """{"access_token":"access-2","refresh_token":"refresh-2","expires_in":3600}""");
        });
        Handler.Status(new Uri(ChatGptAuth.RevokeUrl), HttpStatusCode.OK);
        Handler.Route(new Uri(ChatGptWire.ModelsUrl), _ =>
        {
            Listings++;
            if (Listings <= ListingFailures) throw new HttpRequestException("");
            return FakeOpenAiAuth.JsonResponse(HttpStatusCode.OK, ModelsJson);
        });
        Handler.Route(new Uri(ChatGptWire.ResponsesUrl), request =>
        {
            Bodies.Add((JsonObject)JsonNode.Parse(request.Content!.ReadAsStringAsync().GetAwaiter().GetResult())!);
            Authorizations.Add(request.Headers.Authorization?.ToString() ?? "");
            if (Replies.Count == 0) throw new InvalidOperationException("the fake has no reply left");
            var reply = Replies.Dequeue();
            if (reply is Func<HttpRequestMessage, HttpResponseMessage> scripted) reply = scripted(request);
            if (reply is HttpResponseMessage response) return response;
            var stream = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent((string)reply, Encoding.UTF8, "text/event-stream") };
            stream.Headers.Add("x-ratelimit-remaining-requests", "99");
            stream.Headers.Add("x-request-id", "req-1");
            return stream;
        });
    }

    public HttpClient CreateClient() => Handler.CreateClient();

    public static string Sse(params JsonObject[] events) => string.Concat(events.Select(e => $"event: {e["type"]}\ndata: {e.ToJsonString()}\n\n"));

    public static JsonObject Completed(string text, JsonObject? usage = null, bool asTool = false)
    {
        var item = asTool
            ? new JsonObject { ["type"] = "function_call", ["name"] = "answer", ["arguments"] = text }
            : new JsonObject { ["type"] = "message", ["content"] = new JsonArray(new JsonObject { ["type"] = "output_text", ["text"] = text }) };
        return new JsonObject
        {
            ["type"] = "response.completed",
            ["response"] = new JsonObject
            {
                ["output"] = new JsonArray(item),
                ["usage"] = usage ?? new JsonObject { ["input_tokens"] = 20, ["output_tokens"] = 4, ["input_tokens_details"] = new JsonObject { ["cached_tokens"] = 8 } },
            },
        };
    }

    public static string Answer(string text, bool asTool = false) => Sse(Completed(text, asTool: asTool));

    public static HttpResponseMessage Error(HttpStatusCode status, string code, string message, string? param = null, IReadOnlyDictionary<string, string>? headers = null)
    {
        var error = new JsonObject { ["code"] = code, ["message"] = message };
        if (param is not null) error["param"] = param;
        var response = FakeOpenAiAuth.JsonResponse(status, new JsonObject { ["error"] = error }.ToJsonString());
        foreach (var (name, value) in headers ?? new Dictionary<string, string>(StringComparer.Ordinal)) response.Headers.Add(name, value);
        return response;
    }

    public static HttpResponseMessage Detail(HttpStatusCode status, string detail, IReadOnlyDictionary<string, string>? headers = null)
    {
        var response = FakeOpenAiAuth.JsonResponse(status, new JsonObject { ["detail"] = detail }.ToJsonString());
        foreach (var (name, value) in headers ?? new Dictionary<string, string>(StringComparer.Ordinal)) response.Headers.Add(name, value);
        return response;
    }

    public static string FailedStream(string code, string message = "m") =>
        Sse(new JsonObject { ["type"] = "response.failed", ["response"] = new JsonObject { ["error"] = new JsonObject { ["code"] = code, ["message"] = message } } });

    public static HttpResponseMessage Refusal(string message, string param, string code = "unsupported_value") => Error(HttpStatusCode.BadRequest, code, message, param);

    public static HttpResponseMessage UnsupportedEffort(string value, string supported) =>
        Refusal($"Unsupported value: '{value}' is not supported with the 'gpt-a' model. Supported values are: {supported}.", "reasoning.effort");

    public static HttpResponseMessage NoEffort => Refusal("Unsupported parameter: 'reasoning.effort' is not supported with this model.", "reasoning.effort", "unsupported_parameter");
}

// Stands in for the provider's waits and records each one.
internal sealed class Waits
{
    public List<TimeSpan> Seconds { get; } = [];

    public Task Sleep(TimeSpan pause, CancellationToken token)
    {
        Seconds.Add(pause);
        return Task.CompletedTask;
    }
}

public class ChatGptProviderTests : IDisposable
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);
    private static readonly RsaTestKey Key = new();
    private readonly string _root = Path.Combine(Path.GetTempPath(), "rwai-chatgpt-" + Guid.NewGuid().ToString("N"));
    private readonly List<HttpClient> _clients = [];
    private DateTimeOffset _now = DateTimeOffset.UtcNow;

    private string Providers => Path.Combine(_root, "providers");

    private string CredentialsPath => Path.Combine(Providers, ChatGptAuth.CredentialsFile);

    public void Dispose()
    {
        foreach (var client in _clients) client.Dispose();
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
        GC.SuppressFinalize(this);
    }

    private static readonly ReplyShape Shape = ReplyShape.Obj(("answer", ReplyShape.Str(1, 10)));

    // converse asks for a low effort and a low verbosity; describe_art asks for neither
    private static StructuredRequest Request(string name = "converse", string instructions = "Be brief.", int timeoutSeconds = 30) =>
        new(name, instructions, "Answer.", Shape, SupportedLanguage.English, null, 10, TimeSpan.FromSeconds(timeoutSeconds));

    private ChatGptProvider Make(FakeOpenAi fake, ChatGptCredentials? saved, Waits? waits = null, string pinned = "")
    {
        if (saved is not null) saved.Save(CredentialsPath);
        var http = fake.CreateClient();
        _clients.Add(http);
        return new ChatGptProvider(Providers, http, (waits ?? new Waits()).Sleep, () => _now, pinned);
    }

    // A provider with a signed-in account whose plan permission holds.
    private ChatGptProvider Signed(FakeOpenAi fake, Waits? waits = null) => Make(fake, FakeOpenAiAuth.Credentials(accessToken: "access-1", refreshToken: "refresh-1"), waits);

    private static Task<StructuredReply> Ask(ChatGptProvider provider, StructuredRequest? request = null) =>
        Validation.OnceAsync(provider, request ?? Request(), Validation.DefaultRetryFrame, CancellationToken.None);

    private static string Effort(JsonObject body) => (body["reasoning"] as JsonObject)?["effort"]?.GetValue<string>() ?? "-";

    [Fact]
    public async Task Without_an_account_the_provider_needs_a_login()
    {
        var fake = new FakeOpenAi();
        var provider = Make(fake, null);
        await provider.StartAsync(CancellationToken.None);
        var status = provider.Status;
        Assert.True(status.NeedsLogin && !status.Ready && status.Account.Length == 0);
        var error = await Assert.ThrowsAsync<ProviderException>(() => Ask(provider));
        Assert.Equal(ProviderErrorCodes.SignedOut, error.Code);
        Assert.StartsWith("urn:uuid:", File.ReadAllText(Path.Combine(Providers, ChatGptAuth.HostIdFile)), StringComparison.Ordinal);
        Assert.False(provider.Account.SignedIn);
    }

    [Fact]
    public async Task A_saved_account_with_plan_use_is_ready_and_answers_through_the_text_format()
    {
        var fake = new FakeOpenAi();
        fake.Replies.Enqueue(FakeOpenAi.Sse(new JsonObject { ["type"] = "response.created" }, new JsonObject { ["type"] = "response.output_text.delta", ["delta"] = "{" }, FakeOpenAi.Completed("""{"answer": "yes"}""")));
        var provider = Signed(fake);
        var published = new List<ProviderStatus>();
        provider.StatusChanged = published.Add;
        await provider.StartAsync(CancellationToken.None);
        Assert.True(provider.Status.Ready);
        Assert.Equal("player@example.com", provider.Status.Account);
        Assert.Equal(("player@example.com", true), (provider.Account.Account, provider.Account.SignedIn));

        var reply = await Ask(provider);
        Assert.Equal("""{"answer": "yes"}""", reply.Text);
        Assert.Equal(new Usage(20, 4, 8), reply.Usage);
        Assert.Equal("gpt-a", reply.Model);
        var body = fake.Bodies[0];
        Assert.Equal((false, true, "gpt-a"), (body["store"]!.GetValue<bool>(), body["stream"]!.GetValue<bool>(), body["model"]!.GetValue<string>()));
        Assert.Equal("Be brief.", body["instructions"]!.GetValue<string>());
        Assert.True(JsonNode.DeepEquals(new JsonArray(new JsonObject { ["role"] = "user", ["content"] = "Answer." }), body["input"]));
        var schema = Shape.ToSchema();
        _ = schema.Remove("$schema");
        Assert.True(JsonNode.DeepEquals(new JsonObject { ["type"] = "json_schema", ["name"] = "converse", ["schema"] = schema, ["strict"] = true }, body["text"]!["format"]));
        Assert.Equal(("low", "low", "rwai-converse"), (Effort(body), body["text"]!["verbosity"]!.GetValue<string>(), body["prompt_cache_key"]!.GetValue<string>()));
        Assert.False(body.ContainsKey("tools") || body.ContainsKey("temperature") || body.ContainsKey("max_output_tokens"));
        Assert.Equal("Bearer access-1", fake.Authorizations[0]);
        Assert.Equal(("99", "req-1"), (provider.LastHeaders["x-ratelimit-remaining-requests"], provider.LastHeaders["x-request-id"]));
        Assert.Equal(2, provider.LastHeaders.Count);
        var status = provider.Status;
        Assert.Equal((1, 20L, 4L, ProviderLimit.Ok), (status.Requests, status.TokensIn, status.TokensOut, status.Limit));
        Assert.Contains(published, s => s.Requests == 1);
    }

    [Fact]
    public async Task The_text_format_falls_back_to_a_strict_tool_when_the_route_rejects_it()
    {
        var fake = new FakeOpenAi();
        fake.Replies.Enqueue(FakeOpenAi.Error(HttpStatusCode.BadRequest, ChatGptWire.UnsupportedCapabilityCode, "unsupported", "text.format"));
        fake.Replies.Enqueue(FakeOpenAi.Answer("""{"answer": "ok"}""", asTool: true));
        fake.Replies.Enqueue(FakeOpenAi.Answer("""{"answer": "again"}""", asTool: true));
        var provider = Signed(fake);
        await provider.StartAsync(CancellationToken.None);
        Assert.Equal("""{"answer": "ok"}""", (await Ask(provider)).Text);
        Assert.Equal("""{"answer": "again"}""", (await Ask(provider)).Text);
        var bodies = fake.Bodies;
        Assert.True(bodies[0].ContainsKey("text") && !bodies[0].ContainsKey("tools"));
        var schema = Shape.ToSchema();
        _ = schema.Remove("$schema");
        Assert.True(JsonNode.DeepEquals(new JsonArray(new JsonObject { ["type"] = "function", ["name"] = "converse", ["parameters"] = schema, ["strict"] = true }), bodies[1]["tools"]));
        Assert.True(JsonNode.DeepEquals(new JsonObject { ["type"] = "function", ["name"] = "converse" }, bodies[1]["tool_choice"]));
        // the verbosity still rides along in text without the format
        Assert.True(JsonNode.DeepEquals(new JsonObject { ["verbosity"] = "low" }, bodies[1]["text"]));
        Assert.True(bodies[2].ContainsKey("tools"));
        Assert.True(provider.UsesTool);
    }

    [Fact]
    public void Option_memory_steps_to_the_nearest_supported_value_the_tie_going_up()
    {
        var efforts = new OptionMemory(ChatGptOption.Effort);
        Assert.Equal("minimal", efforts.Value("gpt-a", "minimal"));
        Assert.Null(efforts.Value("gpt-a", null));
        var refused = new ProviderException("ChatGPT: unsupported_value Unsupported value: 'minimal' is not supported with the 'gpt-a' model. Supported values are: 'none', 'low', 'medium', 'high', 'xhigh', and 'max'. (param reasoning.effort)", "unsupported_value", 400);
        Assert.True(ChatGptOption.Effort.RefusedBy(refused));
        // none and low are as near to minimal; the tie goes up, toward the model's default, never to its default itself
        Assert.Equal("low", efforts.Refuse("gpt-a", "minimal", refused));
        Assert.Equal("low", efforts.Value("gpt-a", "minimal"));
        Assert.Equal("xhigh", efforts.Value("gpt-a", "xhigh"));
        Assert.Equal("minimal", efforts.Value("gpt-b", "minimal"));
    }

    [Fact]
    public void A_model_without_none_is_asked_at_its_least_effort()
    {
        var efforts = new OptionMemory(ChatGptOption.Effort);
        var refused = new ProviderException("ChatGPT: 400 Unsupported value: 'none' is not supported. Supported values are: 'low', 'medium', 'high', and 'xhigh'.", "", 400);
        Assert.Equal("low", efforts.Refuse("gpt-a", "none", refused));
    }

    [Fact]
    public void A_refusal_that_names_no_values_steps_through_the_ladder()
    {
        var efforts = new OptionMemory(ChatGptOption.Effort);
        var vague = new ProviderException("ChatGPT: 400 Invalid value for reasoning.", "", 400);
        // the request keeps asking for low; each refusal of what was sent moves the nearest allowed rung on
        Assert.Equal("medium", efforts.Refuse("gpt-a", "low", vague));
        Assert.Equal("medium", efforts.Value("gpt-a", "low"));
        _ = efforts.Refuse("gpt-a", "medium", vague);
        Assert.Equal("minimal", efforts.Value("gpt-a", "low"));
        _ = efforts.Refuse("gpt-a", "minimal", vague);
        Assert.Equal("high", efforts.Value("gpt-a", "low"));
    }

    [Fact]
    public void Only_a_model_that_takes_no_effort_at_all_goes_without_one()
    {
        var efforts = new OptionMemory(ChatGptOption.Effort);
        var none = new ProviderException("ChatGPT: unsupported_parameter Unsupported parameter: 'reasoning.effort' is not supported with this model.", "unsupported_parameter", 400);
        Assert.Null(efforts.Refuse("gpt-a", "low", none));
        Assert.Null(efforts.Value("gpt-a", "high"));
        Assert.Equal("high", efforts.Value("gpt-b", "high"));
        // a value off the ladder is sent as is until refused
        Assert.Equal("odd", efforts.Value("gpt-b", "odd"));
        Assert.Null(efforts.Refuse("gpt-b", "odd", new ProviderException("ChatGPT: 400 bad reasoning", "", 400)));
        Assert.Null(efforts.Value("gpt-b", "odd"));
    }

    [Fact]
    public async Task A_refused_effort_is_relearnt_and_the_request_repeated_with_what_the_model_takes()
    {
        var fake = new FakeOpenAi();
        fake.Replies.Enqueue(FakeOpenAi.UnsupportedEffort("low", "'medium', 'high', and 'xhigh'"));
        fake.Replies.Enqueue(FakeOpenAi.Answer("""{"answer": "ok"}"""));
        fake.Replies.Enqueue(FakeOpenAi.Answer("""{"answer": "again"}"""));
        var provider = Signed(fake);
        await provider.StartAsync(CancellationToken.None);
        _ = await Ask(provider);
        _ = await Ask(provider);
        Assert.Equal(["low", "medium", "medium"], fake.Bodies.Select(Effort));
        Assert.Equal(2, provider.Status.Requests);
    }

    [Fact]
    public async Task A_model_that_takes_no_effort_is_asked_without_one_from_then_on()
    {
        var fake = new FakeOpenAi();
        fake.Replies.Enqueue(FakeOpenAi.NoEffort);
        fake.Replies.Enqueue(FakeOpenAi.Answer("""{"answer": "ok"}"""));
        fake.Replies.Enqueue(FakeOpenAi.Answer("""{"answer": "again"}"""));
        var provider = Signed(fake);
        await provider.StartAsync(CancellationToken.None);
        _ = await Ask(provider);
        _ = await Ask(provider);
        Assert.Equal(["low", "-", "-"], fake.Bodies.Select(Effort));
    }

    [Fact]
    public async Task A_low_verbosity_rides_with_the_format_and_the_tool_and_a_refusal_drops_it()
    {
        var fake = new FakeOpenAi();
        fake.Replies.Enqueue(FakeOpenAi.Error(HttpStatusCode.BadRequest, ChatGptWire.UnsupportedCapabilityCode, "no format"));
        fake.Replies.Enqueue(FakeOpenAi.Refusal("Unsupported parameter: 'text.verbosity' is not supported with this model.", "text.verbosity", "unsupported_parameter"));
        fake.Replies.Enqueue(FakeOpenAi.Answer("""{"answer": "ok"}""", asTool: true));
        var provider = Signed(fake);
        await provider.StartAsync(CancellationToken.None);
        _ = await Ask(provider);
        var bodies = fake.Bodies;
        Assert.Equal(("low", "json_schema"), (bodies[0]["text"]!["verbosity"]!.GetValue<string>(), bodies[0]["text"]!["format"]!["type"]!.GetValue<string>()));
        Assert.True(JsonNode.DeepEquals(new JsonObject { ["verbosity"] = "low" }, bodies[1]["text"]) && bodies[1].ContainsKey("tools"));
        Assert.True(!bodies[2].ContainsKey("text") && bodies[2].ContainsKey("tools"));
    }

    [Fact]
    public async Task Every_request_carries_its_job_s_cache_key_until_the_route_refuses_one()
    {
        var fake = new FakeOpenAi();
        fake.Replies.Enqueue(FakeOpenAi.Refusal("Unknown parameter: 'prompt_cache_key'.", "prompt_cache_key", "unknown_parameter"));
        fake.Replies.Enqueue(FakeOpenAi.Answer("""{"answer": "ok"}"""));
        fake.Replies.Enqueue(FakeOpenAi.Answer("""{"answer": "ok"}"""));
        var provider = Signed(fake);
        await provider.StartAsync(CancellationToken.None);
        _ = await Ask(provider);
        _ = await Ask(provider, Request("describe_art"));
        Assert.Equal("rwai-converse", fake.Bodies[0]["prompt_cache_key"]!.GetValue<string>());
        Assert.False(fake.Bodies[1].ContainsKey("prompt_cache_key") || fake.Bodies[2].ContainsKey("prompt_cache_key"));
        Assert.Equal("rwai-describe_art", ChatGptProvider.CacheKey(Request("describe_art")));
    }

    [Fact]
    public void The_job_table_names_values_on_the_ladders()
    {
        foreach (var name in new[] { "converse", "consolidate", "translate_texts" }) Assert.Equal("low", Efforts.Effort(name));
        Assert.Equal("medium", Efforts.Effort("write_origin"));
        Assert.Null(Efforts.Effort("describe_art"));
        Assert.Equal("low", Efforts.Verbosity("converse"));
        Assert.Null(Efforts.Verbosity("write_origin"));
        Assert.Contains("medium", ChatGptOption.Effort.Ladder);
        Assert.Contains("low", ChatGptOption.Verbosity.Ladder);
    }

    [Fact]
    public async Task A_request_without_an_effort_sends_none_and_reads_the_reasoning_tokens()
    {
        var fake = new FakeOpenAi();
        fake.Replies.Enqueue(FakeOpenAi.Sse(FakeOpenAi.Completed("""{"answer": "ok"}""", new JsonObject { ["input_tokens"] = 9, ["output_tokens"] = 7, ["output_tokens_details"] = new JsonObject { ["reasoning_tokens"] = 5 } })));
        var provider = Signed(fake);
        await provider.StartAsync(CancellationToken.None);
        var reply = await Ask(provider, Request("describe_art", instructions: ""));
        Assert.False(fake.Bodies[0].ContainsKey("reasoning") || fake.Bodies[0].ContainsKey("instructions"));
        Assert.True(fake.Bodies[0]["text"]!["format"] is JsonObject);
        Assert.Equal(new Usage(9, 7, null, 5), reply.Usage);
    }

    [Fact]
    public async Task A_reply_off_the_schema_is_asked_again_with_the_error()
    {
        var fake = new FakeOpenAi();
        fake.Replies.Enqueue(FakeOpenAi.Answer("""{"answer": "far too long an answer"}"""));
        fake.Replies.Enqueue(FakeOpenAi.Answer("""{"answer": "ok"}"""));
        var provider = Signed(fake);
        await provider.StartAsync(CancellationToken.None);
        var reply = await Ask(provider);
        Assert.Equal("""{"answer": "ok"}""", reply.Text);
        Assert.Equal(new Usage(40, 8, 16), reply.Usage);
        var second = fake.Bodies[1]["input"]![0]!["content"]!.GetValue<string>();
        Assert.StartsWith("Answer.\n\n", second, StringComparison.Ordinal);
        Assert.Contains("did not fit", second, StringComparison.Ordinal);
        fake.Replies.Enqueue(FakeOpenAi.Answer("not json"));
        fake.Replies.Enqueue(FakeOpenAi.Answer("still not"));
        await Assert.ThrowsAsync<StructuredReplyException>(() => Ask(provider));
    }

    [Fact]
    public async Task Usage_limit_and_outage_codes_set_the_limit_and_a_success_clears_it()
    {
        var fake = new FakeOpenAi();
        fake.Replies.Enqueue(FakeOpenAi.Error(HttpStatusCode.TooManyRequests, ChatGptWire.UsageLimitCode, "cap reached"));
        for (var i = 0; i < ChatGptProvider.TransientAttempts; i++) fake.Replies.Enqueue(FakeOpenAi.FailedStream("subscription_sharing_usage_unavailable", "later"));
        for (var i = 0; i < ChatGptProvider.TransientAttempts; i++) fake.Replies.Enqueue(FakeOpenAi.Detail(HttpStatusCode.ServiceUnavailable, "direct routing unavailable"));
        fake.Replies.Enqueue(FakeOpenAi.Answer("""{"answer": "ok"}"""));
        var provider = Signed(fake);
        await provider.StartAsync(CancellationToken.None);

        var capped = await Assert.ThrowsAsync<ProviderException>(() => Ask(provider));
        Assert.Equal((ChatGptWire.UsageLimitCode, 429), (capped.Code, capped.HttpStatus));
        Assert.True(JobGate.IsThrottle(capped, provider.Status));
        Assert.Equal((ProviderLimit.PlanCap, "cap reached", true), (provider.Status.Limit, provider.Status.LimitDetail, provider.Status.Ready));

        _ = await Assert.ThrowsAsync<ProviderException>(() => Ask(provider));
        Assert.Equal(ProviderLimit.Unavailable, provider.Status.Limit);
        var outage = await Assert.ThrowsAsync<ProviderException>(() => Ask(provider));
        Assert.Equal((503, ProviderLimit.Unavailable), (outage.HttpStatus, provider.Status.Limit));

        _ = await Ask(provider);
        Assert.Equal((ProviderLimit.Ok, ""), (provider.Status.Limit, provider.Status.LimitDetail));
        Assert.Empty(fake.Replies);
    }

    [Fact]
    public async Task A_throttle_is_retried_after_its_retry_after_and_sets_no_limit()
    {
        var fake = new FakeOpenAi();
        fake.Replies.Enqueue(FakeOpenAi.Error(HttpStatusCode.TooManyRequests, "rate_limit_exceeded", "slow down", headers: new Dictionary<string, string>(StringComparer.Ordinal) { ["retry-after"] = "7", ["x-codex-primary-used-percent"] = "40" }));
        fake.Replies.Enqueue(FakeOpenAi.Detail(HttpStatusCode.TooManyRequests, "too many requests"));
        fake.Replies.Enqueue(FakeOpenAi.Answer("""{"answer": "ok"}"""));
        var waits = new Waits();
        var provider = Signed(fake, waits);
        await provider.StartAsync(CancellationToken.None);
        var reply = await Ask(provider);
        Assert.Equal("""{"answer": "ok"}""", reply.Text);
        Assert.Equal(3, fake.Bodies.Count);
        // the first wait honours Retry-After (plus under a second of jitter), the second is jittered backoff
        Assert.InRange(waits.Seconds[0].TotalSeconds, 7, 8);
        Assert.InRange(waits.Seconds[1].TotalSeconds, ChatGptProvider.BackoffBase.TotalSeconds, 2 * ChatGptProvider.BackoffBase.TotalSeconds);
        Assert.Equal((ProviderLimit.Ok, true, 1), (provider.Status.Limit, provider.Status.Ready, provider.Status.Requests));
    }

    [Fact]
    public async Task A_throttle_that_outlasts_the_retries_fails_without_a_limit()
    {
        var fake = new FakeOpenAi();
        for (var i = 0; i < ChatGptProvider.TransientAttempts; i++)
            fake.Replies.Enqueue(FakeOpenAi.Error(HttpStatusCode.TooManyRequests, "rate_limit_exceeded", "slow down", headers: new Dictionary<string, string>(StringComparer.Ordinal) { ["x-ratelimit-remaining-requests"] = "0", ["x-codex-secondary-used-percent"] = "12" }));
        var waits = new Waits();
        var provider = Signed(fake, waits);
        await provider.StartAsync(CancellationToken.None);
        var error = await Assert.ThrowsAsync<ProviderException>(() => Ask(provider));
        Assert.Equal((429, "rate_limit_exceeded"), (error.HttpStatus, error.Code));
        Assert.True(JobGate.IsThrottle(error, provider.Status));
        Assert.Equal(ChatGptProvider.TransientAttempts, fake.Bodies.Count);
        Assert.Equal(ChatGptProvider.TransientAttempts - 1, waits.Seconds.Count);
        Assert.All(waits.Seconds, w => Assert.True(w <= ChatGptProvider.BackoffCap));
        Assert.Equal((ProviderLimit.Ok, true), (provider.Status.Limit, provider.Status.Ready));
        Assert.Contains("slow down", provider.Status.LastError, StringComparison.Ordinal);
        Assert.Equal(("12", "0"), (provider.LastHeaders["x-codex-secondary-used-percent"], provider.LastHeaders["x-ratelimit-remaining-requests"]));
    }

    [Fact]
    public async Task A_retry_after_past_the_budget_is_not_waited_for()
    {
        var fake = new FakeOpenAi();
        fake.Replies.Enqueue(FakeOpenAi.Error(HttpStatusCode.ServiceUnavailable, "subscription_sharing_user_unavailable", "busy", headers: new Dictionary<string, string>(StringComparer.Ordinal) { ["retry-after"] = "30" }));
        var waits = new Waits();
        var provider = Signed(fake, waits);
        await provider.StartAsync(CancellationToken.None);
        var error = await Assert.ThrowsAsync<ProviderException>(() => Ask(provider, Request(timeoutSeconds: 10)));
        Assert.Equal("subscription_sharing_user_unavailable", error.Code);
        Assert.Empty(waits.Seconds);
        Assert.Equal(ProviderLimit.Unavailable, provider.Status.Limit);
    }

    [Fact]
    public async Task A_user_unavailable_answer_is_backed_off_and_the_credentials_kept()
    {
        var fake = new FakeOpenAi();
        fake.Replies.Enqueue(FakeOpenAi.Error(HttpStatusCode.ServiceUnavailable, "subscription_sharing_user_unavailable", "later"));
        fake.Replies.Enqueue(FakeOpenAi.FailedStream("subscription_sharing_user_unavailable"));
        fake.Replies.Enqueue(FakeOpenAi.Answer("""{"answer": "ok"}"""));
        var waits = new Waits();
        var provider = Signed(fake, waits);
        await provider.StartAsync(CancellationToken.None);
        Assert.Equal("""{"answer": "ok"}""", (await Ask(provider)).Text);
        Assert.Equal(2, waits.Seconds.Count);
        Assert.True(waits.Seconds[1] > waits.Seconds[0] / 2);
        Assert.Equal(ProviderLimit.Ok, provider.Status.Limit);
        Assert.True(File.Exists(CredentialsPath));
    }

    [Theory]
    [InlineData("chatpass_v2_scope_not_authorized")]
    [InlineData("chatpass_v2_invalid_authorization_context")]
    public async Task A_permission_context_refusal_fails_once_and_keeps_the_account(string code)
    {
        var fake = new FakeOpenAi();
        fake.Replies.Enqueue(FakeOpenAi.Error(HttpStatusCode.Forbidden, code, "not authorized"));
        var waits = new Waits();
        var provider = Signed(fake, waits);
        await provider.StartAsync(CancellationToken.None);
        var error = await Assert.ThrowsAsync<ProviderException>(() => Ask(provider));
        Assert.Equal((code, 403), (error.Code, error.HttpStatus));
        Assert.Equal((1, 0, 0), (fake.Bodies.Count, waits.Seconds.Count, fake.Refreshes));
        Assert.Equal((true, ProviderLimit.Ok), (provider.Status.Ready, provider.Status.Limit));
        Assert.Contains(code, provider.Status.LastError, StringComparison.Ordinal);
        Assert.True(File.Exists(CredentialsPath));
    }

    [Fact]
    public async Task A_rejected_token_is_refreshed_once_and_the_request_repeated()
    {
        var fake = new FakeOpenAi();
        fake.Replies.Enqueue(FakeOpenAi.Detail(HttpStatusCode.Unauthorized, "expired"));
        fake.Replies.Enqueue(FakeOpenAi.Answer("""{"answer": "ok"}"""));
        var provider = Signed(fake);
        await provider.StartAsync(CancellationToken.None);
        Assert.Equal("""{"answer": "ok"}""", (await Ask(provider)).Text);
        Assert.Equal(1, fake.Refreshes);
        Assert.Equal("Bearer access-2", fake.Authorizations[1]);
        Assert.Equal("refresh-2", ChatGptCredentials.Load(CredentialsPath)!.RefreshToken);

        // a second rejection in the same request means signing in again
        fake.Replies.Enqueue(FakeOpenAi.Detail(HttpStatusCode.Unauthorized, "expired"));
        fake.Replies.Enqueue(FakeOpenAi.Error(HttpStatusCode.Unauthorized, "subscription_sharing_invalid_user", "who"));
        var error = await Assert.ThrowsAsync<ProviderException>(() => Ask(provider));
        Assert.Equal("subscription_sharing_invalid_user", error.Code);
        Assert.False(File.Exists(CredentialsPath));
        Assert.True(provider.Status.NeedsLogin);
    }

    [Fact]
    public async Task An_expiring_token_is_refreshed_at_start_and_a_dead_one_signs_out()
    {
        var fake = new FakeOpenAi();
        var provider = Make(fake, FakeOpenAiAuth.Credentials(savedAt: "2000-01-01T00:00:00Z"));
        await provider.StartAsync(CancellationToken.None);
        Assert.Equal(1, fake.Refreshes);
        Assert.True(provider.Status.Ready);
        Assert.Equal("access-2", provider.Credentials!.AccessToken);

        fake = new FakeOpenAi();
        provider = Make(fake, FakeOpenAiAuth.Credentials(savedAt: "2000-01-01T00:00:00Z", refreshToken: "stale"));
        await provider.StartAsync(CancellationToken.None);
        Assert.True(provider.Status.NeedsLogin && !provider.Status.Ready);
        Assert.Contains("refresh_token_expired", provider.Status.LastError, StringComparison.Ordinal);
        Assert.False(File.Exists(CredentialsPath));
    }

    [Fact]
    public async Task An_account_without_plan_use_is_signed_in_but_not_ready()
    {
        var provider = Make(new FakeOpenAi(), FakeOpenAiAuth.Credentials(scopes: ["openid", "email"]));
        await provider.StartAsync(CancellationToken.None);
        Assert.Equal(("player@example.com", true, false), (provider.Status.Account, provider.Status.NeedsLogin, provider.Status.Ready));
        Assert.Equal(("player@example.com", false), (provider.Account.Account, provider.Account.SignedIn));
    }

    [Fact]
    public async Task Models_logout_and_a_refusal()
    {
        var fake = new FakeOpenAi();
        fake.Replies.Enqueue(FakeOpenAi.Sse(new JsonObject
        {
            ["type"] = "response.completed",
            ["response"] = new JsonObject
            {
                ["output"] = new JsonArray(new JsonObject { ["type"] = "message", ["content"] = new JsonArray(new JsonObject { ["type"] = "refusal", ["refusal"] = "no" }) }),
                ["usage"] = new JsonObject(),
            },
        }));
        var provider = Signed(fake);
        var published = new List<ProviderStatus>();
        provider.StatusChanged = published.Add;
        await provider.StartAsync(CancellationToken.None);
        Assert.Equal([("gpt-a", "A")], await provider.ModelsAsync(CancellationToken.None));
        var error = await Assert.ThrowsAsync<ProviderException>(() => Ask(provider));
        Assert.Equal("refusal", error.Code);
        Assert.True(await provider.LogoutAsync(CancellationToken.None));
        Assert.False(File.Exists(CredentialsPath));
        Assert.True(File.Exists(Path.Combine(Providers, ChatGptAuth.HostIdFile)));
        Assert.True(provider.Status.NeedsLogin && !provider.Status.Ready);
        Assert.Equal("", provider.Status.Account);
        Assert.Equal(ChatGptTiers.Known[0].Slug, provider.Status.Model);
        Assert.False(published[^1].Ready);
    }

    [Fact]
    public async Task Login_start_opens_a_listener_and_cancel_closes_it()
    {
        var provider = Make(new FakeOpenAi(), null);
        await provider.StartAsync(CancellationToken.None);
        var started = await provider.LoginStartAsync(CancellationToken.None);
        Assert.StartsWith(ChatGptAuth.AuthorizeUrl, started.BrowserLink, StringComparison.Ordinal);
        Assert.Contains("dynamic_agent_client", started.BrowserLink, StringComparison.Ordinal);
        Assert.Equal(1, started.Leg);
        Assert.Equal(new ChatGptLoginStatus(ChatGptLoginState.Pending, "", "", 1, started.BrowserLink), provider.LoginStatus(started.LoginId));
        var same = await provider.LoginStartAsync(CancellationToken.None);
        Assert.Equal(started, same);
        await provider.LoginCancelAsync(started.LoginId);
        Assert.Throws<ProviderException>(() => provider.LoginStatus(started.LoginId));
        Assert.Throws<ProviderException>(() => provider.LoginStatus("nope"));
        using var probe = new System.Net.Sockets.TcpClient();
        var port = new Uri(FakeOpenAiAuth.Query(started.BrowserLink)["redirect_uri"]).Port;
        await Assert.ThrowsAsync<System.Net.Sockets.SocketException>(() => probe.ConnectAsync(IPAddress.Loopback, port).WaitAsync(Timeout));
    }

    [Fact]
    public async Task The_request_body_drops_the_schema_header_and_empty_instructions()
    {
        var provider = Make(new FakeOpenAi(), null);
        await provider.StartAsync(CancellationToken.None);
        var body = provider.Body(Request("n", instructions: ""), "u", tool: false);
        Assert.False(body.ContainsKey("instructions"));
        Assert.False(((JsonObject)body["text"]!["format"]!["schema"]!).ContainsKey("$schema"));
        Assert.Equal("u", body["input"]![0]!["content"]!.GetValue<string>());
        Assert.Equal(["model", "input", "store", "stream", "prompt_cache_key", "text"], body.Select(p => p.Key));
    }

    [Fact]
    public async Task An_account_listing_one_model_answers_every_job_on_it()
    {
        var fake = new FakeOpenAi();
        fake.Replies.Enqueue(FakeOpenAi.Answer("""{"answer":"yes"}"""));
        var provider = Signed(fake);
        await provider.StartAsync(CancellationToken.None);
        Assert.Equal("gpt-a", provider.Status.Model);
        Assert.Equal(["gpt-a"], provider.Status.TierModels!.Select(t => t.Model).Distinct(StringComparer.Ordinal));
        _ = await Ask(provider, Request("consolidate"));
        Assert.Equal("gpt-a", fake.Bodies[0]["model"]!.GetValue<string>());
    }

    [Fact]
    public async Task A_failed_first_exchange_keeps_the_registration_for_the_next_sign_in()
    {
        var provider = Make(new FakeOpenAi(), null);
        await provider.StartAsync(CancellationToken.None);
        provider.RetainRegistration("oaiapp_7");
        var path = Path.Combine(Providers, ChatGptAuth.RegistrationFile);
        Assert.Equal("oaiapp_7", File.ReadAllText(path).Trim());
        var started = await provider.LoginStartAsync(CancellationToken.None);
        Assert.Contains("client_id=oaiapp_7", started.BrowserLink, StringComparison.Ordinal);
        Assert.DoesNotContain("agent_name_hint", started.BrowserLink, StringComparison.Ordinal);
        await provider.LoginCancelAsync(started.LoginId);
        Assert.True(await provider.LogoutAsync(CancellationToken.None));
        Assert.True(File.Exists(path), "a sign-out keeps the registration");
    }

    // The token endpoint refuses the registration leg's code and accepts the returning leg's, as in the game.
    private FakeOpenAi TwoLegOpenAi(Func<string> nonceOf, List<Dictionary<string, string>> exchanges, bool refuseSecond = false)
    {
        var fake = new FakeOpenAi();
        fake.Handler.Json(new Uri(ChatGptAuth.JwksUrl), Key.Jwks().ToJsonString());
        fake.Handler.Route(new Uri(ChatGptAuth.TokenUrl), request =>
        {
            var form = FakeOpenAiAuth.Form(request);
            exchanges.Add(form);
            if (form["client_id"] == "oaiapp_1" && (exchanges.Count == 1 || refuseSecond))
                return FakeOpenAiAuth.JsonResponse(HttpStatusCode.BadRequest, """{"error":"invalid_grant"}""");
            return FakeOpenAiAuth.JsonResponse(HttpStatusCode.OK, new JsonObject
            {
                ["access_token"] = "access-2",
                ["refresh_token"] = "refresh-2",
                ["token_type"] = "Bearer",
                ["expires_in"] = 3600,
                ["scope"] = string.Join(' ', ChatGptAuth.Scopes),
                ["id_token"] = Key.Jwt(FakeOpenAiAuth.Claims(nonce: nonceOf())),
            }.ToJsonString());
        });
        return fake;
    }

    // The browser comes back to the current leg's listener with this attempt's state.
    private static async Task<HttpStatusCode> DriveCallbackAsync(ChatGptProvider provider, string loginId, IReadOnlyDictionary<string, string> query)
    {
        var current = provider.LoginStatus(loginId);
        var redirect = FakeOpenAiAuth.Query(current.BrowserLink)["redirect_uri"];
        var builder = new UriBuilder(redirect)
        {
            Query = string.Join('&', query.Append(new KeyValuePair<string, string>("state", provider.CurrentLoginState(loginId))).Select(p => $"{Uri.EscapeDataString(p.Key)}={Uri.EscapeDataString(p.Value)}")),
        };
        using var browser = new HttpClient();
        using var response = await browser.GetAsync(builder.Uri).WaitAsync(Timeout);
        return response.StatusCode;
    }

    private static async Task<ChatGptLoginStatus> UntilAsync(ChatGptProvider provider, string loginId, Func<ChatGptLoginStatus, bool> settled)
    {
        var deadline = DateTime.UtcNow + Timeout;
        while (DateTime.UtcNow < deadline)
        {
            var status = provider.LoginStatus(loginId);
            if (settled(status)) return status;
            await Task.Delay(10);
        }
        return provider.LoginStatus(loginId);
    }

    [Fact]
    public async Task A_refused_registration_code_runs_the_returning_leg_without_a_click()
    {
        var exchanges = new List<Dictionary<string, string>>();
        ChatGptProvider? holder = null;
        var fake = TwoLegOpenAi(() => holder!.CurrentLoginNonce(), exchanges);
        var provider = Make(fake, null);
        holder = provider;
        var published = new List<ProviderStatus>();
        provider.StatusChanged = published.Add;
        await provider.StartAsync(CancellationToken.None);
        var started = await provider.LoginStartAsync(CancellationToken.None);
        Assert.Contains("client_id=dynamic_agent_client", started.BrowserLink, StringComparison.Ordinal);
        Assert.Contains("agent_name_hint=RimWorldAI", started.BrowserLink, StringComparison.Ordinal);

        Assert.Equal(HttpStatusCode.OK, await DriveCallbackAsync(provider, started.LoginId, new Dictionary<string, string>(StringComparer.Ordinal) { ["code"] = "registration-code", ["client_id"] = "oaiapp_1" }));
        var second = await UntilAsync(provider, started.LoginId, s => s.Leg == 2);
        Assert.Equal((2, ChatGptLoginState.Pending), (second.Leg, second.State));
        var query = FakeOpenAiAuth.Query(second.BrowserLink);
        Assert.Equal("oaiapp_1", query["client_id"]);
        Assert.False(query.ContainsKey("agent_name_hint") || query.ContainsKey("id_token_hint"));
        Assert.Equal("oaiapp_1", File.ReadAllText(Path.Combine(Providers, ChatGptAuth.RegistrationFile)).Trim());

        Assert.Equal(HttpStatusCode.OK, await DriveCallbackAsync(provider, started.LoginId, new Dictionary<string, string>(StringComparer.Ordinal) { ["code"] = "returning-code" }));
        var done = await UntilAsync(provider, started.LoginId, s => s.State != ChatGptLoginState.Pending);
        Assert.Equal((ChatGptLoginState.Done, ""), (done.State, done.Error));
        Assert.Equal(["oaiapp_1", "oaiapp_1"], exchanges.Select(e => e["client_id"]));
        Assert.Equal(("registration-code", "returning-code"), (exchanges[0]["code"], exchanges[1]["code"]));
        Assert.NotEqual(exchanges[0]["code_verifier"], exchanges[1]["code_verifier"]);
        var saved = ChatGptCredentials.Load(CredentialsPath)!;
        Assert.Equal(("access-2", "oaiapp_1", true), (saved.AccessToken, saved.ClientId, saved.PlanEnabled));
        var status = await UntilStatusAsync(provider, s => s.Ready);
        Assert.Equal(("player@example.com", true, false), (status.Account, status.Ready, status.NeedsLogin));
        Assert.Contains(published, s => s.Ready);
        _ = await UntilListedAsync(provider);
        Assert.Equal("gpt-a", provider.Status.Model);
    }

    private static async Task<ProviderStatus> UntilStatusAsync(ChatGptProvider provider, Func<ProviderStatus, bool> settled)
    {
        var deadline = DateTime.UtcNow + Timeout;
        while (DateTime.UtcNow < deadline && !settled(provider.Status)) await Task.Delay(10);
        return provider.Status;
    }

    private static async Task<bool> UntilListedAsync(ChatGptProvider provider)
    {
        var deadline = DateTime.UtcNow + Timeout;
        while (DateTime.UtcNow < deadline && provider.Status.TierModels?.Any(t => t.Model == "gpt-a") != true) await Task.Delay(10);
        return provider.Status.TierModels?.Any(t => t.Model == "gpt-a") == true;
    }

    [Fact]
    public async Task A_second_refusal_fails_the_sign_in_and_keeps_the_registration()
    {
        var exchanges = new List<Dictionary<string, string>>();
        var fake = TwoLegOpenAi(() => "", exchanges, refuseSecond: true);
        var provider = Make(fake, null);
        await provider.StartAsync(CancellationToken.None);
        var started = await provider.LoginStartAsync(CancellationToken.None);
        Assert.Equal(HttpStatusCode.OK, await DriveCallbackAsync(provider, started.LoginId, new Dictionary<string, string>(StringComparer.Ordinal) { ["code"] = "registration-code", ["client_id"] = "oaiapp_1" }));
        _ = await UntilAsync(provider, started.LoginId, s => s.Leg == 2);
        Assert.Equal(HttpStatusCode.OK, await DriveCallbackAsync(provider, started.LoginId, new Dictionary<string, string>(StringComparer.Ordinal) { ["code"] = "returning-code" }));
        var failed = await UntilAsync(provider, started.LoginId, s => s.State != ChatGptLoginState.Pending);
        Assert.Equal(ChatGptLoginState.Failed, failed.State);
        Assert.Contains("invalid_grant", failed.Error, StringComparison.Ordinal);
        Assert.Equal("", failed.ErrorCode);
        Assert.Equal(2, exchanges.Count);
        Assert.Equal("oaiapp_1", File.ReadAllText(Path.Combine(Providers, ChatGptAuth.RegistrationFile)).Trim());
        // the manual path: the next click reauthorizes the retained registration
        var next = await provider.LoginStartAsync(CancellationToken.None);
        Assert.NotEqual(started.LoginId, next.LoginId);
        Assert.Contains("client_id=oaiapp_1", next.BrowserLink, StringComparison.Ordinal);
        Assert.DoesNotContain("agent_name_hint", next.BrowserLink, StringComparison.Ordinal);
        await provider.LoginCancelAsync(next.LoginId);
    }

    [Fact]
    public async Task A_returning_leg_the_account_cannot_finish_means_the_plan_is_needed()
    {
        var fake = TwoLegOpenAi(() => "", []);
        var provider = Make(fake, null);
        await provider.StartAsync(CancellationToken.None);
        var started = await provider.LoginStartAsync(CancellationToken.None);
        Assert.Equal(HttpStatusCode.OK, await DriveCallbackAsync(provider, started.LoginId, new Dictionary<string, string>(StringComparer.Ordinal) { ["code"] = "registration-code", ["client_id"] = "oaiapp_1" }));
        _ = await UntilAsync(provider, started.LoginId, s => s.Leg == 2);
        // the upgrade page instead of the selector: the browser comes back declined
        Assert.Equal(HttpStatusCode.OK, await DriveCallbackAsync(provider, started.LoginId, new Dictionary<string, string>(StringComparer.Ordinal) { ["error"] = "access_denied" }));
        var failed = await UntilAsync(provider, started.LoginId, s => s.State != ChatGptLoginState.Pending);
        Assert.Equal((ChatGptLoginState.Failed, ProviderErrorCodes.PlanRequired), (failed.State, failed.ErrorCode));
        Assert.Contains("Go, Plus or Pro is needed", failed.Error, StringComparison.Ordinal);
        Assert.Contains("access_denied", failed.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_denied_first_leg_fails_plainly_and_a_cancelled_one_says_so()
    {
        var provider = Make(new FakeOpenAi(), null);
        await provider.StartAsync(CancellationToken.None);
        var started = await provider.LoginStartAsync(CancellationToken.None);
        Assert.Equal(HttpStatusCode.OK, await DriveCallbackAsync(provider, started.LoginId, new Dictionary<string, string>(StringComparer.Ordinal) { ["error"] = "access_denied" }));
        var failed = await UntilAsync(provider, started.LoginId, s => s.State != ChatGptLoginState.Pending);
        Assert.Equal((ChatGptLoginState.Failed, "", 1), (failed.State, failed.ErrorCode, failed.Leg));
        Assert.Contains("access_denied", failed.Error, StringComparison.Ordinal);
        Assert.Contains("sign-in failed (leg 1)", provider.Status.LastError, StringComparison.Ordinal);
    }

    // --- the plan route's event stream, as captured on 2026-10-15 with a Plus account ---

    private const string Msg = "msg_03b43dc0114d812b016ad12580e92487d184ddf76b9dc650d1";
    private const string Rs = "rs_068f2dae31c6d30501";

    private static JsonObject PlanUsage() => (JsonObject)JsonNode.Parse("""
        {"attribution":{"items":{"msg_first":{"cache_write_tokens":0,"cached_tokens":0,"input_tokens":23,"output_tokens":0},
        "RS_ID":{"cache_write_tokens":0,"cached_tokens":0,"input_tokens":2,"output_tokens":69},
        "MSG_ID":{"cache_write_tokens":0,"cached_tokens":0,"input_tokens":0,"output_tokens":54}},
        "request_fields":{"text.format":{"input_tokens":37,"output_tokens":0}}},
        "input_tokens":83,"input_tokens_details":{"cache_write_tokens":0,"cached_tokens":0},"output_tokens":123,
        "output_tokens_details":{"reasoning_tokens":69},"total_tokens":206}
        """.Replace("RS_ID", Rs, StringComparison.Ordinal).Replace("MSG_ID", Msg, StringComparison.Ordinal))!;

    private static JsonObject MessageItem(string text) => new()
    {
        ["id"] = Msg,
        ["type"] = "message",
        ["status"] = "completed",
        ["content"] = new JsonArray(new JsonObject { ["type"] = "output_text", ["annotations"] = new JsonArray(), ["text"] = text }),
        ["phase"] = "final_answer",
        ["role"] = "assistant",
    };

    private static JsonObject Event(string type, int? outputIndex = null, Action<JsonObject>? fill = null)
    {
        var @event = new JsonObject { ["type"] = type };
        if (outputIndex is { } index) @event["output_index"] = index;
        fill?.Invoke(@event);
        return @event;
    }

    // The plain request's events: the message item done, then completed repeating it in output.
    private static string PlainStream(string text) => FakeOpenAi.Sse(
        Event("response.created", fill: e => e["response"] = new JsonObject { ["status"] = "in_progress", ["output"] = new JsonArray() }),
        Event("response.in_progress", fill: e => e["response"] = new JsonObject { ["status"] = "in_progress" }),
        Event("response.output_item.added", 0, e => e["item"] = new JsonObject { ["id"] = Msg, ["type"] = "message", ["status"] = "in_progress", ["content"] = new JsonArray() }),
        Event("response.content_part.added", 0, e => e["part"] = new JsonObject { ["type"] = "output_text", ["text"] = "" }),
        Event("response.output_text.delta", 0, e => e["delta"] = text[..2]),
        Event("response.output_text.delta", 0, e => e["delta"] = text[2..]),
        Event("response.output_text.done", 0, e => e["text"] = text),
        Event("response.content_part.done", 0, e => e["part"] = new JsonObject { ["type"] = "output_text", ["text"] = text }),
        Event("response.output_item.done", 0, e => e["item"] = MessageItem(text)),
        Event("response.completed", fill: e => e["response"] = new JsonObject
        {
            ["status"] = "completed",
            ["error"] = null,
            ["output"] = new JsonArray(MessageItem(text)),
            ["usage"] = new JsonObject { ["input_tokens"] = 12, ["output_tokens"] = 3, ["input_tokens_details"] = new JsonObject { ["cached_tokens"] = 0 } },
        }));

    // The json_schema request's events: a reasoning item, the message, and completed with an EMPTY output.
    private static string StructuredStream(string text, bool withItemDone = true)
    {
        var events = new List<JsonObject>
        {
            Event("response.created", fill: e => e["response"] = new JsonObject { ["status"] = "in_progress", ["output"] = new JsonArray() }),
            Event("response.in_progress", fill: e => e["response"] = new JsonObject { ["status"] = "in_progress" }),
            Event("response.output_item.added", 0, e => e["item"] = new JsonObject { ["id"] = Rs, ["type"] = "reasoning", ["status"] = "in_progress", ["summary"] = new JsonArray() }),
            Event("response.output_item.done", 0, e => e["item"] = new JsonObject { ["id"] = Rs, ["type"] = "reasoning", ["status"] = "completed", ["summary"] = new JsonArray() }),
            Event("response.output_item.added", 1, e => e["item"] = new JsonObject { ["id"] = Msg, ["type"] = "message", ["status"] = "in_progress", ["content"] = new JsonArray() }),
            Event("response.content_part.added", 1, e => e["part"] = new JsonObject { ["type"] = "output_text", ["text"] = "" }),
            Event("response.output_text.delta", 1, e => e["delta"] = text[..5]),
            Event("response.output_text.delta", 1, e => e["delta"] = text[5..]),
            Event("response.output_text.done", 1, e => e["text"] = text),
            Event("response.content_part.done", 1, e => e["part"] = new JsonObject { ["type"] = "output_text", ["text"] = text }),
        };
        if (withItemDone) events.Add(Event("response.output_item.done", 1, e => e["item"] = MessageItem(text)));
        events.Add(Event("response.completed", fill: e => e["response"] = new JsonObject
        {
            ["status"] = "completed",
            ["error"] = null,
            ["incomplete_details"] = null,
            ["output"] = new JsonArray(),
            ["usage"] = PlanUsage(),
        }));
        return FakeOpenAi.Sse([.. events]);
    }

    [Fact]
    public async Task The_plain_route_reply_is_read_from_the_stream_and_matches_completed()
    {
        var fake = new FakeOpenAi();
        fake.Replies.Enqueue(PlainStream("""{"answer":"Blue."}"""));
        var provider = Signed(fake);
        await provider.StartAsync(CancellationToken.None);
        var reply = await Ask(provider);
        Assert.Equal("""{"answer":"Blue."}""", reply.Text);
        Assert.Equal(new Usage(12, 3, 0), reply.Usage);
    }

    [Fact]
    public async Task The_structured_route_reply_is_read_past_the_reasoning_item_with_an_empty_completed_output()
    {
        var fake = new FakeOpenAi();
        fake.Replies.Enqueue(StructuredStream("""{"answer":"jade"}"""));
        var provider = Signed(fake);
        await provider.StartAsync(CancellationToken.None);
        var reply = await Ask(provider);
        Assert.Equal("""{"answer":"jade"}""", reply.Text);
        Assert.Equal(new Usage(83, 123, 0, 69), reply.Usage);
        Assert.Equal((1, 83L, 123L), (provider.Status.Requests, provider.Status.TokensIn, provider.Status.TokensOut));
    }

    [Fact]
    public async Task A_message_without_its_item_done_event_is_taken_from_output_text_done()
    {
        var fake = new FakeOpenAi();
        fake.Replies.Enqueue(StructuredStream("""{"answer":"text"}""", withItemDone: false));
        var provider = Signed(fake);
        await provider.StartAsync(CancellationToken.None);
        Assert.Equal("""{"answer":"text"}""", (await Ask(provider)).Text);
    }

    [Fact]
    public async Task A_tool_call_is_read_from_the_stream_and_usage_from_the_attribution_when_the_totals_are_absent()
    {
        var fake = new FakeOpenAi();
        fake.Replies.Enqueue(FakeOpenAi.Error(HttpStatusCode.BadRequest, ChatGptWire.UnsupportedCapabilityCode, "unsupported", "text.format"));
        fake.Replies.Enqueue(FakeOpenAi.Sse(
            Event("response.output_item.added", 0, e => e["item"] = new JsonObject { ["id"] = "fc_1", ["type"] = "function_call", ["name"] = "answer", ["arguments"] = "" }),
            Event("response.function_call_arguments.delta", 0, e => e["delta"] = """{"answer":"""),
            Event("response.function_call_arguments.done", 0, e => e["arguments"] = """{"answer":"tool"}"""),
            Event("response.completed", fill: e => e["response"] = new JsonObject
            {
                ["status"] = "completed",
                ["output"] = new JsonArray(),
                ["usage"] = new JsonObject
                {
                    ["attribution"] = new JsonObject
                    {
                        ["items"] = new JsonObject
                        {
                            ["fc_1"] = new JsonObject { ["input_tokens"] = 40, ["output_tokens"] = 9, ["cached_tokens"] = 5 },
                            [Rs] = new JsonObject { ["input_tokens"] = 1, ["output_tokens"] = 20, ["cached_tokens"] = 0 },
                        },
                    },
                },
            })));
        var provider = Signed(fake);
        await provider.StartAsync(CancellationToken.None);
        var reply = await Ask(provider);
        Assert.Equal("""{"answer":"tool"}""", reply.Text);
        Assert.Equal(new Usage(41, 29, 5), reply.Usage);
    }

    [Fact]
    public void The_streamed_output_keeps_item_order_and_skips_reasoning_when_reading_text()
    {
        var collected = new StreamedOutput();
        collected.Take(Event("response.output_text.done", 2, e => e["text"] = "later"));
        collected.Take(Event("response.output_item.done", 0, e => e["item"] = new JsonObject { ["type"] = "reasoning" }));
        collected.Take(Event("response.function_call_arguments.done", 1, e => e["arguments"] = "{}"));
        collected.Take(Event("response.output_text.delta", 2, e => e["delta"] = "x"));
        collected.Take(Event("response.output_item.done", fill: e => e["item"] = new JsonObject { ["type"] = "message" }));
        var items = collected.Items();
        Assert.Equal(["reasoning", "function_call", "message"], items.Select(i => i["type"]!.GetValue<string>()));
        Assert.Equal("{}", ChatGptWire.OutputText(items));
        Assert.Equal("hello", ChatGptWire.OutputText([new JsonObject { ["type"] = "reasoning" }, MessageItem("hello")]));
        Assert.Equal(ProviderErrorCodes.Empty, Assert.Throws<ProviderException>(() => ChatGptWire.OutputText([new JsonObject { ["type"] = "reasoning" }])).Code);
    }

    [Fact]
    public async Task Stream_events_are_read_with_multi_line_data_and_a_stream_without_completed_is_incomplete()
    {
        using var reader = new StringReader("event: a\ndata: {\"type\":\ndata: \"a\"}\n\nnot data\ndata: {\"type\":\"b\"}\n\ndata: broken\n\ndata: {\"type\":\"c\"}");
        var events = new List<string>();
        await foreach (var @event in ChatGptWire.EventsAsync(reader)) events.Add(@event["type"]!.GetValue<string>());
        Assert.Equal(["a", "b", "c"], events);

        var fake = new FakeOpenAi();
        fake.Replies.Enqueue(FakeOpenAi.Sse(Event("response.created")));
        fake.Replies.Enqueue(FakeOpenAi.Sse(Event("response.incomplete", fill: e => e["response"] = new JsonObject { ["incomplete_details"] = new JsonObject { ["reason"] = "max_output_tokens" } })));
        fake.Replies.Enqueue(FakeOpenAi.Sse(Event("error", fill: e =>
        {
            e["code"] = "server_error";
            e["message"] = "boom";
        })));
        var provider = Signed(fake);
        await provider.StartAsync(CancellationToken.None);
        Assert.Equal("incomplete", (await Assert.ThrowsAsync<ProviderException>(() => Ask(provider))).Code);
        var incomplete = await Assert.ThrowsAsync<ProviderException>(() => Ask(provider));
        Assert.Equal("incomplete", incomplete.Code);
        Assert.Contains("max_output_tokens", incomplete.Message, StringComparison.Ordinal);
        var streamError = await Assert.ThrowsAsync<ProviderException>(() => Ask(provider));
        Assert.Equal(("server_error", 0), (streamError.Code, streamError.HttpStatus));
    }

    [Fact]
    public async Task A_network_failure_is_unavailable_and_a_timeout_is_reported_as_one()
    {
        var fake = new FakeOpenAi();
        fake.Replies.Enqueue(new Func<HttpRequestMessage, HttpResponseMessage>(_ => throw new HttpRequestException("connection refused")));
        var provider = Signed(fake);
        await provider.StartAsync(CancellationToken.None);
        var error = await Assert.ThrowsAsync<ProviderException>(() => Ask(provider));
        Assert.Equal("network", error.Code);
        Assert.Equal(ProviderLimit.Unavailable, provider.Status.Limit);
        Assert.Contains("connection refused", provider.Status.LimitDetail, StringComparison.Ordinal);
    }

    private static StructuredRequest JobRequest(string name) => Request(name, instructions: "");

    [Fact]
    public async Task Each_job_goes_to_its_tier_s_model()
    {
        var fake = new FakeOpenAi { ModelsJson = FakeOpenAi.TieredModelsJson };
        for (var i = 0; i < 3; i++) fake.Replies.Enqueue(FakeOpenAi.Answer("""{"answer":"a"}"""));
        var provider = Signed(fake);
        await provider.StartAsync(CancellationToken.None);
        var status = provider.Status;
        Assert.Equal("gpt-6.1-sol", status.Model);
        Assert.Equal([new TierModel(Tier.Fast, "gpt-6-luna", "GPT-6 Luna"), new TierModel(Tier.Balanced, "gpt-6.1-sol", "GPT-6.1 Sol"), new TierModel(Tier.Strong, "gpt-6-astra", "GPT-6 Astra")], status.TierModels);
        foreach (var name in new[] { "converse", "describe_art", "write_origin" }) _ = await Ask(provider, JobRequest(name));
        Assert.Equal(["gpt-6-luna", "gpt-6.1-sol", "gpt-6-astra"], fake.Bodies.Select(b => b["model"]!.GetValue<string>()));
        Assert.Equal("gpt-6-astra", provider.LastModel);
    }

    [Fact]
    public async Task A_pinned_model_answers_every_job()
    {
        var fake = new FakeOpenAi { ModelsJson = FakeOpenAi.TieredModelsJson };
        fake.Replies.Enqueue(FakeOpenAi.Answer("""{"answer":"a"}"""));
        var provider = Make(fake, FakeOpenAiAuth.Credentials(), pinned: "gpt-6.1-sol");
        await provider.StartAsync(CancellationToken.None);
        _ = await Ask(provider, JobRequest("converse"));
        Assert.Equal("gpt-6.1-sol", fake.Bodies[0]["model"]!.GetValue<string>());
        Assert.All(provider.Status.TierModels!, t => Assert.Equal("gpt-6.1-sol", t.Model));
    }

    [Fact]
    public async Task A_failed_listing_leaves_the_known_models_answering_and_is_tried_again()
    {
        var fake = new FakeOpenAi { ModelsJson = FakeOpenAi.TieredModelsJson, ListingFailures = 2 };
        fake.Replies.Enqueue(FakeOpenAi.Answer("""{"answer":"a"}"""));
        var waits = new Waits();
        var provider = Signed(fake, waits);
        await provider.StartAsync(CancellationToken.None);
        var status = provider.Status;
        Assert.True(status.Ready);
        Assert.Equal("gpt-6.1-sol", status.Model);
        Assert.Equal([(Tier.Fast, "gpt-6-luna"), (Tier.Balanced, "gpt-6.1-sol"), (Tier.Strong, "gpt-6-astra")], status.TierModels!.Select(t => (t.Tier, t.Model)));
        Assert.Contains("could not list models: ", status.LastError, StringComparison.Ordinal);
        // the job does not wait for the listing
        _ = await Ask(provider, JobRequest("converse"));
        Assert.Equal("gpt-6-luna", fake.Bodies[0]["model"]!.GetValue<string>());
        await provider.Listing!.WaitAsync(Timeout);
        Assert.Equal(3, fake.Listings);
        Assert.Equal([ChatGptProvider.ListBackoff, 2 * ChatGptProvider.ListBackoff], waits.Seconds);
        Assert.Equal("GPT-6 Luna", provider.Status.TierModels![0].Name);
    }

    [Fact]
    public async Task A_listing_that_keeps_failing_is_tried_again_before_a_later_job()
    {
        var fake = new FakeOpenAi { ModelsJson = FakeOpenAi.TieredModelsJson, ListingFailures = 99 };
        fake.Replies.Enqueue(FakeOpenAi.Answer("""{"answer":"a"}"""));
        fake.Replies.Enqueue(FakeOpenAi.Answer("""{"answer":"b"}"""));
        var provider = Signed(fake);
        await provider.StartAsync(CancellationToken.None);
        await provider.Listing!.WaitAsync(Timeout);
        Assert.Equal(ChatGptProvider.ListAttempts, fake.Listings);
        _ = await Ask(provider, JobRequest("describe_art"));
        Assert.True(provider.Listing.IsCompleted);
        Assert.Equal(ChatGptProvider.ListAttempts, fake.Listings); // tried within the last minute
        _now += ChatGptProvider.ListRetry;
        _ = await Ask(provider, JobRequest("describe_art"));
        await provider.Listing!.WaitAsync(Timeout);
        Assert.Equal(2 * ChatGptProvider.ListAttempts, fake.Listings);
        Assert.Equal(["gpt-6.1-sol", "gpt-6.1-sol"], fake.Bodies.Select(b => b["model"]!.GetValue<string>()));
    }

    [Fact]
    public async Task A_model_the_route_does_not_know_steps_its_tier_down()
    {
        var fake = new FakeOpenAi { ModelsJson = FakeOpenAi.TieredModelsJson, ListingFailures = 99 };
        fake.Replies.Enqueue(new Func<HttpRequestMessage, HttpResponseMessage>(request =>
        {
            var model = JsonNode.Parse(request.Content!.ReadAsStringAsync().GetAwaiter().GetResult())!["model"]!.GetValue<string>();
            return FakeOpenAi.Error(HttpStatusCode.BadRequest, "model_not_found", $"The model '{model}' does not exist or you do not have access to it.");
        }));
        fake.Replies.Enqueue(FakeOpenAi.Answer("""{"answer":"a"}"""));
        fake.Replies.Enqueue(FakeOpenAi.Answer("""{"answer":"b"}"""));
        var provider = Signed(fake);
        await provider.StartAsync(CancellationToken.None);
        _ = await Ask(provider, JobRequest("write_origin"));
        _ = await Ask(provider, JobRequest("write_origin"));
        Assert.Equal(["gpt-6-astra", "gpt-6.1-sol", "gpt-6.1-sol"], fake.Bodies.Select(b => b["model"]!.GetValue<string>()));
        Assert.Equal("gpt-6.1-sol", provider.Status.TierModels!.Single(t => t.Tier == Tier.Strong).Model);
    }

    [Fact]
    public async Task A_listing_that_hides_every_model_leaves_the_known_table_and_a_refused_known_model_gives_no_model()
    {
        var fake = new FakeOpenAi { ModelsJson = """{"models":[{"slug":"gpt-x","visibility":"hidden"}]}""" };
        var provider = Signed(fake);
        await provider.StartAsync(CancellationToken.None);
        Assert.Equal(ChatGptTiers.Known.Select(k => k.Slug).OrderBy(s => s, StringComparer.Ordinal), provider.Status.TierModels!.Select(t => t.Model).Distinct(StringComparer.Ordinal).OrderBy(s => s, StringComparer.Ordinal));
        foreach (var (slug, _) in ChatGptTiers.Known)
            fake.Replies.Enqueue(FakeOpenAi.Error(HttpStatusCode.NotFound, "model_not_found", $"The model '{slug}' does not exist."));
        var error = await Assert.ThrowsAsync<ProviderException>(() => Ask(provider, JobRequest("write_origin")));
        Assert.Equal(ProviderErrorCodes.NoModel, (await Assert.ThrowsAsync<ProviderException>(() => Ask(provider, JobRequest("write_origin")))).Code);
        Assert.Equal("model_not_found", error.Code);
        Assert.Equal("", provider.Status.Model);
    }
}
