using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using AICore.Diagnostics;

namespace AICore;

// Where the server listens: a Unix domain socket or a TCP host and port. An IPv6 host travels without brackets,
// so both sides split the port off at the last colon.
public abstract record RpcEndpoint
{
    public sealed record Unix(string Path) : RpcEndpoint
    {
        public override string ToString() => "unix:" + Path;
    }

    public sealed record Tcp(string Host, int Port) : RpcEndpoint
    {
        public override string ToString() => $"tcp:{Host}:{Port}";
    }

    public static RpcEndpoint Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.StartsWith("unix:", StringComparison.Ordinal) && text.Length > 5)
            return new Unix(text[5..]);
        if (text.StartsWith("tcp:", StringComparison.Ordinal))
        {
            var rest = text[4..];
            var colon = rest.LastIndexOf(':');
            if (colon > 0 && int.TryParse(rest[(colon + 1)..], NumberStyles.Integer, CultureInfo.InvariantCulture, out var port))
            {
                var host = rest[..colon];
                if (host.Length > 2 && host[0] == '[' && host[^1] == ']') host = host[1..^1];
                return new Tcp(host, port);
            }
        }
        throw new FormatException($"unsupported rpc endpoint: {text}");
    }
}

#pragma warning disable CA1032 // always constructed from a wire error: code and message are mandatory
public sealed class JsonRpcException(int code, string message, JsonElement? errorData = null) : Exception(message)
{
    public const int RequestCancelled = -32800;
    public int Code { get; } = code;
    public JsonElement? ErrorData { get; } = errorData;
}
#pragma warning restore CA1032

// A newline-delimited JSON-RPC 2.0 client: one JSON object per line, requests correlated by id,
// cancellation forwarded as a "$/cancelRequest" notification. Owns the socket.
public sealed class JsonRpcConnection : IAsyncDisposable
{
    private readonly Stream _stream;
    private readonly StreamReader _reader;
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly ConcurrentDictionary<long, Pending> _pending = new();
    private readonly CancellationTokenSource _lifetime = new();
    private readonly TaskCompletionSource _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Task _readLoop;
    private long _nextId;

    private JsonRpcConnection(Stream stream)
    {
        _stream = stream;
        _reader = new StreamReader(stream, new UTF8Encoding(false), detectEncodingFromByteOrderMarks: false, bufferSize: 1 << 16);
        _readLoop = Task.Run(ReadLoopAsync, CancellationToken.None);
    }

    // Completes when the server closes the connection or the read loop fails; faulted with the cause.
    public Task Closed => _closed.Task;

    public bool IsOpen => !_closed.Task.IsCompleted && !_lifetime.IsCancellationRequested;

    public static async Task<JsonRpcConnection> ConnectAsync(RpcEndpoint endpoint, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        Socket? socket = null;
        try
        {
            switch (endpoint)
            {
                case RpcEndpoint.Unix unix:
                    socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                    await socket.ConnectAsync(new UnixDomainSocketEndPoint(unix.Path), token).ConfigureAwait(false);
                    break;
                case RpcEndpoint.Tcp tcp when IPAddress.TryParse(tcp.Host, out var address):
                    socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                    await socket.ConnectAsync(new IPEndPoint(address, tcp.Port), token).ConfigureAwait(false);
                    break;
                case RpcEndpoint.Tcp tcp:
                    // a name: a dual-mode socket takes whichever family the lookup answers with
                    socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                    await socket.ConnectAsync(tcp.Host, tcp.Port, token).ConfigureAwait(false);
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(endpoint));
            }
            var stream = new NetworkStream(socket, ownsSocket: true);
            socket = null; // the stream owns it now
            return new JsonRpcConnection(stream);
        }
        finally
        {
            socket?.Dispose();
        }
    }

    // For tests and in-process servers: any duplex stream.
    public static JsonRpcConnection Attach(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        return new JsonRpcConnection(stream);
    }

    public async Task<TResult> InvokeAsync<TParams, TResult>(
        string method,
        TParams parameters,
        JsonTypeInfo<TParams> paramsInfo,
        JsonTypeInfo<TResult> resultInfo,
        CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(method);
        ArgumentNullException.ThrowIfNull(resultInfo);
        if (!IsOpen) throw new InvalidOperationException("connection is closed");

        var id = Interlocked.Increment(ref _nextId);
        var pending = new Pending();
        _pending[id] = pending;
        using var span = DevLog.Provider.Method($"{method} #{id}");

        try
        {
            await WriteAsync(writer =>
            {
                writer.WriteStartObject();
                writer.WriteString("jsonrpc", "2.0");
                writer.WriteNumber("id", id);
                writer.WriteString("method", method);
                if (parameters is not null)
                {
                    writer.WritePropertyName("params");
                    JsonSerializer.Serialize(writer, parameters, paramsInfo);
                }
                writer.WriteEndObject();
            }, token).ConfigureAwait(false);

            await using var registration = token.Register(() =>
            {
                _ = SendCancelAsync(id);
                pending.Completion.TrySetCanceled(token);
            }).ConfigureAwait(false);

            var result = await pending.Completion.Task.ConfigureAwait(false);
            return result.ValueKind == JsonValueKind.Undefined
                ? throw new JsonRpcException(-32603, "response carried no result")
                : span.Return(JsonSerializer.Deserialize(result, resultInfo)
                    ?? throw new JsonRpcException(-32603, "response result was null"));
        }
        catch (Exception ex) when (span.Fail(ex))
        {
            throw;
        }
        finally
        {
            _ = _pending.TryRemove(id, out _);
        }
    }

    public Task NotifyAsync<TParams>(string method, TParams parameters, JsonTypeInfo<TParams> paramsInfo, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(method);
        return WriteAsync(writer =>
        {
            writer.WriteStartObject();
            writer.WriteString("jsonrpc", "2.0");
            writer.WriteString("method", method);
            if (parameters is not null)
            {
                writer.WritePropertyName("params");
                JsonSerializer.Serialize(writer, parameters, paramsInfo);
            }
            writer.WriteEndObject();
        }, token);
    }

    private async Task SendCancelAsync(long id)
    {
        try
        {
            await NotifyAsync("$/cancelRequest", new CancelParams(id), RpcJsonContext.Default.CancelParams, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException or SocketException)
        {
            // the connection is going away; the server will drop the request with it
        }
    }

    private async Task WriteAsync(Action<Utf8JsonWriter> write, CancellationToken token)
    {
        using var buffer = new MemoryStream();
        var writer = new Utf8JsonWriter(buffer);
        await using (writer.ConfigureAwait(false))
        {
            write(writer);
        }
        buffer.WriteByte((byte)'\n');

        await _writeLock.WaitAsync(token).ConfigureAwait(false);
        try
        {
            await _stream.WriteAsync(buffer.GetBuffer().AsMemory(0, (int)buffer.Length), token).ConfigureAwait(false);
            await _stream.FlushAsync(token).ConfigureAwait(false);
        }
        finally
        {
            _ = _writeLock.Release();
        }
    }

    private async Task ReadLoopAsync()
    {
        Exception? cause = null;
        try
        {
            while (!_lifetime.IsCancellationRequested)
            {
                var line = await _reader.ReadLineAsync(_lifetime.Token).ConfigureAwait(false);
                if (line is null) break;
                if (string.IsNullOrWhiteSpace(line)) continue;
                Dispatch(line);
            }
        }
        catch (OperationCanceledException)
        {
            // disposed
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or SocketException)
        {
            cause = ex;
        }
        finally
        {
            var closed = cause ?? new IOException("connection closed");
            foreach (var (id, pending) in _pending)
            {
                _ = pending.Completion.TrySetException(closed);
                _ = _pending.TryRemove(id, out _);
            }
            if (cause is null) _ = _closed.TrySetResult();
            else _ = _closed.TrySetException(cause);
        }
    }

    private void Dispatch(string line)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(line);
        }
        catch (JsonException)
        {
            return; // not ours to answer; a malformed line from the server is ignored
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return;
            if (!root.TryGetProperty("id", out var idElement) || !idElement.TryGetInt64(out var id)) return;
            if (!_pending.TryGetValue(id, out var pending)) return;

            if (root.TryGetProperty("error", out var error))
            {
                var code = error.TryGetProperty("code", out var c) && c.TryGetInt32(out var ci) ? ci : -32603;
                var message = error.TryGetProperty("message", out var m) ? m.GetString() ?? "" : "";
                var data = error.TryGetProperty("data", out var d) ? d.Clone() : (JsonElement?)null;
                _ = pending.Completion.TrySetException(new JsonRpcException(code, message, data));
            }
            else if (root.TryGetProperty("result", out var result))
            {
                _ = pending.Completion.TrySetResult(result.Clone());
            }
            else
            {
                _ = pending.Completion.TrySetResult(default);
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (!_lifetime.IsCancellationRequested) await _lifetime.CancelAsync().ConfigureAwait(false);
        await _stream.DisposeAsync().ConfigureAwait(false);
        try
        {
            await _readLoop.ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException)
        {
            // closing
        }
        _reader.Dispose();
        _writeLock.Dispose();
        _lifetime.Dispose();
    }

    private sealed class Pending
    {
        public TaskCompletionSource<JsonElement> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}

// Wire shapes. Property names are snake_case on the wire; SupportedLanguage travels as its number,
// which matches the server's enum order.
public sealed record CancelParams(long Id);

public sealed record HelloParams(int ProtocolVersion, string ClientVersion);

// Accounts is every hosted provider's record on disk by wire name, read by the server without the network,
// whatever provider it runs. MaxConcurrentJobs is how many jobs the server's provider answers at once (1 for the
// local model and a server the player runs, 2 for ChatGPT and Claude Code); a server that predates it sends none.
public sealed record HelloResult(int ProtocolVersion, string ServerVersion, bool Ready, string Model, string? Provider, ProviderStatusWire? ProviderStatus, IReadOnlyDictionary<string, ProviderAccountWire>? Accounts = null, int MaxConcurrentJobs = 1);

public sealed record PingResult(bool Ready, ProviderStatusWire? ProviderStatus);

// The provider's account and usage as the server reports it on hello, ping and provider_status: Account is the
// signed-in account's label ("local" for the launched llamafile, empty while signed out), NeedsLogin says the
// player has to sign in first, Limit is ok, app_cap, plan_cap or unavailable.
public sealed record ProviderStatusWire(
    string Name,
    bool Ready,
    string Account,
    string Model,
    int Requests,
    long TokensIn,
    long TokensOut,
    string Limit,
    string LimitDetail,
    string LastError,
    bool NeedsLogin,
    // the model each tier of jobs runs on, on ChatGPT and Claude Code (the server picks per task); empty otherwise
    IReadOnlyList<TierModelWire>? TierModels = null);

// Tier is fast (conversations, memories, translations), balanced (art, books, legends, epitaphs, sagas, personas)
// or strong (origins); Model is what the provider is sent and Name what the player reads.
public sealed record TierModelWire(string Tier, string Model, string Name);

// A hosted provider's record on disk: SignedIn says the record lets the provider answer (a ChatGPT account with
// the plan permission, a server with an address), Account is its label (the email or the address), Model the
// model the record names, ExpiresAt the access token's expiry when it has one.
// A provider that is a program on the player's machine (Claude Code) adds Installed and its Version, Method (how it
// is signed in, "claude.ai" for a subscription), Sandboxed when the program exists on the computer but the server
// cannot run it (the Steam snap), Detail in plain words (which copy answers when one runs), and Managed when the
// copy that answers is the one the server installed for the player under RWAI/bin/claude/.
public sealed record ProviderAccountWire(
    string Name,
    bool SignedIn,
    string Account,
    string Model,
    string ExpiresAt,
    bool Installed = true,
    string Version = "",
    string Method = "",
    bool Sandboxed = false,
    string Detail = "",
    bool Managed = false);

// BrowserLink is the authorization page the player opens; the server names it "url".
public sealed record ProviderLoginResult(string LoginId, [property: JsonPropertyName("url")] string BrowserLink);

public sealed record LoginIdParams(string LoginId);

// provider_status with a provider named: that hosted provider's record instead of the running one's live status.
public sealed record ProviderNameParams(string Provider);

// State is pending, done, failed or cancelled. Leg is 1 for the registration or a plain reauthorization and 2 for
// the returning authorization the server starts itself when a registration's one-time code is refused; the
// browser opens BrowserLink again when the leg changes.
public sealed record ProviderLoginStatusResult(string State, string Error, ProviderStatusWire? ProviderStatus, int Leg = 1, [property: JsonPropertyName("url")] string? BrowserLink = null, string ErrorCode = "");

public sealed record ProviderLogoutResult(bool Revoked);

// Update true fetches the newest stable release over the installed one; false installs only when nothing is there.
public sealed record ProviderInstallParams(bool Update);

// The server's install of a provider's program (Claude Code): State is idle, resolving, downloading, verifying,
// done or failed; Percent and the byte counts follow the download, Version is the release being installed and
// Error says why a failed install stopped.
public sealed record ProviderInstallStatusResult(string State, int Percent, long BytesDone, long TotalBytes, string Version, string Error);

// The uninstall of the Claude Code the server installed: SignedOut says whether the copy's own logout confirmed
// before its files were removed, Account is the Claude Code record as it reads afterwards (the player's own
// install, or none).
public sealed record ProviderUninstallResult(bool SignedOut, ProviderAccountWire Account);

public sealed record ProviderModelWire(string Slug, string DisplayName);

// A server the player runs: the saved address and model, and whether a key is saved (never the key itself);
// Shape and Grammar say what the endpoint was found to accept, null until probed.
public sealed record ProviderConfigResult([property: JsonPropertyName("url")] string Address, string Model, bool HasKey, string? Shape, bool? Grammar);

// Key null keeps the saved key, an empty string clears it.
public sealed record ProviderCheckParams([property: JsonPropertyName("url")] string Address, string? Key, string Model);

public sealed record ProviderCheckResult(ProviderStatusWire ProviderStatus, IReadOnlyList<ProviderModelWire> Models, ProviderConfigResult Config);

public sealed record EmptyResult;

public sealed record ArtDescriptionParams(int ThingHash, string Title, string Description, ArtPiece Piece, SupportedLanguage Language, bool KeepTitle);

public sealed record ArtDescriptionWireResult(int ThingHash, string Title, string Description);

public sealed record BookDescriptionParams(int ThingHash, string Title, string Description, BookFacts Book, SupportedLanguage Language);

public sealed record BookDescriptionWireResult(int ThingHash, string Title, string Description);

// write_epitaph: LedgerPath and Chain travel together or not at all (no ledger: no death line).
public sealed record EpitaphParams(
    int Pawn,
    string Name,
    string? Gender,
    int? Age,
    string? Card,
    string? Died,
    string RestingPlace,
    string? LedgerPath,
    JsonElement? Chain,
    SupportedLanguage Language,
    IReadOnlyDictionary<string, string>? Names = null);

public sealed record EpitaphWireResult(int Pawn, string Text);

public sealed record RelicLegendParams(int Precept, RelicFacts Relic, IdeoFacts Ideo, SupportedLanguage Language);

public sealed record RelicLegendWireResult(int Precept, string Text);

// Chain is the JSON array [[timeline_id, up_to_seq], ...] that TimelineChain.Json holds, passed through as is. Names
// maps each placeholder key the rows the server reads may hold to its current name (NameTokens); a key it lacks is
// rendered with the name the placeholder stored.
public sealed record ConsolidateParams(
    string LedgerPath,
    JsonElement Chain,
    int Pawn,
    long SinceSeq,
    long ThroughSeq,
    int MaxEvents,
    long NowTick,
    string Name,
    int Age,
    string? Gender,
    IReadOnlyList<string> Traits,
    int Mood,
    SupportedLanguage Language,
    bool Rebuild,
    IReadOnlyDictionary<string, string>? Names = null);

public sealed record ConsolidateWireResult(int Pawn, long ThroughSeq, IReadOnlyList<ScoredEvent> Events, string Memory);

public sealed record WriteOriginResult(string Text);

// split_origin's result: Adulthood is null for a pawn that is not an adult; Openness one word ("open", "close",
// "private") per sentence sent, in order (null from a server that judged none).
public sealed record SplitOriginResult(string Childhood, string? Adulthood, IReadOnlyList<string>? Openness = null);

// A persona phrase on the wire: its text and its openness word (null: not judged).
public sealed record PersonaPhraseWire(string Text, string? Openness = null);

// write_persona's result, and the persona write_saga is sent (without its secret).
public sealed record PersonaWire(string Temperament, string Speech, string Outlook, IReadOnlyList<PersonaPhraseWire> Wants, IReadOnlyList<PersonaPhraseWire> Fears,
    PersonaPhraseWire Habit, string? Secret = null);

public sealed record SagaEntryWire(long Tick, string Text);

// The profile jobs' params open with the pawn's facts (the consolidate shape without the mood, plus adult and
// born_in_colony).
// Encounter is omitted when the pawn has no encounter row (a pawn born in the colony); MadeInColony is true for a pawn
// the colony made rather than met.
public sealed record WriteOriginParams(string Name, int Age, string? Gender, IReadOnlyList<string> Traits, bool Adult, bool BornInColony, string Draft, SupportedLanguage Language, string? Encounter = null, bool MadeInColony = false);

// Sentences are the origin's (TopicText.Sentences), which the reply judges one by one.
public sealed record SplitOriginParams(string Name, int Age, string? Gender, IReadOnlyList<string> Traits, bool Adult, bool BornInColony, string Origin, SupportedLanguage Language,
    IReadOnlyList<string> Sentences);

public sealed record WritePersonaParams(string Name, int Age, string? Gender, IReadOnlyList<string> Traits, bool Adult, bool BornInColony, string Origin, SupportedLanguage Language);

public sealed record WriteSagaParams(
    string Name,
    int Age,
    string? Gender,
    IReadOnlyList<string> Traits,
    bool Adult,
    bool BornInColony,
    string LedgerPath,
    JsonElement Chain,
    int Pawn,
    long EventSeq,
    long NowTick,
    string Origin,
    PersonaWire Persona,
    IReadOnlyList<SagaEntryWire> Entries,
    int MaxEntries,
    SupportedLanguage Language,
    IReadOnlyDictionary<string, string>? Names = null);

public sealed record WriteSagaResult(string Text, int? Retire);

// translate_texts: Kind is the text's wire kind (TranslationKinds.WireName), Source the language it was written in
// when the row recorded one (omitted otherwise).
public sealed record TranslateTextWire(string Key, string Text, string Kind, SupportedLanguage? Source = null);

public sealed record TranslateTextsParams(string Name, IReadOnlyList<TranslateTextWire> Texts, SupportedLanguage Language, IReadOnlyDictionary<string, string>? Names = null);

public sealed record TranslatedTextWire(string Key, string Text);

public sealed record TranslateTextsResult(IReadOnlyList<TranslatedTextWire> Texts);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(CancelParams))]
[JsonSerializable(typeof(HelloParams))]
[JsonSerializable(typeof(HelloResult))]
[JsonSerializable(typeof(PingResult))]
[JsonSerializable(typeof(EmptyResult))]
[JsonSerializable(typeof(ArtDescriptionParams))]
[JsonSerializable(typeof(ArtDescriptionWireResult))]
[JsonSerializable(typeof(BookDescriptionParams))]
[JsonSerializable(typeof(BookDescriptionWireResult))]
[JsonSerializable(typeof(EpitaphParams))]
[JsonSerializable(typeof(EpitaphWireResult))]
[JsonSerializable(typeof(RelicLegendParams))]
[JsonSerializable(typeof(RelicLegendWireResult))]
[JsonSerializable(typeof(ConsolidateParams))]
[JsonSerializable(typeof(ConsolidateWireResult))]
[JsonSerializable(typeof(WriteOriginParams))]
[JsonSerializable(typeof(WriteOriginResult))]
[JsonSerializable(typeof(SplitOriginParams))]
[JsonSerializable(typeof(SplitOriginResult))]
[JsonSerializable(typeof(WritePersonaParams))]
[JsonSerializable(typeof(PersonaWire))]
[JsonSerializable(typeof(WriteSagaParams))]
[JsonSerializable(typeof(WriteSagaResult))]
[JsonSerializable(typeof(TranslateTextsParams))]
[JsonSerializable(typeof(TranslateTextsResult))]
[JsonSerializable(typeof(ConverseParams))]
[JsonSerializable(typeof(ConverseWireResult))]
[JsonSerializable(typeof(ProviderStatusWire))]
[JsonSerializable(typeof(ProviderAccountWire))]
[JsonSerializable(typeof(ProviderLoginResult))]
[JsonSerializable(typeof(LoginIdParams))]
[JsonSerializable(typeof(ProviderNameParams))]
[JsonSerializable(typeof(ProviderLoginStatusResult))]
[JsonSerializable(typeof(ProviderLogoutResult))]
[JsonSerializable(typeof(ProviderInstallParams))]
[JsonSerializable(typeof(ProviderInstallStatusResult))]
[JsonSerializable(typeof(ProviderUninstallResult))]
[JsonSerializable(typeof(ProviderConfigResult))]
[JsonSerializable(typeof(ProviderCheckParams))]
[JsonSerializable(typeof(ProviderCheckResult))]
public sealed partial class RpcJsonContext : JsonSerializerContext;
