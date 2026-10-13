namespace AICore.Tests;

public class JsonRpcTransportTests
{
    private static readonly JsonRpcTransport.Options Fast = new(
        ConnectTimeout: TimeSpan.FromSeconds(5),
        ConnectRetry: TimeSpan.FromMilliseconds(50),
        HeartbeatInterval: TimeSpan.FromMilliseconds(100),
        RequestTimeout: TimeSpan.FromSeconds(5));

    private static JobRequest ArtJob(int hash = 7) => new()
    {
        JobId = 3,
        Language = SupportedLanguage.German,
        ArtDescription = new ArtDescriptionJob(hash, "<xml/>", "Untitled", "Plain"),
    };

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
        await using var server = FakeRpcServer.Start(_ => Task.FromResult(FakeRpcServer.Json(new { protocol_version = 2, server_version = "x", ready = true, model = "", model_size = (string?)null })));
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
        Assert.Equal(42, response.ArtDescription!.ThingHash);
        Assert.Equal("Named", response.ArtDescription.Title);
        Assert.Equal("Story in language 10", response.ArtDescription.Description);
        var wire = Assert.Single(server.Requests, r => r.Method == "art_description").Params!.Value;
        Assert.Equal("Untitled", wire.GetProperty("title").GetString());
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

        Assert.True(client.AddJob(ArtJob(9), r => { delivered.SetResult(r); return Task.CompletedTask; }));
        for (int i = 0; i < 100 && !delivered.Task.IsCompleted; i++)
        {
            await client.MonitorJobsAsync();
            await Task.Delay(20);
        }

        var response = await delivered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(9, response.ArtDescription!.ThingHash);
        Assert.Equal("Named", response.ArtDescription.Title);
    }
}
