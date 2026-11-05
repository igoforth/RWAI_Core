using System.Net;
using System.Text.Json.Nodes;
using AICore.Providers;

namespace AICore.Tests;

public class CustomServerProviderTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "rwai-custom-" + Guid.NewGuid().ToString("N"));
    private const string Base = "http://box:8080";
    private const string Fits = """{"text":"Here lies one who never once looked away from the storm."}""";

    private string ConfigPath => Path.Combine(_root, CustomServerConfig.FileName);

    private static StructuredRequest Request() =>
        new("write_epitaph", "Write.", "An epitaph.", FixedShapes.Epitaph, SupportedLanguage.English, Sampling.Factual, 200, TimeSpan.FromSeconds(30));

    private static string Chat(string content) =>
        """{"choices":[{"message":{"role":"assistant","content":""" + System.Text.Json.JsonSerializer.Serialize(content) + """}}],"usage":{"prompt_tokens":12,"completion_tokens":7,"prompt_tokens_details":{"cached_tokens":3}}}""";

    private static FakeHttpHandler Reachable(string models = """{"data":[{"id":"qwen-local","name":"Qwen Local"},{"id":"other"}]}""", bool llamaCpp = false)
    {
        var handler = new FakeHttpHandler().Json(new Uri(Base + "/v1/models"), models);
        return llamaCpp ? handler.Json(new Uri(Base + "/props"), """{"default_generation_settings":{}}""") : handler.Status(new Uri(Base + "/props"), HttpStatusCode.NotFound);
    }

    [Theory]
    [InlineData("box:8080", "http://box:8080")]
    [InlineData("http://box:8080/", "http://box:8080")]
    [InlineData("http://box:8080/v1", "http://box:8080")]
    [InlineData("https://box/v1/chat/completions", "https://box")]
    [InlineData("  http://box:8080/api/v1/  ", "http://box:8080/api")]
    public void Addresses_are_normalised_to_the_base_url(string typed, string expected)
    {
        Assert.Equal(expected, CustomServerConfig.NormalizeAddress(typed));
    }

    [Theory]
    [InlineData("")]
    [InlineData("ftp://box")]
    [InlineData("http://")]
    public void An_address_that_cannot_be_used_is_refused(string typed)
    {
        var error = Assert.Throws<ProviderException>(() => CustomServerConfig.NormalizeAddress(typed));
        Assert.Equal(ProviderErrorCodes.BadRequest, error.Code);
    }

    [Fact]
    public void The_record_round_trips_with_the_server_s_json_shape_and_owner_only_permissions()
    {
        var config = new CustomServerConfig("http://box:8080", "k3y", "qwen-local", "tool", true);
        config.Save(ConfigPath);

        var json = JsonNode.Parse(File.ReadAllText(ConfigPath))!;
        Assert.Equal(["url", "key", "model", "shape", "grammar"], ((JsonObject)json).Select(p => p.Key));
        Assert.Equal("http://box:8080", json["url"]!.GetValue<string>());
        Assert.Equal(config, CustomServerConfig.Load(ConfigPath));
        if (!OperatingSystem.IsWindows()) Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(ConfigPath));

        Assert.Equal(new ProviderConfigResult("http://box:8080", "qwen-local", true, "tool", true), config.Public);
        Assert.Equal(new CustomServerConfig(), CustomServerConfig.Load(Path.Combine(_root, "missing.json")));
        File.WriteAllText(ConfigPath, """{"url":"http://a","shape":"odd","grammar":"yes"}""");
        Assert.Equal(new CustomServerConfig("http://a"), CustomServerConfig.Load(ConfigPath));
    }

    [Fact]
    public async Task Configure_saves_the_fields_checks_the_endpoint_and_takes_the_first_listed_model()
    {
        var handler = Reachable();
        using var http = handler.CreateClient();
        var provider = new CustomServerProvider(_root, http);
        var published = new List<ProviderStatus>();
        provider.StatusChanged = published.Add;
        Assert.True(provider.Status.NeedsLogin);

        var status = await provider.ConfigureAsync("box:8080/v1", "k3y", "", CancellationToken.None);

        Assert.True(status.Ready);
        Assert.Equal(("http://box:8080", "qwen-local"), (status.Account, status.Model));
        Assert.False(status.NeedsLogin);
        Assert.Equal(["qwen-local", "other"], provider.Models.Select(m => m.Slug));
        Assert.Equal("Qwen Local", provider.Models[0].DisplayName);
        Assert.Equal(new ProviderConfigResult("http://box:8080", "qwen-local", true, null, false), provider.Record);
        Assert.Equal("Bearer k3y", handler.Requests[0].Headers.Authorization!.ToString());
        Assert.Equal(["http://box:8080/v1/models", "http://box:8080/props"], handler.Requests.Select(r => r.RequestUri!.AbsoluteUri));
        Assert.Contains(published, s => s.Ready);
        Assert.False(provider.ConstrainsReplies);
    }

    [Fact]
    public async Task A_llama_cpp_server_is_found_through_props_and_its_grammar_trusted()
    {
        var handler = Reachable(llamaCpp: true).Route(new Uri(Base + "/v1/chat/completions"), request =>
        {
            var body = JsonNode.Parse(request.Content!.ReadAsStringAsync().Result)!;
            Assert.StartsWith("root ::= ", body["grammar"]!.GetValue<string>(), StringComparison.Ordinal);
            Assert.Equal(20, body["top_k"]!.GetValue<int>());
            Assert.Equal(0.7, body["temperature"]!.GetValue<double>());
            Assert.Equal("Write.", body["messages"]![0]!["content"]!.GetValue<string>());
            Assert.Equal("system", body["messages"]![0]!["role"]!.GetValue<string>());
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Chat("""{"text":"x"}""")) };
        });
        using var http = handler.CreateClient();
        var provider = new CustomServerProvider(_root, http);

        _ = await provider.ConfigureAsync(Base, null, "qwen-local", CancellationToken.None);
        Assert.True(provider.Record.Grammar);
        Assert.True(provider.ConstrainsReplies);

        var reply = await provider.CompleteAsync(Request(), "An epitaph.", CancellationToken.None);
        Assert.Equal("""{"text":"x"}""", reply.Text);
        Assert.Equal((12L, 7L, 3L), (reply.Usage.InputTokens, reply.Usage.OutputTokens, reply.Usage.CachedTokens));
        Assert.Equal("qwen-local", reply.Model);
        Assert.Equal(1, provider.Status.Requests);
        Assert.Equal((12L, 7L), (provider.Status.TokensIn, provider.Status.TokensOut));
    }

    [Fact]
    public async Task The_shape_ladder_moves_on_at_400_and_422_and_remembers_what_was_accepted()
    {
        var shapes = new List<string>();
        var bodies = new List<JsonObject>();
        var handler = Reachable().Route(new Uri(Base + "/v1/chat/completions"), request =>
        {
            var body = (JsonObject)JsonNode.Parse(request.Content!.ReadAsStringAsync().Result)!;
            bodies.Add(body);
            var shape = body.ContainsKey("response_format") ? "json_schema" : body.ContainsKey("tools") ? "tool" : "json";
            shapes.Add(shape);
            return shape == "json"
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Chat(Fits)) }
                : new HttpResponseMessage(shape == "json_schema" ? HttpStatusCode.BadRequest : HttpStatusCode.UnprocessableEntity) { Content = new StringContent("""{"error":{"message":"unknown field"}}""") };
        });
        using var http = handler.CreateClient();
        var provider = new CustomServerProvider(_root, http, schema => "ONLY JSON " + schema);
        _ = await provider.ConfigureAsync(Base, null, "llama-x", CancellationToken.None);

        var reply = await provider.CompleteAsync(Request(), "An epitaph.", CancellationToken.None);

        Assert.Equal(Fits, reply.Text);
        Assert.Equal(["json_schema", "tool", "json"], shapes);
        Assert.Equal("json", provider.Record.Shape);
        Assert.Equal("json", CustomServerConfig.Load(ConfigPath).Shape);

        // the next request goes straight to the remembered shape, and the json one spells the schema into the system text
        shapes.Clear();
        _ = await provider.CompleteAsync(Request(), "An epitaph.", CancellationToken.None);
        Assert.Equal(["json"], shapes);
        var body = bodies[^1];
        Assert.StartsWith("Write.\n\nONLY JSON {\"type\":\"object\"", body["messages"]![0]!["content"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.DoesNotContain("$schema", body["messages"]![0]!["content"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.False(body.ContainsKey("temperature"));
    }

    [Fact]
    public async Task The_json_schema_and_tool_shapes_carry_the_closed_schema()
    {
        var bodies = new List<JsonObject>();
        var handler = Reachable().Route(new Uri(Base + "/v1/chat/completions"), request =>
        {
            var body = (JsonObject)JsonNode.Parse(request.Content!.ReadAsStringAsync().Result)!;
            bodies.Add(body);
            return bodies.Count == 1
                ? new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = new StringContent("no") }
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"choices":[{"message":{"tool_calls":[{"function":{"name":"write_epitaph","arguments":"{\"text\":\"from a tool\"}"}}]}}]}""") };
        });
        using var http = handler.CreateClient();
        var provider = new CustomServerProvider(_root, http);
        _ = await provider.ConfigureAsync(Base, null, "m", CancellationToken.None);

        var reply = await provider.CompleteAsync(Request(), "An epitaph.", CancellationToken.None);

        Assert.Equal("""{"text":"from a tool"}""", reply.Text);
        var format = bodies[0]["response_format"]!;
        Assert.Equal("json_schema", format["type"]!.GetValue<string>());
        Assert.Equal("write_epitaph", format["json_schema"]!["name"]!.GetValue<string>());
        Assert.True(format["json_schema"]!["strict"]!.GetValue<bool>());
        Assert.False(((JsonObject)format["json_schema"]!["schema"]!).ContainsKey("$schema"));
        Assert.Equal("write_epitaph", bodies[1]["tool_choice"]!["function"]!["name"]!.GetValue<string>());
        Assert.Equal("tool", provider.Record.Shape);
        Assert.Equal(200, bodies[0]["max_tokens"]!.GetValue<int>());
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, ProviderErrorCodes.KeyRefused, ProviderLimit.Ok)]
    [InlineData(HttpStatusCode.Forbidden, ProviderErrorCodes.KeyRefused, ProviderLimit.Ok)]
    [InlineData(HttpStatusCode.NotFound, ProviderErrorCodes.NotFound, ProviderLimit.Ok)]
    [InlineData(HttpStatusCode.InternalServerError, ProviderErrorCodes.ServerError, ProviderLimit.Unavailable)]
    [InlineData(HttpStatusCode.TooManyRequests, ProviderErrorCodes.BadRequest, ProviderLimit.Ok)]
    public async Task Each_failing_response_has_its_code(HttpStatusCode status, string code, ProviderLimit limit)
    {
        var handler = Reachable().Route(new Uri(Base + "/v1/chat/completions"), _ => new HttpResponseMessage(status) { Content = new StringContent("""{"error":{"message":"why"}}""") });
        using var http = handler.CreateClient();
        var provider = new CustomServerProvider(_root, http);
        _ = await provider.ConfigureAsync(Base, null, "m", CancellationToken.None);

        var error = await Assert.ThrowsAsync<ProviderException>(() => provider.CompleteAsync(Request(), "x", CancellationToken.None));

        Assert.Equal(code, error.Code);
        Assert.Equal((int)status, error.HttpStatus);
        Assert.Equal(limit, provider.Status.Limit);
        if (status == HttpStatusCode.TooManyRequests) Assert.Contains("why", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Network_failures_bad_json_and_empty_replies_have_their_codes()
    {
        var handler = Reachable().Route(new Uri(Base + "/v1/chat/completions"), _ => throw new HttpRequestException("refused"));
        using var http = handler.CreateClient();
        var provider = new CustomServerProvider(_root, http);
        _ = await provider.ConfigureAsync(Base, null, "m", CancellationToken.None);
        var unreachable = await Assert.ThrowsAsync<ProviderException>(() => provider.CompleteAsync(Request(), "x", CancellationToken.None));
        Assert.Equal(ProviderErrorCodes.Unreachable, unreachable.Code);
        Assert.Equal(ProviderLimit.Unavailable, provider.Status.Limit);

        _ = handler.Route(new Uri(Base + "/v1/chat/completions"), _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<html>") });
        var badReply = await Assert.ThrowsAsync<ProviderException>(() => provider.CompleteAsync(Request(), "x", CancellationToken.None));
        Assert.Equal(ProviderErrorCodes.BadReply, badReply.Code);

        _ = handler.Route(new Uri(Base + "/v1/chat/completions"), _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"choices":[]}""") });
        var empty = await Assert.ThrowsAsync<ProviderException>(() => provider.CompleteAsync(Request(), "x", CancellationToken.None));
        Assert.Equal(ProviderErrorCodes.Empty, empty.Code);
    }

    [Fact]
    public async Task Without_an_address_or_a_model_nothing_is_sent()
    {
        var handler = Reachable(models: """{"data":[]}""");
        using var http = handler.CreateClient();
        var provider = new CustomServerProvider(_root, http);
        var unconfigured = await Assert.ThrowsAsync<ProviderException>(() => provider.CompleteAsync(Request(), "x", CancellationToken.None));
        Assert.Equal(ProviderErrorCodes.Unconfigured, unconfigured.Code);

        var status = await provider.ConfigureAsync(Base, null, "", CancellationToken.None);
        Assert.False(status.Ready);
        Assert.Equal("enter the model's name", status.LastError);
        var noModel = await Assert.ThrowsAsync<ProviderException>(() => provider.CompleteAsync(Request(), "x", CancellationToken.None));
        Assert.Equal(ProviderErrorCodes.NoModel, noModel.Code);
        Assert.DoesNotContain(handler.Requests, r => r.RequestUri!.AbsolutePath.EndsWith("completions", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_check_reports_a_refused_key_and_an_unreachable_server()
    {
        var refused = new FakeHttpHandler().Status(new Uri(Base + "/v1/models"), HttpStatusCode.Unauthorized);
        using var refusedHttp = refused.CreateClient();
        var provider = new CustomServerProvider(_root, refusedHttp);
        var status = await provider.ConfigureAsync(Base, "bad", "m", CancellationToken.None);
        Assert.False(status.Ready);
        Assert.Equal("the key was refused", status.LastError);
        Assert.Equal(ProviderLimit.Ok, status.Limit);

        var down = new FakeHttpHandler().Route(new Uri(Base + "/v1/models"), _ => throw new HttpRequestException("refused"));
        using var downHttp = down.CreateClient();
        var offline = new CustomServerProvider(_root, downHttp);
        status = await offline.ConfigureAsync(Base, null, "m", CancellationToken.None);
        Assert.False(status.Ready);
        Assert.Equal(ProviderLimit.Unavailable, status.Limit);
        Assert.StartsWith("cannot reach http://box:8080", status.LimitDetail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Changing_the_address_forgets_the_probe_and_keeping_the_key_keeps_it()
    {
        new CustomServerConfig(Base, "k3y", "m", "tool", false).Save(ConfigPath);
        var handler = Reachable().Json(new Uri("http://other:1/v1/models"), """{"data":[]}""").Status(new Uri("http://other:1/props"), HttpStatusCode.NotFound);
        using var http = handler.CreateClient();
        var provider = new CustomServerProvider(_root, http);
        await provider.LoadAsync(CancellationToken.None);
        Assert.Equal(new ProviderConfigResult(Base, "m", true, "tool", false), provider.Record);

        _ = await provider.ConfigureAsync(Base, null, "m2", CancellationToken.None);
        Assert.Equal(new ProviderConfigResult(Base, "m2", true, "tool", false), provider.Record);

        _ = await provider.ConfigureAsync("http://other:1", null, "m2", CancellationToken.None);
        Assert.Equal(new ProviderConfigResult("http://other:1", "m2", true, null, false), provider.Record);
        Assert.Equal("Bearer k3y", handler.Requests[^1].Headers.Authorization!.ToString());

        _ = await provider.ConfigureAsync("http://other:1", "", "m2", CancellationToken.None);
        Assert.False(provider.Record.HasKey);
        Assert.Null(handler.Requests[^1].Headers.Authorization);
    }

    [Fact]
    public async Task Start_checks_a_saved_address_and_the_host_follows_readiness()
    {
        new CustomServerConfig(Base, "", "qwen-local").Save(ConfigPath);
        using var http = Reachable().CreateClient();
        var provider = new CustomServerProvider(_root, http);
        var host = new ProviderHost(provider, provider.StartAsync);
        var readiness = new List<bool>();
        using var stop = new CancellationTokenSource();

        var run = host.RunAsync(ModelSize.MINI, readiness.Add, stop.Token);
        Assert.True(SpinWait.SpinUntil(() => readiness.Contains(true), 5000));
        Assert.True(provider.Status.Ready);
        await stop.CancelAsync();

        Assert.Equal(HostExit.Stopped, await run.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.False(readiness[^1]);
        Assert.Null(provider.StatusChanged);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
        GC.SuppressFinalize(this);
    }
}
