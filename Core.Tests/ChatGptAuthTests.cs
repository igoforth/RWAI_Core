using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Web;
using AICore.Providers;

namespace AICore.Tests;

// A small RSA key for the signature tests: a JWK as OpenAI publishes one, and signed compact JWTs.
internal sealed class RsaTestKey : IDisposable
{
    private readonly RSA rsa = RSA.Create(2048);

    public string Kid { get; } = "test-key";

    public JsonObject Jwk()
    {
        var parameters = rsa.ExportParameters(false);
        return new JsonObject
        {
            ["kty"] = "RSA",
            ["kid"] = Kid,
            ["alg"] = "RS256",
            ["use"] = "sig",
            ["n"] = ChatGptAuth.Base64Web(parameters.Modulus!),
            ["e"] = ChatGptAuth.Base64Web(parameters.Exponent!),
        };
    }

    public JsonObject Jwks() => new() { ["keys"] = new JsonArray(Jwk()) };

    public string Jwt(JsonObject claims, string alg = "RS256", string? kid = null)
    {
        var header = ChatGptAuth.Base64Web(Encoding.UTF8.GetBytes(new JsonObject { ["alg"] = alg, ["kid"] = kid ?? Kid, ["typ"] = "JWT" }.ToJsonString()));
        var payload = ChatGptAuth.Base64Web(Encoding.UTF8.GetBytes(claims.ToJsonString()));
        var signature = rsa.SignData(Encoding.ASCII.GetBytes(header + "." + payload), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        return header + "." + payload + "." + ChatGptAuth.Base64Web(signature);
    }

    public void Dispose() => rsa.Dispose();
}

// The fake OpenAI for the auth tests: the token endpoint answers with a signed ID token, the JWKS with the key.
internal static class FakeOpenAiAuth
{
    public static FakeHttpHandler TokenEndpoint(RsaTestKey key, Func<string> nonceOf, List<Dictionary<string, string>> seen, string clientId = "oaiapp_1", string? scope = null)
    {
        scope ??= string.Join(' ', ChatGptAuth.Scopes);
        var handler = new FakeHttpHandler();
        handler.Json(new Uri(ChatGptAuth.JwksUrl), key.Jwks().ToJsonString());
        handler.Route(new Uri(ChatGptAuth.TokenUrl), request =>
        {
            var form = Form(request);
            seen.Add(form);
            if (form.GetValueOrDefault("grant_type") == "refresh_token")
            {
                if (form.GetValueOrDefault("refresh_token") == "stale")
                    return JsonResponse(HttpStatusCode.BadRequest, """{"error":"refresh_token_expired","error_description":"gone"}""");
                return JsonResponse(HttpStatusCode.OK, """{"access_token":"access-2","refresh_token":"refresh-2","expires_in":3600,"token_type":"Bearer"}""");
            }
            var body = new JsonObject
            {
                ["access_token"] = "access-1",
                ["refresh_token"] = "refresh-1",
                ["id_token"] = key.Jwt(Claims(clientId, nonceOf())),
                ["token_type"] = "Bearer",
                ["expires_in"] = 3600,
                ["scope"] = scope,
            };
            return JsonResponse(HttpStatusCode.OK, body.ToJsonString());
        });
        handler.Route(new Uri(ChatGptAuth.RevokeUrl), request =>
        {
            seen.Add(new Dictionary<string, string>(StringComparer.Ordinal) { ["revoke"] = Form(request)["token"] });
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        return handler;
    }

    public static Dictionary<string, string> Form(HttpRequestMessage request)
    {
        var text = request.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
        var values = HttpUtility.ParseQueryString(text);
        return values.AllKeys.Where(k => k is not null).ToDictionary(k => k!, k => values[k]!, StringComparer.Ordinal);
    }

    public static HttpResponseMessage JsonResponse(HttpStatusCode status, string json) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    public static JsonObject Claims(string clientId = "oaiapp_1", string nonce = "n", Action<JsonObject>? change = null)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var claims = new JsonObject
        {
            ["iss"] = ChatGptAuth.Issuer,
            ["aud"] = clientId,
            ["sub"] = "user-123",
            ["email"] = "player@example.com",
            ["nonce"] = nonce,
            ["exp"] = now + 600,
            ["iat"] = now,
        };
        change?.Invoke(claims);
        return claims;
    }

    public static ChatGptCredentials Credentials(string clientId = "oaiapp_1", string refreshToken = "refresh", string? savedAt = null, IReadOnlyList<string>? scopes = null, string subject = "user-123", string accessToken = "access") =>
        new("player@example.com", ChatGptAuth.Issuer, subject, clientId, "urn:uuid:host", "id.tok.en", accessToken, refreshToken, "Bearer", 3600, scopes ?? ChatGptAuth.Scopes, savedAt ?? ChatGptAuth.Timestamp(DateTimeOffset.UtcNow));

    public static Dictionary<string, string> Query(string link) =>
        HttpUtility.ParseQueryString(new Uri(link).Query).Cast<string>().ToDictionary(k => k, k => HttpUtility.ParseQueryString(new Uri(link).Query)[k]!, StringComparer.Ordinal);
}

public class ChatGptAuthTests : IDisposable
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);
    private static readonly RsaTestKey Key = new();
    private readonly string _root = Path.Combine(Path.GetTempPath(), "rwai-chatgpt-auth-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
        GC.SuppressFinalize(this);
    }

    [Fact]
    public void A_signed_id_token_verifies_and_every_tampered_field_is_refused()
    {
        var jwks = Key.Jwks();
        var verified = ChatGptAuth.VerifyIdToken(Key.Jwt(FakeOpenAiAuth.Claims()), jwks, "oaiapp_1", "n");
        Assert.Equal(("user-123", "player@example.com"), (verified["sub"]!.GetValue<string>(), verified["email"]!.GetValue<string>()));
        Assert.Equal("user-123", ChatGptAuth.VerifyIdToken(Key.Jwt(FakeOpenAiAuth.Claims(change: c => c["aud"] = new JsonArray("other", "oaiapp_1"))), jwks, "oaiapp_1", "n")["sub"]!.GetValue<string>());

        var cases = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["invalid_audience"] = Key.Jwt(FakeOpenAiAuth.Claims(clientId: "oaiapp_2")),
            ["nonce_mismatch"] = Key.Jwt(FakeOpenAiAuth.Claims(nonce: "other")),
            ["expired_id_token"] = Key.Jwt(FakeOpenAiAuth.Claims(change: c => c["exp"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 1)),
            ["invalid_issuer"] = Key.Jwt(FakeOpenAiAuth.Claims(change: c => c["iss"] = "https://evil.example")),
            ["invalid_id_token"] = Key.Jwt(FakeOpenAiAuth.Claims(), alg: "HS256"),
            ["unknown_key"] = Key.Jwt(FakeOpenAiAuth.Claims(), kid: "other-key"),
        };
        foreach (var (code, token) in cases)
            Assert.Equal(code, Assert.Throws<ChatGptAuthException>(() => ChatGptAuth.VerifyIdToken(token, jwks, "oaiapp_1", "n")).Code);

        var parts = Key.Jwt(FakeOpenAiAuth.Claims()).Split('.');
        var forged = string.Join('.', parts[0], ChatGptAuth.Base64Web(Encoding.UTF8.GetBytes(FakeOpenAiAuth.Claims(change: c => c["sub"] = "user-999").ToJsonString())), parts[2]);
        Assert.Equal("invalid_signature", Assert.Throws<ChatGptAuthException>(() => ChatGptAuth.VerifyIdToken(forged, jwks, "oaiapp_1", "n")).Code);
        Assert.Throws<ChatGptAuthException>(() => ChatGptAuth.VerifyIdToken("not.a.jwt.at.all", jwks, "oaiapp_1", "n"));
    }

    [Fact]
    public void Pkce_and_the_authorize_link_follow_the_flow()
    {
        var (verifier, challenge) = ChatGptAuth.PkcePair();
        Assert.Equal(ChatGptAuth.Base64Web(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))), challenge);
        Assert.Equal(64, verifier.Length);

        var first = AuthAttempt.New("http://127.0.0.1:4321/auth/callback", "urn:uuid:host", null);
        var query = FakeOpenAiAuth.Query(first.AuthorizeLink());
        Assert.StartsWith(ChatGptAuth.AuthorizeUrl + "?", first.AuthorizeLink(), StringComparison.Ordinal);
        Assert.Equal(("dynamic_agent_client", "RimWorldAI"), (query["client_id"], query["agent_name_hint"]));
        Assert.Equal(("urn:uuid:host", "S256"), (query["ext_agent_host_id"], query["code_challenge_method"]));
        Assert.Equal("http://127.0.0.1:4321/auth/callback", query["redirect_uri"]);
        Assert.Equal(("https://api.openai.com/v1", "code"), (query["resource"], query["response_type"]));
        Assert.Equal(new HashSet<string>(ChatGptAuth.Scopes, StringComparer.Ordinal), new HashSet<string>(query["scope"].Split(' '), StringComparer.Ordinal));
        Assert.Equal((first.State, first.Nonce, first.Challenge), (query["state"], query["nonce"], query["code_challenge"]));
        Assert.False(query.ContainsKey("id_token_hint") || query.ContainsKey("login_hint"));

        var again = AuthAttempt.New("http://127.0.0.1:5000/auth/callback", "urn:uuid:host", FakeOpenAiAuth.Credentials());
        query = FakeOpenAiAuth.Query(again.AuthorizeLink());
        Assert.Equal("oaiapp_1", query["client_id"]);
        Assert.False(query.ContainsKey("agent_name_hint"));
        Assert.Equal(("id.tok.en", "player@example.com"), (query["id_token_hint"], query["login_hint"]));
        Assert.True(first.State != again.State && first.Nonce != again.Nonce && first.Verifier != again.Verifier);
    }

    [Fact]
    public void The_callback_check_pins_state_registration_and_client_id()
    {
        var registering = AuthAttempt.New("http://127.0.0.1:1/auth/callback", "urn:uuid:host", null);
        Assert.Equal("oaiapp_9", ChatGptAuth.CheckCallback(new AuthCallback(Code: "c", State: registering.State, ClientId: "oaiapp_9"), registering));
        var refused = new (AuthCallback Callback, string Code)[]
        {
            (new AuthCallback(Code: "c", State: "other", ClientId: "oaiapp_9"), "state_mismatch"),
            (new AuthCallback(State: registering.State, Error: "access_denied"), "access_denied"),
            (new AuthCallback(Code: "c", State: registering.State), "incomplete_registration"),
            (new AuthCallback(Code: "c", State: registering.State, ClientId: "dynamic_agent_client"), "incomplete_registration"),
            (new AuthCallback(State: registering.State), "missing_code"),
        };
        foreach (var (callback, code) in refused)
            Assert.Equal(code, Assert.Throws<ChatGptAuthException>(() => ChatGptAuth.CheckCallback(callback, registering)).Code);

        var returning = AuthAttempt.New("http://127.0.0.1:1/auth/callback", "urn:uuid:host", FakeOpenAiAuth.Credentials());
        Assert.Equal("oaiapp_1", ChatGptAuth.CheckCallback(new AuthCallback(Code: "c", State: returning.State), returning));
        Assert.Equal("oaiapp_1", ChatGptAuth.CheckCallback(new AuthCallback(Code: "c", State: returning.State, ClientId: "oaiapp_1"), returning));
        Assert.Equal("client_mismatch", Assert.Throws<ChatGptAuthException>(() => ChatGptAuth.CheckCallback(new AuthCallback(Code: "c", State: returning.State, ClientId: "oaiapp_2"), returning)).Code);
        Assert.Equal(new AuthCallback(Code: "abc", State: "s", ClientId: "oaiapp_1"), AuthCallback.Parse("code=abc&state=s&client_id=oaiapp_1&scope=openid+email"));
    }

    [Fact]
    public void Credentials_round_trip_privately_and_report_their_expiry()
    {
        var path = Path.Combine(_root, "providers", ChatGptAuth.CredentialsFile);
        var saved = FakeOpenAiAuth.Credentials();
        saved.Save(path);
        Assert.Equal(saved, ChatGptCredentials.Load(path));
        if (!OperatingSystem.IsWindows()) Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
        Assert.False(File.Exists(path + ".tmp"));
        Assert.True(saved.PlanEnabled && !saved.Expiring());
        Assert.True(saved.Expiring(saved.ExpiresAt - TimeSpan.FromSeconds(30)));
        Assert.False(saved.Expiring(saved.ExpiresAt - TimeSpan.FromSeconds(120)));
        Assert.False(FakeOpenAiAuth.Credentials(scopes: ["openid", "email"]).PlanEnabled);
        Assert.Null(ChatGptCredentials.Load(Path.Combine(_root, "none.json")));
        File.WriteAllText(Path.Combine(_root, "bad.json"), "{not json");
        Assert.Throws<ChatGptAuthException>(() => ChatGptCredentials.Load(Path.Combine(_root, "bad.json")));
        File.WriteAllText(Path.Combine(_root, "short.json"), """{"email": "x"}""");
        Assert.Throws<ChatGptAuthException>(() => ChatGptCredentials.Load(Path.Combine(_root, "short.json")));
    }

    // The record as the Python server wrote it (json.dumps(indent=2) of Credentials.to_json): the same file is read
    // and written back with the same fields in the same order, so a sign-in survives the move in process.
    [Fact]
    public void A_record_the_server_wrote_loads_and_is_written_back_in_its_own_shape()
    {
        const string python = """
            {
              "email": "player@example.com",
              "issuer": "https://auth.openai.com",
              "subject": "user-123",
              "client_id": "oaiapp_1",
              "ext_agent_host_id": "urn:uuid:3f1a7c2e-0f7b-4f3e-9a1d-2c4b5e6f7a8b",
              "id_token": "id.tok.en",
              "access_token": "access-1",
              "refresh_token": "refresh-1",
              "token_type": "Bearer",
              "expires_in": 3600,
              "scopes": [
                "openid",
                "profile",
                "email",
                "offline_access",
                "resource.invoke",
                "chatgpt.tokens.use.direct"
              ],
              "saved_at": "2026-10-21T14:03:09Z"
            }
            """;
        var path = Path.Combine(_root, "providers", ChatGptAuth.CredentialsFile);
        _ = Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, python);

        var loaded = ChatGptCredentials.Load(path)!;
        Assert.Equal(("player@example.com", "user-123", "oaiapp_1", "urn:uuid:3f1a7c2e-0f7b-4f3e-9a1d-2c4b5e6f7a8b"), (loaded.Email, loaded.Subject, loaded.ClientId, loaded.ExtAgentHostId));
        Assert.Equal(("access-1", "refresh-1", "Bearer", 3600, "2026-10-21T14:03:09Z"), (loaded.AccessToken, loaded.RefreshToken, loaded.TokenType, loaded.ExpiresIn, loaded.SavedAt));
        Assert.Equal(ChatGptAuth.Scopes, loaded.Scopes);
        Assert.True(loaded.PlanEnabled);
        Assert.Equal(new DateTimeOffset(2026, 10, 21, 15, 3, 9, TimeSpan.Zero), loaded.ExpiresAt);
        Assert.True(loaded.Expiring(new DateTimeOffset(2026, 10, 21, 15, 2, 30, TimeSpan.Zero)));

        loaded.Save(path);
        var written = (JsonObject)JsonNode.Parse(File.ReadAllText(path))!;
        var expected = (JsonObject)JsonNode.Parse(python)!;
        Assert.Equal(expected.Select(p => p.Key), written.Select(p => p.Key));
        Assert.True(JsonNode.DeepEquals(expected, written));
        Assert.Equal(loaded, ChatGptCredentials.Load(path));

        // a record without the optional fields reads with their defaults, as the server's from_json did
        File.WriteAllText(path, """{"issuer":"https://auth.openai.com","subject":"s","client_id":"c","ext_agent_host_id":"h","access_token":"a","refresh_token":"r","expires_in":"60","saved_at":"2026-01-01T00:00:00Z"}""");
        var sparse = ChatGptCredentials.Load(path)!;
        Assert.Equal(("", "", "Bearer", 60), (sparse.Email, sparse.IdToken, sparse.TokenType, sparse.ExpiresIn));
        Assert.Empty(sparse.Scopes);
        Assert.False(sparse.PlanEnabled);
    }

    [Fact]
    public void The_host_id_is_created_once_and_kept()
    {
        var path = Path.Combine(_root, "providers", ChatGptAuth.HostIdFile);
        var first = ChatGptAuth.HostId(path);
        Assert.StartsWith("urn:uuid:", first, StringComparison.Ordinal);
        Assert.Equal("urn:uuid:".Length + 36, first.Length);
        Assert.Equal(first, ChatGptAuth.HostId(path));
        File.WriteAllText(path, "garbage\n");
        var replaced = ChatGptAuth.HostId(path);
        Assert.NotEqual("garbage", replaced);
        Assert.StartsWith("urn:uuid:", replaced, StringComparison.Ordinal);
        Assert.Equal(replaced, ChatGptAuth.HostId(path));
    }

    private static async Task<HttpResponseMessage> BrowserGetAsync(string redirect, IReadOnlyDictionary<string, string>? query = null, HttpMethod? method = null)
    {
        var builder = new UriBuilder(redirect);
        if (query is not null) builder.Query = string.Join('&', query.Select(p => $"{Uri.EscapeDataString(p.Key)}={Uri.EscapeDataString(p.Value)}"));
        using var browser = new HttpClient();
        using var request = new HttpRequestMessage(method ?? HttpMethod.Get, builder.Uri);
        return await browser.SendAsync(request).WaitAsync(Timeout);
    }

    [Fact]
    public async Task A_login_completes_through_the_loopback_callback()
    {
        var seen = new List<Dictionary<string, string>>();
        ChatGptLogin? holder = null;
        var handler = FakeOpenAiAuth.TokenEndpoint(Key, () => holder!.Attempt!.Nonce, seen);
        using var http = handler.CreateClient();
        var login = new ChatGptLogin(http, "urn:uuid:host");
        holder = login;
        var link = login.Start();
        var redirect = FakeOpenAiAuth.Query(link)["redirect_uri"];
        Assert.StartsWith("http://127.0.0.1:", redirect, StringComparison.Ordinal);
        Assert.EndsWith("/auth/callback", redirect, StringComparison.Ordinal);
        var waiting = login.WaitAsync(Timeout, CancellationToken.None);

        using var page = await BrowserGetAsync(redirect, new Dictionary<string, string>(StringComparer.Ordinal) { ["code"] = "the-code", ["state"] = login.Attempt!.State, ["client_id"] = "oaiapp_1" });
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Contains("RimWorldAI", await page.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        var saved = await waiting.WaitAsync(Timeout);

        Assert.Equal(("oaiapp_1", "user-123", "player@example.com"), (saved.ClientId, saved.Subject, saved.Email));
        Assert.Equal(("access-1", "refresh-1", true), (saved.AccessToken, saved.RefreshToken, saved.PlanEnabled));
        Assert.Equal("urn:uuid:host", saved.ExtAgentHostId);
        Assert.Equal(("authorization_code", login.Attempt.Verifier), (seen[0]["grant_type"], seen[0]["code_verifier"]));
        Assert.Equal((redirect, "oaiapp_1", "the-code", ChatGptAuth.Resource), (seen[0]["redirect_uri"], seen[0]["client_id"], seen[0]["code"], seen[0]["resource"]));
        Assert.False(login.Listening);
    }

    [Fact]
    public async Task A_wrong_path_on_the_listener_is_not_a_callback_and_a_denial_fails_the_login()
    {
        var handler = FakeOpenAiAuth.TokenEndpoint(Key, () => "n", []);
        using var http = handler.CreateClient();
        var login = new ChatGptLogin(http, "urn:uuid:host");
        var redirect = FakeOpenAiAuth.Query(login.Start())["redirect_uri"];
        var waiting = login.WaitAsync(Timeout, CancellationToken.None);

        using var other = await BrowserGetAsync(redirect.Replace("/auth/callback", "/other", StringComparison.Ordinal));
        Assert.Equal(HttpStatusCode.NotFound, other.StatusCode);
        Assert.False(waiting.IsCompleted);
        using var denied = await BrowserGetAsync(redirect, new Dictionary<string, string>(StringComparer.Ordinal) { ["error"] = "access_denied", ["state"] = login.Attempt!.State });
        Assert.Equal(HttpStatusCode.OK, denied.StatusCode);
        var error = await Assert.ThrowsAsync<ChatGptAuthException>(() => waiting.WaitAsync(Timeout));
        Assert.Equal("access_denied", error.Code);
    }

    [Fact]
    public async Task A_returning_login_must_be_the_same_account()
    {
        ChatGptLogin? holder = null;
        var handler = FakeOpenAiAuth.TokenEndpoint(Key, () => holder!.Attempt!.Nonce, []);
        using var http = handler.CreateClient();
        var login = new ChatGptLogin(http, "urn:uuid:host", FakeOpenAiAuth.Credentials(subject: "someone-else"));
        holder = login;
        _ = login.Start();
        var error = await Assert.ThrowsAsync<ChatGptAuthException>(() => login.CompleteAsync(new AuthCallback(Code: "c", State: login.Attempt!.State), CancellationToken.None));
        Assert.Equal("account_mismatch", error.Code);
        login.Close();
        Assert.False(login.Listening);
    }

    [Fact]
    public async Task Refresh_rotates_the_tokens_and_a_terminal_error_is_marked()
    {
        var seen = new List<Dictionary<string, string>>();
        var handler = FakeOpenAiAuth.TokenEndpoint(Key, () => "n", seen);
        using var http = handler.CreateClient();
        var rotated = await ChatGptAuth.RefreshAsync(http, FakeOpenAiAuth.Credentials(refreshToken: "refresh-0", savedAt: "2000-01-01T00:00:00Z"), CancellationToken.None);
        Assert.Equal(("access-2", "refresh-2", false), (rotated.AccessToken, rotated.RefreshToken, rotated.Expiring()));
        Assert.Equal(ChatGptAuth.Scopes, rotated.Scopes);
        Assert.Equal(new Dictionary<string, string>(StringComparer.Ordinal) { ["grant_type"] = "refresh_token", ["client_id"] = "oaiapp_1", ["refresh_token"] = "refresh-0", ["resource"] = ChatGptAuth.Resource }, seen[^1]);
        var error = await Assert.ThrowsAsync<ChatGptAuthException>(() => ChatGptAuth.RefreshAsync(http, FakeOpenAiAuth.Credentials(refreshToken: "stale"), CancellationToken.None));
        Assert.Equal("refresh_token_expired", error.Code);
        Assert.True(error.Terminal);
        Assert.True(await ChatGptAuth.RevokeAsync(http, FakeOpenAiAuth.Credentials(refreshToken: "refresh-2"), CancellationToken.None));
        Assert.Equal(new Dictionary<string, string>(StringComparer.Ordinal) { ["revoke"] = "refresh-2" }, seen[^1]);
    }

    [Fact]
    public async Task A_cancelled_login_closes_the_listener()
    {
        var handler = new FakeHttpHandler();
        using var http = handler.CreateClient();
        var login = new ChatGptLogin(http, "urn:uuid:host");
        var port = new Uri(FakeOpenAiAuth.Query(login.Start())["redirect_uri"]).Port;
        var waiting = login.WaitAsync(Timeout, CancellationToken.None);
        login.Cancel();
        Assert.False(login.Listening);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting.WaitAsync(Timeout));
        using var probe = new System.Net.Sockets.TcpClient();
        await Assert.ThrowsAsync<System.Net.Sockets.SocketException>(() => probe.ConnectAsync(IPAddress.Loopback, port).WaitAsync(Timeout));
    }

    [Fact]
    public async Task The_listener_settles_once_on_the_matching_callback_and_ignores_everything_else()
    {
        var seen = new List<Dictionary<string, string>>();
        ChatGptLogin? holder = null;
        var exchangedWhileListening = new List<bool>();
        var wrapped = new FakeHttpHandler();
        wrapped.Json(new Uri(ChatGptAuth.JwksUrl), Key.Jwks().ToJsonString());
        wrapped.Route(new Uri(ChatGptAuth.TokenUrl), request =>
        {
            exchangedWhileListening.Add(holder!.Listening);
            var form = FakeOpenAiAuth.Form(request);
            seen.Add(form);
            return FakeOpenAiAuth.JsonResponse(HttpStatusCode.OK, new JsonObject
            {
                ["access_token"] = "access-1",
                ["refresh_token"] = "refresh-1",
                ["id_token"] = Key.Jwt(FakeOpenAiAuth.Claims(nonce: holder.Attempt!.Nonce)),
                ["token_type"] = "Bearer",
                ["expires_in"] = 3600,
                ["scope"] = string.Join(' ', ChatGptAuth.Scopes),
            }.ToJsonString());
        });
        using var http = wrapped.CreateClient();
        var login = new ChatGptLogin(http, "urn:uuid:host");
        holder = login;
        var redirect = FakeOpenAiAuth.Query(login.Start())["redirect_uri"];
        var waiting = login.WaitAsync(Timeout, CancellationToken.None);
        var good = new Dictionary<string, string>(StringComparer.Ordinal) { ["code"] = "the-code", ["state"] = login.Attempt!.State, ["client_id"] = "oaiapp_1" };

        using var head = await BrowserGetAsync(redirect, good, HttpMethod.Head);
        Assert.Equal(HttpStatusCode.NotFound, head.StatusCode);
        using var favicon = await BrowserGetAsync(redirect.Replace("/auth/callback", "/favicon.ico", StringComparison.Ordinal));
        Assert.Equal(HttpStatusCode.NotFound, favicon.StatusCode);
        using var stray = await BrowserGetAsync(redirect, new Dictionary<string, string>(StringComparer.Ordinal) { ["code"] = "stray", ["state"] = "other", ["client_id"] = "oaiapp_1" });
        Assert.Equal(HttpStatusCode.BadRequest, stray.StatusCode);
        Assert.False(waiting.IsCompleted);
        using var landed = await BrowserGetAsync(redirect, good);
        Assert.Equal(HttpStatusCode.OK, landed.StatusCode);
        var saved = await waiting.WaitAsync(Timeout);

        Assert.Equal("oaiapp_1", saved.ClientId);
        Assert.Equal(["authorization_code"], seen.Where(s => s.ContainsKey("grant_type")).Select(s => s["grant_type"]));
        Assert.Equal([true], exchangedWhileListening);
        Assert.Equal(["client_id", "code", "code_verifier", "grant_type", "redirect_uri", "resource"], seen[0].Keys.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task A_registration_is_retained_before_the_exchange_and_reused_by_the_next_attempt()
    {
        var retained = new List<string>();
        var handler = new FakeHttpHandler().Route(new Uri(ChatGptAuth.TokenUrl), _ => FakeOpenAiAuth.JsonResponse(HttpStatusCode.BadRequest, """{"error":"invalid_grant"}"""));
        using var http = handler.CreateClient();
        var login = new ChatGptLogin(http, "urn:uuid:host", onRegistration: retained.Add);
        var link = login.Start();
        Assert.Contains("agent_name_hint=RimWorldAI", link, StringComparison.Ordinal);
        Assert.Contains("client_id=dynamic_agent_client", link, StringComparison.Ordinal);
        var error = await Assert.ThrowsAsync<ChatGptAuthException>(() => login.CompleteAsync(new AuthCallback(Code: "c", State: login.Attempt!.State, ClientId: "oaiapp_9"), CancellationToken.None));
        Assert.Equal("invalid_grant", error.Code);
        Assert.Contains("signing in again issues a fresh one", error.Message, StringComparison.Ordinal);
        Assert.Equal(["oaiapp_9"], retained);
        login.Close();

        var again = new ChatGptLogin(http, "urn:uuid:host", registered: "oaiapp_9");
        var query = FakeOpenAiAuth.Query(again.Start());
        Assert.Equal("oaiapp_9", query["client_id"]);
        Assert.False(query.ContainsKey("agent_name_hint") || query.ContainsKey("id_token_hint"));
        Assert.False(again.Attempt!.Registering);
        Assert.Equal("oaiapp_9", ChatGptAuth.CheckCallback(new AuthCallback(Code: "c", State: again.Attempt.State), again.Attempt));
        again.Close();
    }

    [Theory]
    [InlineData("12", 12.0)]
    [InlineData("0.5", 0.5)]
    [InlineData("-3", 0.0)]
    [InlineData("soon", null)]
    [InlineData("Wed, 21 Oct 2015 07:28:00 GMT", 0.0)]
    public void Retry_after_is_read_as_seconds_or_a_date(string value, double? expected)
    {
        var read = ChatGptWire.RetryAfter(new Dictionary<string, string>(StringComparer.Ordinal) { ["Retry-After"] = value });
        Assert.Equal(expected, read?.TotalSeconds);
        Assert.Null(ChatGptWire.RetryAfter(new Dictionary<string, string>(StringComparer.Ordinal)));
    }

    [Fact]
    public void A_bare_detail_body_is_diagnostic_text_and_never_a_code()
    {
        var (code, message) = ChatGptWire.ErrorOf("""{"detail": "subscription_sharing_user_not_eligible"}""", 403);
        Assert.Equal("", code);
        Assert.Contains("subscription_sharing_user_not_eligible", message, StringComparison.Ordinal);
        Assert.False(ChatGptWire.Transient(new ProviderException("ChatGPT: 403 " + message, code, 403)));
        Assert.Equal(("rate_limit_exceeded", "slow down (param x)"), ChatGptWire.ErrorOf("""{"error":{"code":"rate_limit_exceeded","message":"slow down","param":"x"}}""", 429));
        Assert.Equal(("", "HTTP 503"), ChatGptWire.ErrorOf("not json", 503));
    }

    [Fact]
    public void A_refused_parameter_is_not_a_refused_model()
    {
        Assert.False(ChatGptWire.ModelRefused(new ProviderException("ChatGPT: 400 Unsupported parameter: 'reasoning.effort' is not supported with this model.", "", 400)));
        Assert.True(ChatGptWire.ModelRefused(new ProviderException("ChatGPT: model_not_found nope", "model_not_found", 404)));
        Assert.True(ChatGptWire.ModelRefused(new ProviderException("ChatGPT: 400 The model 'gpt-x' does not exist or you do not have access to it.", "", 400)));
        Assert.False(ChatGptWire.ModelRefused(new ProviderException("ChatGPT: 500 The model 'gpt-x' does not exist", "", 500)));
        Assert.Equal("HttpRequestException", ChatGptAuth.Describe(new HttpRequestException("")));
    }

    [Fact]
    public void Kept_headers_are_the_rate_limit_and_plan_families_whatever_their_case()
    {
        using var response = new HttpResponseMessage(HttpStatusCode.OK);
        response.Headers.Add("X-RateLimit-Remaining-Requests", "99");
        response.Headers.Add("x-codex-primary-used-percent", "40");
        response.Headers.Add("X-Request-Id", "req-1");
        response.Headers.Add("OpenAI-Processing-Ms", "12");
        response.Headers.Add("Retry-After", "7");
        response.Headers.Add("Date", "Wed, 21 Oct 2015 07:28:00 GMT");
        response.Headers.CacheControl = new CacheControlHeaderValue { NoStore = true };
        var kept = ChatGptWire.KeptHeaders(response.Headers);
        Assert.Equal(5, kept.Count);
        Assert.Equal(("99", "40", "req-1", "12", "7"), (kept["x-ratelimit-remaining-requests"], kept["x-codex-primary-used-percent"], kept["x-request-id"], kept["openai-processing-ms"], kept["retry-after"]));
        Assert.Equal(TimeSpan.FromSeconds(7), ChatGptWire.RetryAfter(kept));
    }
}
