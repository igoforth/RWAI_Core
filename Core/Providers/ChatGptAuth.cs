using System.Globalization;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Web;
using AICore.Diagnostics;

namespace AICore.Providers;

// Sign in with ChatGPT: OpenAI's token-sharing flow (developers.openai.com/siwc/token-sharing-open-source), an OIDC
// authorization-code grant with PKCE and no client secret, a loopback callback on 127.0.0.1, dynamic client
// registration on the first sign-in (client_id dynamic_agent_client with the app's name and a per-install host id,
// the callback returning the issued client id), an ID token verified against OpenAI's JWKS, and a rotating refresh
// token. The credential record is the documented shape, written atomically with owner-only permissions under
// RWAI/providers/openai.json; the host id lives beside it in host_id and survives a sign-out, and openai_client_id
// keeps the issued client id of a registration whose one-time code failed, so the next attempt reauthorizes it
// instead of registering the app again.
public static class ChatGptAuth
{
    public const string Issuer = "https://auth.openai.com";
    public const string AuthorizeUrl = "https://auth.openai.com/api/accounts/authorize";
    public const string TokenUrl = "https://auth.openai.com/api/accounts/oauth/token";
    public const string RevokeUrl = "https://auth.openai.com/api/accounts/oauth/revoke";
    public const string JwksUrl = "https://auth.openai.com/.well-known/jwks.json";
    public const string Resource = "https://api.openai.com/v1";
    public const string RegistrationClientId = "dynamic_agent_client";
    public const string AgentName = "RimWorldAI";
    public const string CallbackPath = "/auth/callback";
    public const string PlanScope = "chatgpt.tokens.use.direct";
    public const string CredentialsFile = "openai.json";
    public const string HostIdFile = "host_id";
    public const string RegistrationFile = "openai_client_id";
    private const string TimestampFormat = "yyyy-MM-dd'T'HH:mm:ss'Z'";

    public static IReadOnlyList<string> Scopes { get; } = ["openid", "profile", "email", "offline_access", "resource.invoke", PlanScope];

    // refresh this long before the access token expires
    public static TimeSpan RefreshMargin { get; } = TimeSpan.FromSeconds(60);

    public static TimeSpan CallbackTimeout { get; } = TimeSpan.FromSeconds(600);

    public static TimeSpan HttpTimeout { get; } = TimeSpan.FromSeconds(30);

    // refresh errors that mean the token set is unusable and the player signs in again
    public static IReadOnlySet<string> TerminalRefreshCodes { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        "invalid_grant", "invalid_refresh_token", "token_expired", "refresh_token_expired", "refresh_token_invalidated", "refresh_token_reused",
    };

    public static string Base64Web(byte[] data)
    {
        ArgumentNullException.ThrowIfNull(data);
        return Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    public static byte[] Base64WebDecode(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var padded = text.Replace('-', '+').Replace('_', '/');
        return Convert.FromBase64String(padded + new string('=', (4 - (padded.Length % 4)) % 4));
    }

    public static string Timestamp(DateTimeOffset when) => when.UtcDateTime.ToString(TimestampFormat, CultureInfo.InvariantCulture);

    // The record's saved_at as a time; an unreadable stamp reads as the epoch, so the token counts as expired.
    public static DateTimeOffset ParseTimestamp(string text) =>
        DateTimeOffset.TryParseExact(text, TimestampFormat, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsed)
            ? parsed
            : DateTimeOffset.UnixEpoch;

    // Writes text to path atomically with owner-only permissions.
    public static void WritePrivate(string path, string text)
    {
        ArgumentNullException.ThrowIfNull(path);
        var directory = Path.GetDirectoryName(path);
        if (directory is not null) _ = Directory.CreateDirectory(directory);
        var temporary = path + ".tmp";
        try
        {
            File.WriteAllText(temporary, text, new UTF8Encoding(false));
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(temporary, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            File.Move(temporary, path, overwrite: true);
        }
        catch
        {
            File.Delete(temporary);
            throw;
        }
    }

    // This install's ext_agent_host_id: one UUID URN per RWAI directory, created before the first sign-in and kept.
    public static string HostId(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        var existing = File.Exists(path) ? File.ReadAllText(path).Trim() : "";
        if (existing.StartsWith("urn:uuid:", StringComparison.Ordinal)) return existing;
        var created = "urn:uuid:" + Guid.NewGuid().ToString("D", CultureInfo.InvariantCulture);
        WritePrivate(path, created + "\n");
        return created;
    }

    // The issued client id kept from a registration whose code failed; empty when none is kept.
    public static string RegisteredClientId(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        try
        {
            var value = File.Exists(path) ? File.ReadAllText(path).Trim() : "";
            return value.Length > 0 && !string.Equals(value, RegistrationClientId, StringComparison.Ordinal) ? value : "";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return "";
        }
    }

    // A PKCE verifier and its S256 challenge.
    public static (string Verifier, string Challenge) PkcePair()
    {
        var verifier = Base64Web(RandomNumberGenerator.GetBytes(48));
        return (verifier, Base64Web(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))));
    }

    public static bool ConstantTimeEquals(string a, string b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        return CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(a), Encoding.UTF8.GetBytes(b));
    }

    // The client id the code exchange uses, once the callback passes: the state matches, no error came back, a
    // registration brought its issued id, and a reauthorization brought none or the same one.
    public static string CheckCallback(AuthCallback callback, AuthAttempt attempt)
    {
        ArgumentNullException.ThrowIfNull(callback);
        ArgumentNullException.ThrowIfNull(attempt);
        if (!ConstantTimeEquals(callback.State, attempt.State))
            throw new ChatGptAuthException("the sign-in reply does not belong to this attempt", "state_mismatch");
        if (callback.Error.Length > 0)
        {
            var detail = callback.ErrorDescription.Length > 0 ? ": " + callback.ErrorDescription : "";
            throw new ChatGptAuthException($"sign-in was not completed ({callback.Error}{detail})", callback.Error);
        }
        if (callback.Code.Length == 0) throw new ChatGptAuthException("the sign-in reply carries no code", "missing_code");
        if (attempt.Registering)
        {
            if (callback.ClientId.Length == 0 || string.Equals(callback.ClientId, RegistrationClientId, StringComparison.Ordinal))
                throw new ChatGptAuthException("registration did not return an issued client id", "incomplete_registration");
            return callback.ClientId;
        }
        if (callback.ClientId.Length > 0 && !string.Equals(callback.ClientId, attempt.ClientId, StringComparison.Ordinal))
            throw new ChatGptAuthException("the sign-in reply names another registration", "client_mismatch");
        return attempt.ClientId;
    }

    // --- ID-token verification ---

    // Header, payload, the signed input and the signature of a compact JWS, without verifying anything.
    public static (JsonObject Header, JsonObject Payload, byte[] Signed, byte[] Signature) DecodeJwt(string token)
    {
        ArgumentNullException.ThrowIfNull(token);
        var parts = token.Split('.');
        if (parts.Length != 3) throw new ChatGptAuthException("ID token is not a JWT", "invalid_id_token");
        try
        {
            if (JsonNode.Parse(Base64WebDecode(parts[0])) is not JsonObject header || JsonNode.Parse(Base64WebDecode(parts[1])) is not JsonObject payload)
                throw new ChatGptAuthException("ID token is not a JWT", "invalid_id_token");
            return (header, payload, Encoding.ASCII.GetBytes(parts[0] + "." + parts[1]), Base64WebDecode(parts[2]));
        }
        catch (Exception ex) when (ex is FormatException or JsonException)
        {
            throw new ChatGptAuthException($"ID token is not a JWT: {ex.Message}", ex, "invalid_id_token");
        }
    }

    // The ID token's claims once its RS256 signature, issuer, audience, expiry and nonce check out.
    public static JsonObject VerifyIdToken(string token, JsonObject jwks, string clientId, string nonce, DateTimeOffset? now = null)
    {
        ArgumentNullException.ThrowIfNull(jwks);
        ArgumentNullException.ThrowIfNull(clientId);
        ArgumentNullException.ThrowIfNull(nonce);
        var (header, payload, signed, signature) = DecodeJwt(token);
        if (!string.Equals(Text(header["alg"]), "RS256", StringComparison.Ordinal))
            throw new ChatGptAuthException($"ID token algorithm '{Text(header["alg"])}' is not RS256", "invalid_id_token");
        var kid = Text(header["kid"]);
        var key = (jwks["keys"] as JsonArray)?.OfType<JsonObject>()
            .FirstOrDefault(k => string.Equals(Text(k["kty"]), "RSA", StringComparison.Ordinal) && string.Equals(Text(k["kid"]), kid, StringComparison.Ordinal))
            ?? throw new ChatGptAuthException("ID token is signed with a key OpenAI does not publish", "unknown_key");
        if (!RsaSha256Verify(Base64WebDecode(Text(key["n"])), Base64WebDecode(Text(key["e"])), signed, signature))
            throw new ChatGptAuthException("ID token signature does not verify", "invalid_signature");
        if (!string.Equals(Text(payload["iss"]), Issuer, StringComparison.Ordinal))
            throw new ChatGptAuthException($"ID token issuer '{Text(payload["iss"])}' is not {Issuer}", "invalid_issuer");
        IEnumerable<string> audiences = payload["aud"] is JsonArray several ? several.Select(Text) : [Text(payload["aud"])];
        if (!audiences.Contains(clientId, StringComparer.Ordinal))
            throw new ChatGptAuthException("ID token audience is not this registration", "invalid_audience");
        var current = (now ?? DateTimeOffset.UtcNow).ToUnixTimeSeconds();
        if (payload["exp"] is not JsonValue expiry || !expiry.TryGetValue<double>(out var exp) || exp <= current)
            throw new ChatGptAuthException("ID token has expired", "expired_id_token");
        if (!ConstantTimeEquals(Text(payload["nonce"]), nonce))
            throw new ChatGptAuthException("ID token nonce does not match this attempt", "nonce_mismatch");
        if (Text(payload["sub"]).Length == 0) throw new ChatGptAuthException("ID token carries no subject", "invalid_id_token");
        return payload;
    }

    // RSASSA-PKCS1-v1_5 with SHA-256 over the JWK's modulus and exponent.
    public static bool RsaSha256Verify(byte[] modulus, byte[] exponent, byte[] message, byte[] signature)
    {
        ArgumentNullException.ThrowIfNull(modulus);
        ArgumentNullException.ThrowIfNull(exponent);
        try
        {
            using var rsa = RSA.Create();
            rsa.ImportParameters(new RSAParameters { Modulus = modulus, Exponent = exponent });
            return rsa.VerifyData(message, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        }
        catch (CryptographicException)
        {
            return false;
        }
    }

    // --- token endpoint ---

    // The token response for the authorization code: a form-encoded grant with the client id the callback named,
    // the attempt's verifier and the exact redirect URI the browser was sent to.
    public static async Task<JsonObject> ExchangeCodeAsync(HttpClient http, AuthAttempt attempt, string clientId, string code, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(attempt);
        ArgumentNullException.ThrowIfNull(code);
        var form = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["grant_type"] = "authorization_code",
            ["client_id"] = clientId,
            ["code"] = code,
            ["code_verifier"] = attempt.Verifier,
            ["redirect_uri"] = attempt.Redirect,
            ["resource"] = Resource,
        };
        DevLog.Provider.Debug($"ChatGPT code exchange: POST {TokenUrl} form-urlencoded, parameters {string.Join(", ", form.Keys.Order(StringComparer.Ordinal))}, client_id {clientId} ({(attempt.Registering ? "issued by registration" : "reauthorization")}), redirect_uri {attempt.Redirect}, verifier {TraceFormat.Secret(attempt.Verifier)}, code {TraceFormat.Secret(code)}");
        var (status, body) = await PostFormAsync(http, TokenUrl, form, token).ConfigureAwait(false);
        DevLog.Provider.Debug($"ChatGPT code exchange answered {status}: {DescribeTokenResponse(body)}");
        if (status != 200) throw TokenError(status, body);
        return body as JsonObject ?? throw new ChatGptAuthException("token endpoint answered with JSON that is not an object", "invalid_token_response");
    }

    // The replacement token set; a terminal error (ChatGptAuthException.Terminal) means signing in again.
    public static async Task<ChatGptCredentials> RefreshAsync(HttpClient http, ChatGptCredentials credentials, CancellationToken token, DateTimeOffset? now = null)
    {
        ArgumentNullException.ThrowIfNull(credentials);
        var form = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["grant_type"] = "refresh_token",
            ["client_id"] = credentials.ClientId,
            ["refresh_token"] = credentials.RefreshToken,
            ["resource"] = Resource,
        };
        var (status, body) = await PostFormAsync(http, TokenUrl, form, token).ConfigureAwait(false);
        DevLog.Provider.Debug($"ChatGPT refresh answered {status}: {DescribeTokenResponse(body)}");
        if (status != 200) throw TokenError(status, body);
        if (body is not JsonObject response || Text(response["access_token"]).Length == 0)
            throw new ChatGptAuthException("refresh answered without an access token", "invalid_token_response");
        var scope = Text(response["scope"]);
        return credentials with
        {
            AccessToken = Text(response["access_token"]),
            RefreshToken = Text(response["refresh_token"]) is { Length: > 0 } rotated ? rotated : credentials.RefreshToken,
            IdToken = Text(response["id_token"]) is { Length: > 0 } idToken ? idToken : credentials.IdToken,
            TokenType = Text(response["token_type"]) is { Length: > 0 } type ? type : credentials.TokenType,
            ExpiresIn = Integer(response["expires_in"]) ?? 3600,
            Scopes = scope.Length > 0 ? scope.Split(' ', StringSplitOptions.RemoveEmptyEntries) : credentials.Scopes,
            SavedAt = Timestamp(now ?? DateTimeOffset.UtcNow),
        };
    }

    // Ends the renewable session; true when OpenAI confirmed it (an already-invalid token also answers 200).
    public static async Task<bool> RevokeAsync(HttpClient http, ChatGptCredentials credentials, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(credentials);
        var form = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["token"] = credentials.RefreshToken,
            ["token_type_hint"] = "refresh_token",
            ["client_id"] = credentials.ClientId,
        };
        try
        {
            var (status, _) = await PostFormAsync(http, RevokeUrl, form, token).ConfigureAwait(false);
            return status == 200;
        }
        catch (ChatGptAuthException)
        {
            return false;
        }
    }

    public static async Task<JsonObject> FetchJwksAsync(HttpClient http, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(http);
        try
        {
            using var bounded = CancellationTokenSource.CreateLinkedTokenSource(token);
            bounded.CancelAfter(HttpTimeout);
            using var response = await http.GetAsync(new Uri(JwksUrl), bounded.Token).ConfigureAwait(false);
            if (response.StatusCode != System.Net.HttpStatusCode.OK)
                throw new ChatGptAuthException($"JWKS fetch answered {(int)response.StatusCode}", "jwks_unavailable");
            var text = await response.Content.ReadAsStringAsync(bounded.Token).ConfigureAwait(false);
            return JsonNode.Parse(text) as JsonObject ?? throw new ChatGptAuthException("JWKS is not a JSON object", "jwks_unavailable");
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException || (ex is OperationCanceledException && !token.IsCancellationRequested))
        {
            throw new ChatGptAuthException($"JWKS fetch failed: {Describe(ex)}", ex, "network");
        }
    }

    public static ChatGptCredentials CredentialsFromTokenResponse(JsonObject body, JsonObject claims, string clientId, string host, DateTimeOffset? now = null)
    {
        ArgumentNullException.ThrowIfNull(body);
        ArgumentNullException.ThrowIfNull(claims);
        return new ChatGptCredentials(
            Text(claims["email"]),
            Issuer,
            Text(claims["sub"]),
            clientId,
            host,
            Text(body["id_token"]),
            Text(body["access_token"]),
            Text(body["refresh_token"]),
            Text(body["token_type"]) is { Length: > 0 } type ? type : "Bearer",
            Integer(body["expires_in"]) ?? 3600,
            Text(body["scope"]).Split(' ', StringSplitOptions.RemoveEmptyEntries),
            Timestamp(now ?? DateTimeOffset.UtcNow));
    }

    // An exception for the log: its text, and its type when the text is empty (a timeout says nothing).
    public static string Describe(Exception error)
    {
        ArgumentNullException.ThrowIfNull(error);
        return error.Message.Length > 0 ? $"{error.GetType().Name}: {error.Message}" : error.GetType().Name;
    }

    private static async Task<(int Status, JsonNode? Body)> PostFormAsync(HttpClient http, string endpoint, Dictionary<string, string> form, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(http);
        try
        {
            using var bounded = CancellationTokenSource.CreateLinkedTokenSource(token);
            bounded.CancelAfter(HttpTimeout);
            using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(endpoint)) { Content = new FormUrlEncodedContent(form) };
            request.Headers.Accept.ParseAdd("application/json");
            using var response = await http.SendAsync(request, bounded.Token).ConfigureAwait(false);
            var text = await response.Content.ReadAsStringAsync(bounded.Token).ConfigureAwait(false);
            return ((int)response.StatusCode, ParseLoose(text));
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException || (ex is OperationCanceledException && !token.IsCancellationRequested))
        {
            throw new ChatGptAuthException($"token endpoint unreachable: {Describe(ex)}", ex, "network");
        }
    }

    private static JsonNode? ParseLoose(string text)
    {
        try
        {
            return text.Length > 0 ? JsonNode.Parse(text) : null;
        }
        catch (JsonException)
        {
            return JsonValue.Create(text.Length > 200 ? text[..200] : text);
        }
    }

    private static ChatGptAuthException TokenError(int status, JsonNode? body)
    {
        var fields = body as JsonObject;
        var code = Text(fields?["error"]);
        var detail = Text(fields?["error_description"]);
        if (detail.Length == 0) detail = Text(fields?["detail"]);
        if (string.Equals(code, "invalid_grant", StringComparison.Ordinal) && detail.Length == 0)
            detail = "the sign-in code was not accepted; signing in again issues a fresh one";
        if (detail.Length == 0 && body is JsonValue raw) detail = raw.ToString();
        return new ChatGptAuthException($"token endpoint answered {status} {code} {detail}".TrimEnd(), code);
    }

    // The reply's shape for the log: field names and the error code, never a token or a code.
    private static string DescribeTokenResponse(JsonNode? body)
    {
        if (body is not JsonObject fields) return body is null ? "no JSON" : "JSON that is not an object";
        var parts = new List<string> { "fields [" + string.Join(", ", fields.Select(f => f.Key).Order(StringComparer.Ordinal)) + "]" };
        foreach (var name in new[] { "error", "error_description", "scope", "token_type", "expires_in" })
            if (fields[name] is { } value) parts.Add($"{name}={value.ToJsonString()}");
        return string.Join(", ", parts);
    }

    internal static string Text(JsonNode? node) => node is JsonValue value ? value.ToString() : "";

    internal static int? Integer(JsonNode? node)
    {
        if (node is not JsonValue value) return null;
        if (value.TryGetValue<int>(out var number)) return number;
        if (value.TryGetValue<double>(out var real)) return (int)real;
        return value.TryGetValue<string>(out var text) && int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) ? parsed : null;
    }
}

// A sign-in or refresh that cannot continue; Code is the machine-readable reason when there is one.
public sealed class ChatGptAuthException : Exception
{
    public ChatGptAuthException(string message, string code)
        : base(message)
    {
        Code = code;
    }

    public ChatGptAuthException(string message, Exception inner, string code)
        : base(message, inner)
    {
        Code = code;
    }

    public ChatGptAuthException(string message)
        : base(message)
    {
        Code = "";
    }

    public ChatGptAuthException(string message, Exception inner)
        : base(message, inner)
    {
        Code = "";
    }

    public ChatGptAuthException()
    {
        Code = "";
    }

    public string Code { get; }

    // The token set is unusable and the player signs in again.
    public bool Terminal => ChatGptAuth.TerminalRefreshCodes.Contains(Code);
}

// One signed-in ChatGPT account, in the documented record shape (providers/openai.json).
public sealed record ChatGptCredentials(
    string Email,
    string Issuer,
    string Subject,
    string ClientId,
    string ExtAgentHostId,
    string IdToken,
    string AccessToken,
    string RefreshToken,
    string TokenType,
    int ExpiresIn,
    IReadOnlyList<string> Scopes,
    string SavedAt)
{
    public bool PlanEnabled => Scopes.Contains(ChatGptAuth.PlanScope, StringComparer.Ordinal);

    // When the access token expires, from the save time and expires_in.
    public DateTimeOffset ExpiresAt => ChatGptAuth.ParseTimestamp(SavedAt).AddSeconds(ExpiresIn);

    public bool Expiring(DateTimeOffset? now = null) => (now ?? DateTimeOffset.UtcNow) >= ExpiresAt - ChatGptAuth.RefreshMargin;

    public bool Equals(ChatGptCredentials? other) =>
        other is not null
        && (Email, Issuer, Subject, ClientId, ExtAgentHostId, IdToken, AccessToken, RefreshToken, TokenType, ExpiresIn, SavedAt)
            == (other.Email, other.Issuer, other.Subject, other.ClientId, other.ExtAgentHostId, other.IdToken, other.AccessToken, other.RefreshToken, other.TokenType, other.ExpiresIn, other.SavedAt)
        && Scopes.SequenceEqual(other.Scopes, StringComparer.Ordinal);

    public override int GetHashCode() => HashCode.Combine(Subject, ClientId, AccessToken, SavedAt);

    public JsonObject ToJson() => new()
    {
        ["email"] = Email,
        ["issuer"] = Issuer,
        ["subject"] = Subject,
        ["client_id"] = ClientId,
        ["ext_agent_host_id"] = ExtAgentHostId,
        ["id_token"] = IdToken,
        ["access_token"] = AccessToken,
        ["refresh_token"] = RefreshToken,
        ["token_type"] = TokenType,
        ["expires_in"] = ExpiresIn,
        ["scopes"] = new JsonArray([.. Scopes.Select(scope => (JsonNode)scope)]),
        ["saved_at"] = SavedAt,
    };

    public static ChatGptCredentials FromJson(JsonObject data)
    {
        ArgumentNullException.ThrowIfNull(data);
        string Required(string name) => data[name] is JsonValue value ? value.ToString() : throw new ChatGptAuthException($"credential record is not usable: {name} is missing", "invalid_record");
        var scopes = data["scopes"] is JsonArray listed ? listed.Select(ChatGptAuth.Text).ToArray() : [];
        return new ChatGptCredentials(
            ChatGptAuth.Text(data["email"]),
            Required("issuer"),
            Required("subject"),
            Required("client_id"),
            Required("ext_agent_host_id"),
            ChatGptAuth.Text(data["id_token"]),
            Required("access_token"),
            Required("refresh_token"),
            ChatGptAuth.Text(data["token_type"]) is { Length: > 0 } type ? type : "Bearer",
            ChatGptAuth.Integer(data["expires_in"]) ?? throw new ChatGptAuthException("credential record is not usable: expires_in is missing", "invalid_record"),
            scopes,
            Required("saved_at"));
    }

    // The saved account, or null when there is no record; an unreadable record is a ChatGptAuthException.
    public static ChatGptCredentials? Load(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (!File.Exists(path)) return null;
        string text;
        try
        {
            text = File.ReadAllText(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ChatGptAuthException($"cannot read {Path.GetFileName(path)}: {ex.Message}", ex, "unreadable_record");
        }
        JsonNode? data;
        try
        {
            data = JsonNode.Parse(text);
        }
        catch (JsonException ex)
        {
            throw new ChatGptAuthException($"{Path.GetFileName(path)} is not JSON: {ex.Message}", ex, "invalid_record");
        }
        return FromJson(data as JsonObject ?? throw new ChatGptAuthException($"{Path.GetFileName(path)} is not a credential record", "invalid_record"));
    }

    public void Save(string path) => ChatGptAuth.WritePrivate(path, ToJson().ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
}

// One authorization attempt's secrets and the registration it belongs to.
public sealed record AuthAttempt(
    string State,
    string Nonce,
    string Verifier,
    string Challenge,
    string Redirect,
    string ClientId,
    string Host,
    string IdTokenHint = "",
    string LoginHint = "")
{
    public bool Registering => string.Equals(ClientId, ChatGptAuth.RegistrationClientId, StringComparison.Ordinal);

    // A fresh attempt: a reauthorization of the saved account, or of a registration whose code once failed
    // (registered, the issued client id kept from that callback), or a first registration.
    public static AuthAttempt New(string redirect, string host, ChatGptCredentials? previous, string registered = "")
    {
        ArgumentNullException.ThrowIfNull(registered);
        var (verifier, challenge) = ChatGptAuth.PkcePair();
        var clientId = previous?.ClientId ?? (registered.Length > 0 ? registered : ChatGptAuth.RegistrationClientId);
        return new AuthAttempt(
            ChatGptAuth.Base64Web(RandomNumberGenerator.GetBytes(24)),
            ChatGptAuth.Base64Web(RandomNumberGenerator.GetBytes(24)),
            verifier,
            challenge,
            redirect,
            clientId,
            host,
            previous?.IdToken ?? "",
            previous?.Email ?? "");
    }

    // The URL the browser opens; the ID-token hint is a credential and stays out of logs.
    public string AuthorizeLink()
    {
        var query = HttpUtility.ParseQueryString("");
        query["client_id"] = ClientId;
        query["ext_agent_host_id"] = Host;
        query["response_type"] = "code";
        query["redirect_uri"] = Redirect;
        query["scope"] = string.Join(' ', ChatGptAuth.Scopes);
        query["resource"] = ChatGptAuth.Resource;
        query["state"] = State;
        query["nonce"] = Nonce;
        query["code_challenge_method"] = "S256";
        query["code_challenge"] = Challenge;
        if (Registering) query["agent_name_hint"] = ChatGptAuth.AgentName;
        else
        {
            if (IdTokenHint.Length > 0) query["id_token_hint"] = IdTokenHint;
            if (LoginHint.Length > 0) query["login_hint"] = LoginHint;
        }
        return ChatGptAuth.AuthorizeUrl + "?" + query;
    }
}

// What the browser brought back to the loopback listener.
public sealed record AuthCallback(string Code = "", string State = "", string ClientId = "", string Error = "", string ErrorDescription = "")
{
    public static AuthCallback Parse(string query)
    {
        ArgumentNullException.ThrowIfNull(query);
        var values = HttpUtility.ParseQueryString(query.StartsWith('?') ? query[1..] : query);
        string First(string name) => values.GetValues(name)?.FirstOrDefault() ?? "";
        return new AuthCallback(First("code"), First("state"), First("client_id"), First("error"), First("error_description"));
    }
}
