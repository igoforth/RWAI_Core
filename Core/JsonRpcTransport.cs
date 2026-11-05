using System.Diagnostics;
using System.Net.Sockets;
using System.Text.Json;
using AICore.Diagnostics;

namespace AICore;

// The mod's side of the server protocol: connect (retrying while the server is still starting),
// shake hands, forward jobs, keep a heartbeat going, and ask the server to shut down.
public sealed class JsonRpcTransport(RpcEndpoint endpoint, string clientVersion, JsonRpcTransport.Options? options = null) : IJobTransport, IProviderServer
{
    public const int ProtocolVersion = 1;

    public sealed record Options(TimeSpan ConnectTimeout, TimeSpan ConnectRetry, TimeSpan HeartbeatInterval, TimeSpan RequestTimeout)
    {
        public static Options Default { get; } = new(TimeSpan.FromSeconds(30), TimeSpan.FromMilliseconds(500), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10));
    }

    private readonly Options _options = options ?? Options.Default;
    private readonly Lock _gate = new();
    private JsonRpcConnection? _connection;
    private CancellationTokenSource? _heartbeat;
    private bool _ready;

    public RpcEndpoint Endpoint { get; } = endpoint;

    public HelloResult? Server { get; private set; }

    public bool IsConnected => _connection?.IsOpen == true;

    // How many jobs the server answers at once, from its hello; 1 before the handshake and from a server that
    // does not say.
    public int MaxConcurrentJobs => Math.Max(1, Server?.MaxConcurrentJobs ?? 1);

    // True once the server reports llamafile healthy; jobs sent before that wait on the server side.
    public bool Ready
    {
        get => _ready;
        private set
        {
            if (_ready == value) return;
            _ready = value;
            ReadyChanged?.Invoke(value);
        }
    }

    // Called on the thread pool whenever Ready flips.
    public Action<bool>? ReadyChanged { get; set; }

    // The provider's account and usage as the last hello or heartbeat reported it; null before the handshake.
    public ProviderStatusWire? Provider { get; private set; }

    // Called on the thread pool with each heartbeat's provider status.
    public Action<ProviderStatusWire>? ProviderChanged { get; set; }

    // Called on the thread pool with the hosted providers' records on disk, as the handshake reported them.
    public Action<IReadOnlyDictionary<string, ProviderAccountWire>>? AccountsReported { get; set; }

    // Called once when the connection is lost outside of DisconnectAsync.
    public Action<Exception>? Faulted { get; set; }

#pragma warning disable CA2000 // the connection is disposed in the finally unless ownership passed to the transport; the analyzer does not follow awaited DisposeAsync
    public async Task ConnectAsync(CancellationToken token)
    {
        if (IsConnected) return;

        using var span = DevLog.Provider.Operation($"{Endpoint}");
        JsonRpcConnection? connection = await ConnectWithRetryAsync(token).ConfigureAwait(false);
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(_options.RequestTimeout);
            var hello = await connection.InvokeAsync(
                "hello",
                new HelloParams(ProtocolVersion, clientVersion),
                RpcJsonContext.Default.HelloParams,
                RpcJsonContext.Default.HelloResult,
                timeout.Token).ConfigureAwait(false);
            if (hello.ProtocolVersion != ProtocolVersion)
                throw new JsonRpcException(-32602, $"server speaks protocol {hello.ProtocolVersion}, this client speaks {ProtocolVersion}");

            var heartbeat = new CancellationTokenSource();
            var live = connection;
            lock (_gate)
            {
                _connection = live;
                Server = hello;
                _heartbeat = heartbeat;
            }
            connection = null; // owned by the transport now
            _ = Task.Run(() => HeartbeatAsync(live, heartbeat.Token), CancellationToken.None);
            PublishProvider(hello.ProviderStatus);
            if (hello.Accounts is { } accounts) AccountsReported?.Invoke(accounts);
            Ready = hello.Ready;
            _ = span.Return(hello);
        }
        catch (Exception ex) when (span.Fail(ex))
        {
            throw;
        }
        finally
        {
            if (connection is not null)
                await connection.DisposeAsync().ConfigureAwait(false);
        }
    }

#pragma warning restore CA2000

    // The server binds its socket a moment after launch; keep trying until it does or the timeout passes.
    private async Task<JsonRpcConnection> ConnectWithRetryAsync(CancellationToken token)
    {
        var deadline = Stopwatch.StartNew();
        while (true)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                return await JsonRpcConnection.ConnectAsync(Endpoint, token).ConfigureAwait(false);
            }
            catch (SocketException) when (deadline.Elapsed < _options.ConnectTimeout)
            {
                await Task.Delay(_options.ConnectRetry, token).ConfigureAwait(false);
            }
        }
    }

    public async Task DisconnectAsync()
    {
        JsonRpcConnection? connection;
        CancellationTokenSource? heartbeat;
        lock (_gate)
        {
            connection = _connection;
            heartbeat = _heartbeat;
            _connection = null;
            _heartbeat = null;
            Server = null;
        }
        Ready = false;
        if (heartbeat is not null)
        {
            await heartbeat.CancelAsync().ConfigureAwait(false);
            heartbeat.Dispose();
        }
        if (connection is not null)
            await connection.DisposeAsync().ConfigureAwait(false);
    }

    public async Task<JobResponse> SendAsync(JobRequest request, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(request);
        var connection = _connection ?? throw new InvalidOperationException("transport is not connected");
        var clock = Stopwatch.StartNew();
        using var span = DevLog.Provider.Operation($"job {request.JobId} {request.Job.GetType().Name}");

        try
        {
            JobResult result = request.Job switch
            {
                Job.ArtDescription art => await SendAsync(connection, art, request.Language, token).ConfigureAwait(false),
                Job.BookDescription book => await SendAsync(connection, book, request.Language, token).ConfigureAwait(false),
                Job.Epitaph epitaph => await SendAsync(connection, epitaph, request.Language, token).ConfigureAwait(false),
                Job.RelicLegend legend => await SendAsync(connection, legend, request.Language, token).ConfigureAwait(false),
                Job.Consolidation consolidation => await SendAsync(connection, consolidation, request.Language, token).ConfigureAwait(false),
                Job.Origin origin => await SendAsync(connection, origin, request.Language, token).ConfigureAwait(false),
                Job.OriginSplit split => await SendAsync(connection, split, request.Language, token).ConfigureAwait(false),
                Job.Persona persona => await SendAsync(connection, persona, request.Language, token).ConfigureAwait(false),
                Job.Saga saga => await SendAsync(connection, saga, request.Language, token).ConfigureAwait(false),
                Job.Conversation conversation => await SendAsync(connection, conversation, request.Language, token).ConfigureAwait(false),
                Job.Translation translation => await SendAsync(connection, translation, request.Language, token).ConfigureAwait(false),
                _ => throw new ArgumentOutOfRangeException(nameof(request), $"no RPC method for {request.Job.GetType().Name}"),
            };
            return span.Return(new JobResponse(request.JobId, clock.Elapsed, request.Language, result));
        }
        catch (Exception ex) when (span.Fail(ex))
        {
            throw;
        }
    }

    private static async Task<JobResult.ArtDescription> SendAsync(JsonRpcConnection connection, Job.ArtDescription job, SupportedLanguage language, CancellationToken token)
    {
        var wire = await connection.InvokeAsync(
            "art_description",
            new ArtDescriptionParams(job.ThingHash, job.Title, job.Description, job.Piece, language, job.KeepTitle),
            RpcJsonContext.Default.ArtDescriptionParams,
            RpcJsonContext.Default.ArtDescriptionWireResult,
            token).ConfigureAwait(false);
        return new JobResult.ArtDescription(wire.ThingHash, wire.Title, wire.Description);
    }

    private static async Task<JobResult.BookDescription> SendAsync(JsonRpcConnection connection, Job.BookDescription job, SupportedLanguage language, CancellationToken token)
    {
        var wire = await connection.InvokeAsync(
            "describe_book",
            new BookDescriptionParams(job.ThingHash, job.Title, job.Description, job.Book, language),
            RpcJsonContext.Default.BookDescriptionParams,
            RpcJsonContext.Default.BookDescriptionWireResult,
            token).ConfigureAwait(false);
        return new JobResult.BookDescription(wire.ThingHash, wire.Title, wire.Description);
    }

    private static async Task<JobResult.Epitaph> SendAsync(JsonRpcConnection connection, Job.Epitaph job, SupportedLanguage language, CancellationToken token)
    {
        using var chain = job.LedgerPath is not null && job.Chain is { } timeline ? JsonDocument.Parse(timeline.Json) : null;
        var facts = job.Facts;
        var wire = await connection.InvokeAsync(
            "write_epitaph",
            new EpitaphParams(job.Pawn, facts.Name, facts.Gender, facts.Age, facts.Card, facts.Died, facts.RestingPlace,
                chain is null ? null : job.LedgerPath, chain?.RootElement.Clone(), language, job.Names),
            RpcJsonContext.Default.EpitaphParams,
            RpcJsonContext.Default.EpitaphWireResult,
            token).ConfigureAwait(false);
        return new JobResult.Epitaph(wire.Pawn, wire.Text ?? "");
    }

    private static async Task<JobResult.RelicLegend> SendAsync(JsonRpcConnection connection, Job.RelicLegend job, SupportedLanguage language, CancellationToken token)
    {
        var wire = await connection.InvokeAsync(
            "write_relic_legend",
            new RelicLegendParams(job.Precept, job.Relic, job.Ideo, language),
            RpcJsonContext.Default.RelicLegendParams,
            RpcJsonContext.Default.RelicLegendWireResult,
            token).ConfigureAwait(false);
        return new JobResult.RelicLegend(wire.Precept, wire.Text ?? "");
    }

    private static async Task<JobResult.Consolidation> SendAsync(JsonRpcConnection connection, Job.Consolidation job, SupportedLanguage language, CancellationToken token)
    {
        using var chain = JsonDocument.Parse(job.Chain.Json);
        var wire = await connection.InvokeAsync(
            "consolidate",
            new ConsolidateParams(job.LedgerPath, chain.RootElement.Clone(), job.Pawn, job.SinceSeq, job.ThroughSeq, job.MaxEvents, job.NowTick,
                job.Facts.Name, job.Facts.Age, job.Facts.Gender, job.Facts.Traits, job.Facts.Mood, language, job.Rebuild, job.Names),
            RpcJsonContext.Default.ConsolidateParams,
            RpcJsonContext.Default.ConsolidateWireResult,
            token).ConfigureAwait(false);
        return new JobResult.Consolidation(wire.Pawn, wire.ThroughSeq, wire.Events ?? [], wire.Memory ?? "");
    }

    private static async Task<JobResult.Origin> SendAsync(JsonRpcConnection connection, Job.Origin job, SupportedLanguage language, CancellationToken token)
    {
        var facts = job.Facts;
        var wire = await connection.InvokeAsync(
            "write_origin",
            new WriteOriginParams(facts.Name, facts.Age, facts.Gender, facts.Traits, facts.Adult, facts.BornInColony, job.Draft, language, job.Encounter, job.MadeInColony),
            RpcJsonContext.Default.WriteOriginParams,
            RpcJsonContext.Default.WriteOriginResult,
            token).ConfigureAwait(false);
        return new JobResult.Origin(job.Pawn, wire.Text ?? "");
    }

    private static async Task<JobResult.OriginSplit> SendAsync(JsonRpcConnection connection, Job.OriginSplit job, SupportedLanguage language, CancellationToken token)
    {
        var facts = job.Facts;
        // an origin of more sentences than the split judges (a player's list of short ones) goes unjudged rather than refused
        var split = Conversations.TopicText.Sentences(job.Text);
        IReadOnlyList<string> sentences = split.Count <= Profiles.ProfileOpenness.MaxJudgedSentences ? split : [];
        var wire = await connection.InvokeAsync(
            "split_origin",
            new SplitOriginParams(facts.Name, facts.Age, facts.Gender, facts.Traits, facts.Adult, facts.BornInColony, job.Text, language, sentences),
            RpcJsonContext.Default.SplitOriginParams,
            RpcJsonContext.Default.SplitOriginResult,
            token).ConfigureAwait(false);
        return new JobResult.OriginSplit(job.Pawn, wire.Childhood ?? "", wire.Adulthood, SentenceOpenness(wire.Openness, sentences.Count));
    }

    private static async Task<JobResult.Persona> SendAsync(JsonRpcConnection connection, Job.Persona job, SupportedLanguage language, CancellationToken token)
    {
        var facts = job.Facts;
        var wire = await connection.InvokeAsync(
            "write_persona",
            new WritePersonaParams(facts.Name, facts.Age, facts.Gender, facts.Traits, facts.Adult, facts.BornInColony, job.Background, language),
            RpcJsonContext.Default.WritePersonaParams,
            RpcJsonContext.Default.PersonaWire,
            token).ConfigureAwait(false);
        return new JobResult.Persona(job.Pawn, new Profiles.Persona(wire.Temperament ?? "", wire.Speech ?? "", wire.Outlook ?? "",
            Phrases(wire.Wants), Phrases(wire.Fears), Phrase(wire.Habit), wire.Secret ?? ""));
    }

    // The split's words when there is exactly one known word per sentence sent, else null (the per-kind rule).
    internal static IReadOnlyList<Ledger.MemoryOpenness>? SentenceOpenness(IReadOnlyList<string>? words, int sentences)
    {
        if (words is null || sentences == 0 || words.Count != sentences) return null;
        var parsed = words.Select(Ledger.MemoryOpennessRules.Parse).ToList();
        return parsed.TrueForAll(o => o is not null) ? [.. parsed.Select(o => o!.Value)] : null;
    }

    private static Profiles.EquatableList<Profiles.PersonaPhrase> Phrases(IReadOnlyList<PersonaPhraseWire>? wire) =>
        new((wire ?? []).Where(p => p is not null).Select(Phrase));

    private static Profiles.PersonaPhrase Phrase(PersonaPhraseWire? wire) =>
        new(wire?.Text ?? "", Ledger.MemoryOpennessRules.Parse(wire?.Openness));

    private static PersonaPhraseWire Wire(Profiles.PersonaPhrase phrase) =>
        new(phrase.Text, phrase.Openness is { } openness ? Ledger.MemoryOpennessRules.Word(openness) : null);

    private static async Task<JobResult.Saga> SendAsync(JsonRpcConnection connection, Job.Saga job, SupportedLanguage language, CancellationToken token)
    {
        var facts = job.Facts;
        var persona = job.Character;
        using var chain = JsonDocument.Parse(job.Chain.Json);
        var wire = await connection.InvokeAsync(
            "write_saga",
            new WriteSagaParams(facts.Name, facts.Age, facts.Gender, facts.Traits, facts.Adult, facts.BornInColony,
                job.LedgerPath, chain.RootElement.Clone(), job.Pawn, job.EventSeq, job.NowTick,
                job.Background,
                new PersonaWire(persona.Temperament, persona.Speech, persona.Outlook, [.. persona.Wants.Select(Wire)], [.. persona.Fears.Select(Wire)], Wire(persona.Habit)),
                [.. job.Entries.Select(e => new SagaEntryWire(e.Tick, e.Text))], job.MaxEntries, language, job.Names),
            RpcJsonContext.Default.WriteSagaParams,
            RpcJsonContext.Default.WriteSagaResult,
            token).ConfigureAwait(false);
        return new JobResult.Saga(job.Pawn, job.EventSeq, wire.Text ?? "", wire.Retire);
    }

    private static async Task<JobResult.Conversation> SendAsync(JsonRpcConnection connection, Job.Conversation job, SupportedLanguage language, CancellationToken token)
    {
        var wire = await connection.InvokeAsync(
            ConverseWire.Method,
            ConverseWire.Params(job, language),
            RpcJsonContext.Default.ConverseParams,
            RpcJsonContext.Default.ConverseWireResult,
            token).ConfigureAwait(false);
        return ConverseWire.Result(job, wire);
    }

    private static async Task<JobResult.Translation> SendAsync(JsonRpcConnection connection, Job.Translation job, SupportedLanguage language, CancellationToken token)
    {
        var wire = await connection.InvokeAsync(
            "translate_texts",
            new TranslateTextsParams(job.Name, [.. job.Texts.Select(t => new TranslateTextWire(t.Key, t.Text, Profiles.TranslationKinds.WireName(t.Kind), t.Source))], language, job.Names),
            RpcJsonContext.Default.TranslateTextsParams,
            RpcJsonContext.Default.TranslateTextsResult,
            token).ConfigureAwait(false);
        var texts = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var text in wire.Texts ?? [])
        {
            if (text?.Key is { } key && text.Text is { } translated) texts[key] = translated;
        }
        return new JobResult.Translation(job.Pawn, texts);
    }

    // Asks the server to exit on its own; the caller still owns the process and falls back to signals.
    public async Task<bool> ShutdownServerAsync(TimeSpan timeout)
    {
        var connection = _connection;
        if (connection is null || !connection.IsOpen) return false;
        using var span = DevLog.Provider.Operation($"{timeout}");
        try
        {
            using var cts = new CancellationTokenSource(timeout);
            _ = await connection.InvokeAsync("shutdown", (EmptyResult?)null, RpcJsonContext.Default.EmptyResult, RpcJsonContext.Default.EmptyResult, cts.Token).ConfigureAwait(false);
            return span.Return(true);
        }
        catch (Exception ex) when (ex is OperationCanceledException or JsonRpcException or IOException or InvalidOperationException)
        {
            _ = span.Fail(ex);
            return false;
        }
    }

    // The provider's account: begin a sign-in (the URL goes to the browser), poll it, cancel it, sign out, and list
    // the account's models. Each is one request on the live connection; a lost connection surfaces as the usual
    // JsonRpcException or IOException.
    public Task<ProviderStatusWire> ProviderStatusAsync(CancellationToken token) =>
        Live().InvokeAsync("provider_status", (EmptyResult?)null, RpcJsonContext.Default.EmptyResult, RpcJsonContext.Default.ProviderStatusWire, token);

    // One hosted provider's record, read by the server as hello's accounts are, whatever provider it runs.
    public Task<ProviderAccountWire> ProviderAccountAsync(string provider, CancellationToken token) =>
        Live().InvokeAsync("provider_status", new ProviderNameParams(provider), RpcJsonContext.Default.ProviderNameParams, RpcJsonContext.Default.ProviderAccountWire, token);

    public Task<ProviderLoginResult> ProviderLoginAsync(CancellationToken token) =>
        Live().InvokeAsync("provider_login", (EmptyResult?)null, RpcJsonContext.Default.EmptyResult, RpcJsonContext.Default.ProviderLoginResult, token);

    public Task<ProviderLoginStatusResult> ProviderLoginStatusAsync(string loginId, CancellationToken token) =>
        Live().InvokeAsync("provider_login_status", new LoginIdParams(loginId), RpcJsonContext.Default.LoginIdParams, RpcJsonContext.Default.ProviderLoginStatusResult, token);

    public Task<EmptyResult> ProviderLoginCancelAsync(string loginId, CancellationToken token) =>
        Live().InvokeAsync("provider_login_cancel", new LoginIdParams(loginId), RpcJsonContext.Default.LoginIdParams, RpcJsonContext.Default.EmptyResult, token);

    public Task<ProviderLogoutResult> ProviderLogoutAsync(CancellationToken token) =>
        Live().InvokeAsync("provider_logout", (EmptyResult?)null, RpcJsonContext.Default.EmptyResult, RpcJsonContext.Default.ProviderLogoutResult, token);

    // A provider that is a program on the player's machine (Claude Code): install it for them, or update it, and
    // poll the install.
    public Task<ProviderInstallStatusResult> ProviderInstallAsync(bool update, CancellationToken token) =>
        Live().InvokeAsync("provider_install", new ProviderInstallParams(update), RpcJsonContext.Default.ProviderInstallParams, RpcJsonContext.Default.ProviderInstallStatusResult, token);

    public Task<ProviderInstallStatusResult> ProviderInstallStatusAsync(CancellationToken token) =>
        Live().InvokeAsync("provider_install_status", (EmptyResult?)null, RpcJsonContext.Default.EmptyResult, RpcJsonContext.Default.ProviderInstallStatusResult, token);

    // Uninstall the copy of Claude Code the server installed, and its sign-in; any provider's server does it.
    public Task<ProviderUninstallResult> ProviderUninstallAsync(CancellationToken token) =>
        Live().InvokeAsync("provider_uninstall", (EmptyResult?)null, RpcJsonContext.Default.EmptyResult, RpcJsonContext.Default.ProviderUninstallResult, token);

    // A server the player runs: read the saved address and model, and save new ones while checking the endpoint.
    public Task<ProviderConfigResult> ProviderConfigAsync(CancellationToken token) =>
        Live().InvokeAsync("provider_config", (EmptyResult?)null, RpcJsonContext.Default.EmptyResult, RpcJsonContext.Default.ProviderConfigResult, token);

    public Task<ProviderCheckResult> ProviderCheckAsync(ProviderCheckParams parameters, CancellationToken token) =>
        Live().InvokeAsync("provider_check", parameters, RpcJsonContext.Default.ProviderCheckParams, RpcJsonContext.Default.ProviderCheckResult, token);

    private JsonRpcConnection Live() => _connection ?? throw new InvalidOperationException("transport is not connected");

    private void PublishProvider(ProviderStatusWire? status)
    {
        if (status is null) return;
        Provider = status;
        ProviderChanged?.Invoke(status);
    }

    private async Task HeartbeatAsync(JsonRpcConnection connection, CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                await Task.Delay(_options.HeartbeatInterval, token).ConfigureAwait(false);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(_options.RequestTimeout);
                var ping = await connection.InvokeAsync("ping", (EmptyResult?)null, RpcJsonContext.Default.EmptyResult, RpcJsonContext.Default.PingResult, timeout.Token).ConfigureAwait(false);
                PublishProvider(ping.ProviderStatus);
                Ready = ping.Ready;
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // disconnecting
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or JsonRpcException or InvalidOperationException or ObjectDisposedException)
        {
            await FaultAsync(connection, ex).ConfigureAwait(false);
        }
    }

    private async Task FaultAsync(JsonRpcConnection connection, Exception cause)
    {
        bool mine;
        lock (_gate)
        {
            mine = ReferenceEquals(_connection, connection);
            if (mine)
            {
                _connection = null;
                _heartbeat?.Dispose();
                _heartbeat = null;
                Server = null;
            }
        }
        if (!mine) return;
        Ready = false;
        await connection.DisposeAsync().ConfigureAwait(false);
        Faulted?.Invoke(cause);
    }

    public async ValueTask DisposeAsync() => await DisconnectAsync().ConfigureAwait(false);
}

// The account calls a settings UI makes on the running server, as one seam so the account logic can be driven by a
// fake in tests: the connection and the provider status it last reported, then one request per call.
public interface IProviderServer
{
    bool IsConnected { get; }

    ProviderStatusWire? Provider { get; }

    Task<ProviderAccountWire> ProviderAccountAsync(string provider, CancellationToken token);

    Task<ProviderLoginResult> ProviderLoginAsync(CancellationToken token);

    Task<ProviderLoginStatusResult> ProviderLoginStatusAsync(string loginId, CancellationToken token);

    Task<EmptyResult> ProviderLoginCancelAsync(string loginId, CancellationToken token);

    Task<ProviderLogoutResult> ProviderLogoutAsync(CancellationToken token);

    Task<ProviderInstallStatusResult> ProviderInstallAsync(bool update, CancellationToken token);

    Task<ProviderInstallStatusResult> ProviderInstallStatusAsync(CancellationToken token);

    Task<ProviderUninstallResult> ProviderUninstallAsync(CancellationToken token);
}
