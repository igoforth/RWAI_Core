namespace AICore.Tests;

public class JsonRpcTransportTests
{
    private static readonly JsonRpcTransport.Options Fast = new(
        ConnectTimeout: TimeSpan.FromSeconds(5),
        ConnectRetry: TimeSpan.FromMilliseconds(50),
        HeartbeatInterval: TimeSpan.FromMilliseconds(100),
        RequestTimeout: TimeSpan.FromSeconds(5));

    private static JobRequest ArtJob(int hash = 7) =>
        new(3, DateTime.UtcNow, SupportedLanguage.German, new Job.ArtDescription(hash, TestArt.Piece, "Untitled", "Plain"));

    [Fact]
    public async Task Connect_shakes_hands_and_reports_the_server()
    {
        await using var server = FakeRpcServer.Start(r => FakeRpcServer.Standard(r));
        await using var transport = new JsonRpcTransport(server.Endpoint, "1.2.3", Fast);

        await transport.ConnectAsync(CancellationToken.None);

        Assert.True(transport.IsConnected);
        Assert.True(transport.Ready);
        Assert.Equal("9.9.9", transport.Server!.ServerVersion);
        var hello = Assert.Single(server.Requests, r => r.Method == "hello");
        Assert.Equal(1, hello.Params!.Value.GetProperty("protocol_version").GetInt32());
        Assert.Equal("1.2.3", hello.Params.Value.GetProperty("client_version").GetString());
    }

    [Fact]
    public async Task The_job_concurrency_comes_from_hello_and_is_one_without_it()
    {
        await using var server = FakeRpcServer.Start(r => r.Method == "hello"
            ? Task.FromResult(FakeRpcServer.Json(new { protocol_version = 1, server_version = "9.9.9", ready = true, model = "", provider = "claude_cli", max_concurrent_jobs = 2 }))
            : FakeRpcServer.Standard(r));
        await using var transport = new JsonRpcTransport(server.Endpoint, "1", Fast);
        Assert.Equal(1, transport.MaxConcurrentJobs);

        await transport.ConnectAsync(CancellationToken.None);
        Assert.Equal(2, transport.MaxConcurrentJobs);
        await using var client = new JobClient { Transport = transport };
        Assert.Equal(2, client.MaxConcurrentJobs);

        await transport.DisconnectAsync();
        Assert.Equal(1, transport.MaxConcurrentJobs);

        await using var older = FakeRpcServer.Start(r => FakeRpcServer.Standard(r));
        await using var plain = new JsonRpcTransport(older.Endpoint, "1", Fast);
        await plain.ConnectAsync(CancellationToken.None);
        Assert.Equal(1, plain.MaxConcurrentJobs);
    }

    [Fact]
    public async Task Connect_keeps_retrying_until_the_server_listens()
    {
        var endpoint = FakeRpcServer.FreeEndpoint();
        await using var transport = new JsonRpcTransport(endpoint, "1", Fast);
        var connecting = transport.ConnectAsync(CancellationToken.None);
        await Task.Delay(200);
        Assert.False(connecting.IsCompleted);

        await using var server = FakeRpcServer.Start(r => FakeRpcServer.Standard(r), endpoint.Port);
        await connecting;
        Assert.True(transport.IsConnected);
    }

    [Fact]
    public async Task Connect_fails_on_protocol_mismatch_and_leaves_nothing_open()
    {
        await using var server = FakeRpcServer.Start(_ => Task.FromResult(FakeRpcServer.Json(new { protocol_version = 2, server_version = "x", ready = true, model = "" })));
        await using var transport = new JsonRpcTransport(server.Endpoint, "1", Fast);

        var ex = await Assert.ThrowsAsync<JsonRpcException>(() => transport.ConnectAsync(CancellationToken.None));
        Assert.Contains("protocol 2", ex.Message, StringComparison.Ordinal);
        Assert.False(transport.IsConnected);
    }

    [Fact]
    public async Task Send_maps_the_job_contract_onto_the_wire_and_back()
    {
        await using var server = FakeRpcServer.Start(r => FakeRpcServer.Standard(r));
        await using var transport = new JsonRpcTransport(server.Endpoint, "1", Fast);
        await transport.ConnectAsync(CancellationToken.None);

        var response = await transport.SendAsync(ArtJob(42), CancellationToken.None);

        Assert.Equal(3u, response.JobId);
        Assert.Equal(SupportedLanguage.German, response.Language);
        Assert.True(response.Duration > TimeSpan.Zero);
        var art = Assert.IsType<JobResult.ArtDescription>(response.Result);
        Assert.Equal(42, art.ThingHash);
        Assert.Equal("Named", art.Title);
        Assert.Equal("Story in language 10", art.Description);
        var wire = Assert.Single(server.Requests, r => r.Method == "art_description").Params!.Value;
        Assert.Equal("Untitled", wire.GetProperty("title").GetString());
        Assert.Equal("Ana getting hypothermia", wire.GetProperty("piece").GetProperty("tale").GetProperty("what").GetString());
        Assert.False(wire.TryGetProperty("xml_def", out _));
    }

    [Fact]
    public async Task The_artist_and_a_kept_title_travel_on_the_wire()
    {
        await using var server = FakeRpcServer.Start(r => FakeRpcServer.Standard(r));
        await using var transport = new JsonRpcTransport(server.Endpoint, "1", Fast);
        await transport.ConnectAsync(CancellationToken.None);
        var piece = TestArt.Piece with { Author = new ArtAuthor("Ana Reed", "Ana Reed. Wants: a quiet workshop.") };

        _ = await transport.SendAsync(new JobRequest(4, DateTime.UtcNow, SupportedLanguage.English, new Job.ArtDescription(9, piece, "Ember of Gallows", "Plain", KeepTitle: true)), CancellationToken.None);
        _ = await transport.SendAsync(ArtJob(10), CancellationToken.None);

        var sent = server.Requests.Where(r => r.Method == "art_description").Select(r => r.Params!.Value).ToList();
        var author = sent[0].GetProperty("piece").GetProperty("author");
        Assert.Equal("Ana Reed", author.GetProperty("name").GetString());
        Assert.Equal("Ana Reed. Wants: a quiet workshop.", author.GetProperty("card").GetString());
        Assert.True(sent[0].GetProperty("keep_title").GetBoolean());
        // no maker leaves the author out, and the title is the model's to give
        Assert.False(sent[1].GetProperty("piece").TryGetProperty("author", out _));
        Assert.False(sent[1].GetProperty("keep_title").GetBoolean());
    }

    [Fact]
    public async Task The_one_who_lies_in_a_sarcophagus_travels_with_the_art_job()
    {
        await using var server = FakeRpcServer.Start(r => FakeRpcServer.Standard(r));
        await using var transport = new JsonRpcTransport(server.Endpoint, "1", Fast);
        await transport.ConnectAsync(CancellationToken.None);
        var piece = TestArt.Piece with { Deceased = new ArtDeceased("Ana Reed", "15th of Septober, 5500", null) };

        _ = await transport.SendAsync(new JobRequest(5, DateTime.UtcNow, SupportedLanguage.English, new Job.ArtDescription(11, piece, "Plate", "Plain")), CancellationToken.None);
        _ = await transport.SendAsync(ArtJob(12), CancellationToken.None);

        var sent = server.Requests.Where(r => r.Method == "art_description").Select(r => r.Params!.Value).ToList();
        var deceased = sent[0].GetProperty("piece").GetProperty("deceased");
        Assert.Equal("Ana Reed", deceased.GetProperty("name").GetString());
        Assert.Equal("15th of Septober, 5500", deceased.GetProperty("died").GetString());
        // a dead person without a story sends no card, and any other piece no deceased
        Assert.False(deceased.TryGetProperty("card", out _));
        Assert.False(sent[1].GetProperty("piece").TryGetProperty("deceased", out _));
    }

    [Fact]
    public async Task A_book_job_maps_onto_describe_book_and_back()
    {
        await using var server = FakeRpcServer.Start(r => FakeRpcServer.Standard(r));
        await using var transport = new JsonRpcTransport(server.Endpoint, "1", Fast);
        await transport.ConnectAsync(CancellationToken.None);

        var response = await transport.SendAsync(
            new JobRequest(6, DateTime.UtcNow, SupportedLanguage.French, new Job.BookDescription(13, TestBook.Facts, "Whispers of the Void", "A cracked leather tome.")),
            CancellationToken.None);

        var book = Assert.IsType<JobResult.BookDescription>(response.Result);
        Assert.Equal(13, book.ThingHash);
        Assert.Equal("Bound", book.Title);
        Assert.Equal("Blurb in language 9", book.Description);
        var wire = Assert.Single(server.Requests, r => r.Method == "describe_book").Params!.Value;
        Assert.Equal("Whispers of the Void", wire.GetProperty("title").GetString());
        Assert.Equal("A cracked leather tome.", wire.GetProperty("description").GetString());
        var facts = wire.GetProperty("book");
        Assert.Equal("tome", facts.GetProperty("kind").GetString());
        Assert.Equal("excellent", facts.GetProperty("quality").GetString());
        Assert.Equal(0, facts.GetProperty("skills").GetArrayLength());
        Assert.Equal("Void provocation", facts.GetProperty("anomaly")[0].GetString());
        Assert.Equal("2.5%", facts.GetProperty("mental_break").GetString());
        Assert.True(facts.GetProperty("quest").GetBoolean());
        Assert.False(facts.TryGetProperty("joy", out _));
    }

    [Fact]
    public async Task An_epitaph_job_sends_the_dead_and_where_to_read_the_death()
    {
        await using var server = FakeRpcServer.Start(r => FakeRpcServer.Standard(r));
        await using var transport = new JsonRpcTransport(server.Endpoint, "1", Fast);
        await transport.ConnectAsync(CancellationToken.None);
        var facts = new EpitaphFacts("Ana Reed", "female", 34, "Ana Reed. Wants: a quiet workshop.", "5th of Aprimay, 5501", "sarcophagus");

        var response = await transport.SendAsync(
            new JobRequest(7, DateTime.UtcNow, SupportedLanguage.English, new Job.Epitaph(7, facts, "/tmp/w.db", Ledger.TimelineChain.Only("t1"))),
            CancellationToken.None);
        _ = await transport.SendAsync(new JobRequest(8, DateTime.UtcNow, SupportedLanguage.English, new Job.Epitaph(8, facts with { Card = null, Age = null })), CancellationToken.None);

        var epitaph = Assert.IsType<JobResult.Epitaph>(response.Result);
        Assert.Equal(7, epitaph.Pawn);
        Assert.Equal("Here rests Ana Reed", epitaph.Text);
        var sent = server.Requests.Where(r => r.Method == "write_epitaph").Select(r => r.Params!.Value).ToList();
        Assert.Equal("sarcophagus", sent[0].GetProperty("resting_place").GetString());
        Assert.Equal(34, sent[0].GetProperty("age").GetInt32());
        Assert.Equal("/tmp/w.db", sent[0].GetProperty("ledger_path").GetString());
        Assert.Equal("t1", sent[0].GetProperty("chain")[0][0].GetString());
        // no ledger: neither path nor chain, and a missing fact is left out
        Assert.False(sent[1].TryGetProperty("ledger_path", out _));
        Assert.False(sent[1].TryGetProperty("chain", out _));
        Assert.False(sent[1].TryGetProperty("card", out _));
    }

    [Fact]
    public async Task A_relic_legend_job_sends_the_relic_and_its_faith()
    {
        await using var server = FakeRpcServer.Start(r => FakeRpcServer.Standard(r));
        await using var transport = new JsonRpcTransport(server.Endpoint, "1", Fast);
        await transport.ConnectAsync(CancellationToken.None);
        var ideo = new IdeoFacts("Ashvale", "Corunan", ["Flame keepers", "Ritualist"], [new DeityFacts("Oru", "god of hearths", "male")], "We keep the flame.");

        var response = await transport.SendAsync(
            new JobRequest(9, DateTime.UtcNow, SupportedLanguage.Korean, new Job.RelicLegend(12, new RelicFacts("Thorn of Ashvale", "dagger", null), ideo)),
            CancellationToken.None);

        var legend = Assert.IsType<JobResult.RelicLegend>(response.Result);
        Assert.Equal(12, legend.Precept);
        Assert.Equal("Legend in language 14", legend.Text);
        var wire = Assert.Single(server.Requests, r => r.Method == "write_relic_legend").Params!.Value;
        Assert.Equal("dagger", wire.GetProperty("relic").GetProperty("kind").GetString());
        Assert.False(wire.GetProperty("relic").TryGetProperty("material", out _));
        Assert.Equal("Ritualist", wire.GetProperty("ideo").GetProperty("memes")[1].GetString());
        Assert.Equal("god of hearths", wire.GetProperty("ideo").GetProperty("deities")[0].GetProperty("type").GetString());
        Assert.Equal("We keep the flame.", wire.GetProperty("ideo").GetProperty("description").GetString());
    }

    private static Task<string> ProfileServer(FakeRpcServer.Received request) => request.Method switch
    {
        "write_origin" => Task.FromResult(FakeRpcServer.Json(new { text = "Ana was raised by wolves." })),
        "split_origin" => Task.FromResult(FakeRpcServer.Json(new { childhood = "Ana was raised by wolves.", adulthood = (string?)null, openness = new[] { "close" } })),
        "write_persona" => Task.FromResult(FakeRpcServer.Json(new
        {
            temperament = "calm",
            speech = "terse",
            outlook = "wary",
            wants = new object[] { new { text = "a home", openness = "open" }, new { text = "her brother back" } },
            fears = new[] { new { text = "fire", openness = "private" } },
            habit = new { text = "whittles", openness = "close" },
            secret = "she ran from the fight at Karn",
        })),
        "write_saga" => Task.FromResult(FakeRpcServer.Json(new { text = "She held the gate.", retire = 2 })),
        "translate_texts" => Task.FromResult(FakeRpcServer.Json(new { texts = new[] { new { key = "origin", text = "Ana在芦苇丛中长大。" }, new { key = "speech", text = "简洁" } } })),
        _ => FakeRpcServer.Standard(request),
    };

    private static readonly ProfileFacts Facts = new("Ana", 14, "female", ["Tough"], Adult: false, BornInColony: true);

    [Fact]
    public async Task Profile_jobs_travel_in_the_wire_contract()
    {
        await using var server = FakeRpcServer.Start(ProfileServer);
        await using var transport = new JsonRpcTransport(server.Endpoint, "1", Fast);
        await transport.ConnectAsync(CancellationToken.None);

        var origin = Assert.IsType<JobResult.Origin>((await transport.SendAsync(new JobRequest(1, DateTime.UtcNow, SupportedLanguage.German, new Job.Origin(7, Facts, "Ana, called Ana, ...")), CancellationToken.None)).Result);
        Assert.Equal(new JobResult.Origin(7, "Ana was raised by wolves."), origin);
        var wire = Assert.Single(server.Requests, r => r.Method == "write_origin").Params!.Value;
        Assert.Equal("Ana", wire.GetProperty("name").GetString());
        Assert.Equal(14, wire.GetProperty("age").GetInt32());
        Assert.Equal("female", wire.GetProperty("gender").GetString());
        Assert.Equal("Tough", wire.GetProperty("traits")[0].GetString());
        Assert.False(wire.GetProperty("adult").GetBoolean());
        Assert.True(wire.GetProperty("born_in_colony").GetBoolean());
        Assert.Equal("Ana, called Ana, ...", wire.GetProperty("draft").GetString());
        Assert.Equal((int)SupportedLanguage.German, wire.GetProperty("language").GetInt32());
        Assert.False(wire.TryGetProperty("pawn", out _));
        Assert.False(wire.TryGetProperty("encounter", out _));

        const string Met = "where: a site, Bandit camp (boreal forest); how: raid (enemy), by the Iron Bloods, as a pirate gunner of the Iron Bloods";
        _ = await transport.SendAsync(new JobRequest(5, DateTime.UtcNow, SupportedLanguage.English, new Job.Origin(8, Facts, "Ana, called Ana, ...", Met)), CancellationToken.None);
        wire = server.Requests.Last(r => r.Method == "write_origin").Params!.Value;
        Assert.Equal(Met, wire.GetProperty("encounter").GetString());
        Assert.Equal("Ana, called Ana, ...", wire.GetProperty("draft").GetString());

        var split = Assert.IsType<JobResult.OriginSplit>((await transport.SendAsync(new JobRequest(2, DateTime.UtcNow, SupportedLanguage.English, new Job.OriginSplit(7, Facts, "Ana was raised by wolves.")), CancellationToken.None)).Result);
        Assert.Equal(("Ana was raised by wolves.", null), (split.Childhood, split.Adulthood));
        Assert.Equal([Ledger.MemoryOpenness.Close], split.Openness);
        wire = Assert.Single(server.Requests, r => r.Method == "split_origin").Params!.Value;
        Assert.Equal(["Ana was raised by wolves."], wire.GetProperty("sentences").EnumerateArray().Select(s => s.GetString()));
        Assert.Equal("Ana was raised by wolves.", wire.GetProperty("origin").GetString());
        Assert.False(wire.GetProperty("adult").GetBoolean());
        Assert.Equal("Ana", wire.GetProperty("name").GetString());

        var persona = Assert.IsType<JobResult.Persona>((await transport.SendAsync(new JobRequest(3, DateTime.UtcNow, SupportedLanguage.English, new Job.Persona(7, Facts, "Ana was raised by wolves.")), CancellationToken.None)).Result);
        Assert.Equal(new Profiles.Persona("calm", "terse", "wary",
            [new Profiles.PersonaPhrase("a home", Ledger.MemoryOpenness.Open), new Profiles.PersonaPhrase("her brother back")],
            [new Profiles.PersonaPhrase("fire", Ledger.MemoryOpenness.Private)],
            new Profiles.PersonaPhrase("whittles", Ledger.MemoryOpenness.Close),
            "she ran from the fight at Karn"), persona.Value);
        wire = Assert.Single(server.Requests, r => r.Method == "write_persona").Params!.Value;
        Assert.Equal("Ana was raised by wolves.", wire.GetProperty("origin").GetString());

        var chain = new Ledger.TimelineChain([("tl-b", long.MaxValue), ("tl-a", 30)]);
        var saga = new Job.Saga("/ledgers/w.db", chain, 7, 412, 90000, Facts, "Ana was raised by wolves and led a caravan.",
            PersonaOf.Plain("calm", "terse", "wary", "a home", "fire", "whittles", secret: "she ran from the fight at Karn"), [new Profiles.SagaEntry(100, "Came in winter.", 3)], 6);
        var sung = Assert.IsType<JobResult.Saga>((await transport.SendAsync(new JobRequest(4, DateTime.UtcNow, SupportedLanguage.English, saga), CancellationToken.None)).Result);
        Assert.Equal(new JobResult.Saga(7, 412, "She held the gate.", 2), sung);
        wire = Assert.Single(server.Requests, r => r.Method == "write_saga").Params!.Value;
        Assert.Equal("/ledgers/w.db", wire.GetProperty("ledger_path").GetString());
        Assert.Equal("tl-a", wire.GetProperty("chain")[1][0].GetString());
        Assert.Equal(7, wire.GetProperty("pawn").GetInt32());
        Assert.Equal(412, wire.GetProperty("event_seq").GetInt64());
        Assert.Equal(90000, wire.GetProperty("now_tick").GetInt64());
        Assert.Equal("Ana was raised by wolves and led a caravan.", wire.GetProperty("origin").GetString());
        Assert.Equal("whittles", wire.GetProperty("persona").GetProperty("habit").GetProperty("text").GetString());
        Assert.Equal("a home", wire.GetProperty("persona").GetProperty("wants")[0].GetProperty("text").GetString());
        // the secret is a conversation's alone
        Assert.False(wire.GetProperty("persona").TryGetProperty("secret", out _));
        Assert.False(wire.GetProperty("persona").TryGetProperty("source", out _));
        Assert.Equal(100, wire.GetProperty("entries")[0].GetProperty("tick").GetInt64());
        Assert.Equal("Came in winter.", wire.GetProperty("entries")[0].GetProperty("text").GetString());
        Assert.False(wire.GetProperty("entries")[0].TryGetProperty("event_seq", out _));
        Assert.Equal(6, wire.GetProperty("max_entries").GetInt32());
    }

    [Fact]
    public async Task A_translation_travels_in_the_wire_contract()
    {
        await using var server = FakeRpcServer.Start(ProfileServer);
        await using var transport = new JsonRpcTransport(server.Endpoint, "1", Fast);
        await transport.ConnectAsync(CancellationToken.None);

        var job = new Job.Translation(7, "Ana",
        [
            new Profiles.TranslationText("origin", "⟦pawn:7|Ana⟧ grew up among the reeds.", Profiles.TranslationKind.Origin, SupportedLanguage.English),
            new Profiles.TranslationText("speech", "terse", Profiles.TranslationKind.PersonaWord, null),
        ], new Dictionary<string, string>(StringComparer.Ordinal) { ["pawn:7"] = "Anabel" });
        var response = await transport.SendAsync(new JobRequest(9, DateTime.UtcNow, SupportedLanguage.ChineseSimplified, job), CancellationToken.None);

        var translated = Assert.IsType<JobResult.Translation>(response.Result);
        Assert.Equal(7, translated.Pawn);
        Assert.Equal("Ana在芦苇丛中长大。", translated.Texts["origin"]);
        Assert.Equal("简洁", translated.Texts["speech"]);
        var wire = Assert.Single(server.Requests, r => r.Method == "translate_texts").Params!.Value;
        Assert.Equal("Ana", wire.GetProperty("name").GetString());
        Assert.Equal((int)SupportedLanguage.ChineseSimplified, wire.GetProperty("language").GetInt32());
        Assert.Equal("Anabel", wire.GetProperty("names").GetProperty("pawn:7").GetString());
        var first = wire.GetProperty("texts")[0];
        Assert.Equal("origin", first.GetProperty("key").GetString());
        Assert.Equal("origin", first.GetProperty("kind").GetString());
        Assert.Equal("⟦pawn:7|Ana⟧ grew up among the reeds.", first.GetProperty("text").GetString());
        Assert.Equal((int)SupportedLanguage.English, first.GetProperty("source").GetInt32());
        var second = wire.GetProperty("texts")[1];
        Assert.Equal("persona_word", second.GetProperty("kind").GetString());
        Assert.False(second.TryGetProperty("source", out _));
        Assert.False(wire.TryGetProperty("pawn", out _));
    }

    [Fact]
    public async Task Ready_follows_the_heartbeat()
    {
        var ready = false;
        await using var server = FakeRpcServer.Start(r => FakeRpcServer.Standard(r, ready));
        await using var transport = new JsonRpcTransport(server.Endpoint, "1", Fast);
        var observed = new List<bool>();
        transport.ReadyChanged = observed.Add;
        await transport.ConnectAsync(CancellationToken.None);
        Assert.False(transport.Ready);

        ready = true;
        for (int i = 0; i < 100 && !transport.Ready; i++) await Task.Delay(20);

        Assert.True(transport.Ready);
        Assert.Equal([true], observed);
        Assert.True(server.Requests.Count(r => r.Method == "ping") >= 1);
    }

    [Fact]
    public async Task Shutdown_request_is_sent_and_reported()
    {
        await using var server = FakeRpcServer.Start(r => FakeRpcServer.Standard(r));
        await using var transport = new JsonRpcTransport(server.Endpoint, "1", Fast);
        await transport.ConnectAsync(CancellationToken.None);

        Assert.True(await transport.ShutdownServerAsync(TimeSpan.FromSeconds(5)));
        Assert.Contains(server.Requests, r => r.Method == "shutdown");

        await transport.DisconnectAsync();
        Assert.False(await transport.ShutdownServerAsync(TimeSpan.FromSeconds(1)));
    }

    [Fact]
    public async Task Losing_the_server_faults_the_transport_once()
    {
        var server = FakeRpcServer.Start(r => FakeRpcServer.Standard(r));
        await using var transport = new JsonRpcTransport(server.Endpoint, "1", Fast);
        var faults = new List<Exception>();
        var faulted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        transport.Faulted = ex => { faults.Add(ex); faulted.TrySetResult(); };
        await transport.ConnectAsync(CancellationToken.None);

        await server.DisposeAsync();

        await faulted.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Single(faults);
        Assert.False(transport.IsConnected);
        Assert.False(transport.Ready);
    }

    [Fact]
    public async Task Disconnect_is_idempotent_and_stops_the_heartbeat()
    {
        await using var server = FakeRpcServer.Start(r => FakeRpcServer.Standard(r));
        await using var transport = new JsonRpcTransport(server.Endpoint, "1", Fast);
        await transport.ConnectAsync(CancellationToken.None);

        await transport.DisconnectAsync();
        await transport.DisconnectAsync();
        var pings = server.Requests.Count(r => r.Method == "ping");
        await Task.Delay(300);

        Assert.False(transport.IsConnected);
        Assert.Equal(pings, server.Requests.Count(r => r.Method == "ping"));
    }

    [Fact]
    public async Task JobClient_delivers_through_the_transport()
    {
        await using var server = FakeRpcServer.Start(r => FakeRpcServer.Standard(r));
        await using var client = new JobClient { Transport = new JsonRpcTransport(server.Endpoint, "1", Fast) };
        await client.UpdateRunningStateAsync(true);
        var delivered = new TaskCompletionSource<JobResponse>(TaskCreationOptions.RunContinuationsAsynchronously);

        Assert.True(client.AddJob(ArtJob(9).Job, r => { delivered.SetResult(r); return Task.CompletedTask; }));

        var response = await delivered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var art = Assert.IsType<JobResult.ArtDescription>(response.Result);
        Assert.Equal(9, art.ThingHash);
        Assert.Equal("Named", art.Title);
    }

    [Fact]
    public async Task The_handshake_and_the_heartbeat_bring_the_provider_status()
    {
        await using var server = FakeRpcServer.Start(r => FakeRpcServer.Standard(r));
        await using var transport = new JsonRpcTransport(server.Endpoint, "1", Fast);
        var seen = new List<ProviderStatusWire>();
        transport.ProviderChanged = status => { lock (seen) seen.Add(status); };

        await transport.ConnectAsync(CancellationToken.None);
        var provider = transport.Provider;
        Assert.NotNull(provider);
        Assert.Equal(("local", "local", "models/m.gguf", 3, 120L, 45L, "ok", false), (provider.Name, provider.Account, provider.Model, provider.Requests, provider.TokensIn, provider.TokensOut, provider.Limit, provider.NeedsLogin));
        Assert.Equal("local", transport.Server!.ProviderStatus!.Name);
        Assert.Equal(new TierModelWire("fast", "gpt-6-luna", "GPT-6 Luna"), Assert.Single(provider.TierModels!));
        await Task.Delay(400);
        lock (seen) Assert.True(seen.Count >= 2, "the heartbeat republishes the status");
    }

    [Fact]
    public async Task The_handshake_brings_every_hosted_account_on_disk()
    {
        await using var server = FakeRpcServer.Start(r => FakeRpcServer.Standard(r));
        await using var transport = new JsonRpcTransport(server.Endpoint, "1", Fast);
        var reported = new TaskCompletionSource<IReadOnlyDictionary<string, ProviderAccountWire>>();
        transport.AccountsReported = accounts => reported.TrySetResult(accounts);

        await transport.ConnectAsync(CancellationToken.None);

        var accounts = await reported.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(["chatgpt", "custom"], accounts.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(("chatgpt", true, "player@example.com", "", "2026-10-15T13:00:00Z"), (accounts["chatgpt"].Name, accounts["chatgpt"].SignedIn, accounts["chatgpt"].Account, accounts["chatgpt"].Model, accounts["chatgpt"].ExpiresAt));
        Assert.False(accounts["custom"].SignedIn);
        Assert.Same(accounts, transport.Server!.Accounts);
    }

    [Fact]
    public async Task The_account_methods_round_trip()
    {
        await using var server = FakeRpcServer.Start(r => FakeRpcServer.Standard(r));
        await using var transport = new JsonRpcTransport(server.Endpoint, "1", Fast);
        await transport.ConnectAsync(CancellationToken.None);

        var login = await transport.ProviderLoginAsync(CancellationToken.None);
        Assert.Equal(("login-1", "https://auth.example/authorize?state=x"), (login.LoginId, login.BrowserLink));
        var polled = await transport.ProviderLoginStatusAsync("login-1", CancellationToken.None);
        Assert.Equal("done", polled.State);
        Assert.Equal((2, "https://auth.example/authorize?leg=2"), (polled.Leg, polled.BrowserLink));
        Assert.Equal("failed", (await transport.ProviderLoginStatusAsync("other", CancellationToken.None)).State);
        _ = await transport.ProviderLoginCancelAsync("login-1", CancellationToken.None);
        Assert.True((await transport.ProviderLogoutAsync(CancellationToken.None)).Revoked);
        var removed = await transport.ProviderUninstallAsync(CancellationToken.None);
        Assert.Equal((true, false, false, "no claude"), (removed.SignedOut, removed.Account.Installed, removed.Account.Managed, removed.Account.Detail));
        Assert.Equal("local", (await transport.ProviderStatusAsync(CancellationToken.None)).Name);
        Assert.Contains(server.Requests, r => r.Method == "provider_login_status" && r.Params!.Value.GetProperty("login_id").GetString() == "login-1");
    }

    [Fact]
    public async Task The_custom_server_methods_round_trip()
    {
        await using var server = FakeRpcServer.Start(r => FakeRpcServer.Standard(r));
        await using var transport = new JsonRpcTransport(server.Endpoint, "1", Fast);
        await transport.ConnectAsync(CancellationToken.None);

        var config = await transport.ProviderConfigAsync(CancellationToken.None);
        Assert.Equal(("http://127.0.0.1:50062", "qwen-local", true, "json_schema", true), (config.Address, config.Model, config.HasKey, config.Shape, config.Grammar));
        var checked_ = await transport.ProviderCheckAsync(new ProviderCheckParams("http://box.example", "secret", "typed"), CancellationToken.None);
        Assert.Equal("typed", checked_.Models.Single().Slug);
        Assert.True(checked_.Config.HasKey);
        var kept = await transport.ProviderCheckAsync(new ProviderCheckParams("http://box.example", null, "typed"), CancellationToken.None);
        Assert.False(kept.Config.HasKey);
        var sent = server.Requests.Last(r => r.Method == "provider_check").Params!.Value;
        Assert.Equal("http://box.example", sent.GetProperty("url").GetString());
        Assert.False(sent.TryGetProperty("key", out _), "a null key is left out so the server keeps the saved one");
    }
}
