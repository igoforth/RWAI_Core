using System.Text.Json;

namespace AICore.Tests;

public class JsonRpcConnectionTests
{
    [Theory]
    [InlineData("unix:/tmp/rwai.sock", typeof(RpcEndpoint.Unix))]
    [InlineData("tcp:127.0.0.1:50053", typeof(RpcEndpoint.Tcp))]
    [InlineData("tcp:0.0.0.0:50061", typeof(RpcEndpoint.Tcp))]
    [InlineData("tcp:::1:50061", typeof(RpcEndpoint.Tcp))]
    [InlineData("tcp:dev-host:50061", typeof(RpcEndpoint.Tcp))]
    public void Endpoint_round_trips_through_its_text_form(string text, Type expected)
    {
        var endpoint = RpcEndpoint.Parse(text);
        Assert.IsType(expected, endpoint);
        Assert.Equal(text, endpoint.ToString());
    }

    [Fact]
    public void Endpoint_drops_ipv6_brackets()
    {
        Assert.Equal(new RpcEndpoint.Tcp("::1", 50061), RpcEndpoint.Parse("tcp:[::1]:50061"));
    }

    [Theory]
    [InlineData("http://x")]
    [InlineData("unix:")]
    [InlineData("tcp:127.0.0.1")]
    [InlineData("tcp:host:notaport")]
    public void Endpoint_rejects_garbage(string text)
    {
        Assert.Throws<FormatException>(() => RpcEndpoint.Parse(text));
    }

    private static async Task<JsonRpcConnection> ConnectAsync(FakeRpcServer server) =>
        await JsonRpcConnection.ConnectAsync(server.Endpoint, CancellationToken.None);

    [Fact]
    public async Task Request_and_response_are_correlated_by_id()
    {
        await using var server = FakeRpcServer.Start(r => Task.FromResult(FakeRpcServer.Json(new { ready = r.Method == "ping" })));
        await using var connection = await ConnectAsync(server);

        var result = await connection.InvokeAsync("ping", (EmptyResult?)null, RpcJsonContext.Default.EmptyResult, RpcJsonContext.Default.PingResult, CancellationToken.None);

        Assert.True(result.Ready);
        var request = Assert.Single(server.Requests);
        Assert.Equal("ping", request.Method);
        Assert.NotNull(request.Id);
    }

    [Fact]
    public async Task Params_are_snake_case_and_enums_are_numbers()
    {
        await using var server = FakeRpcServer.Start(r => FakeRpcServer.Standard(r));
        await using var connection = await ConnectAsync(server);

        _ = await connection.InvokeAsync("art_description",
            new ArtDescriptionParams(7, "T", "D", TestArt.Piece with { Material = null }, SupportedLanguage.ChineseSimplified, KeepTitle: false),
            RpcJsonContext.Default.ArtDescriptionParams, RpcJsonContext.Default.ArtDescriptionWireResult, CancellationToken.None);

        var p = server.Requests.Single().Params!.Value;
        Assert.Equal(7, p.GetProperty("thing_hash").GetInt32());
        Assert.Equal("grand sculpture", p.GetProperty("piece").GetProperty("kind").GetString());
        // a fact the piece lacks is left out, and nested records are snake_case too
        Assert.False(p.GetProperty("piece").TryGetProperty("material", out _));
        var person = p.GetProperty("piece").GetProperty("tale").GetProperty("people")[0];
        Assert.Equal("Ana Reed", person.GetProperty("name").GetString());
        Assert.Equal("15th of Septober, 5500", p.GetProperty("piece").GetProperty("tale").GetProperty("when").GetString());
        Assert.Equal(1, p.GetProperty("language").GetInt32());
        Assert.False(p.TryGetProperty("ThingHash", out _));
    }

    [Fact]
    public async Task Error_objects_become_exceptions_with_the_code()
    {
        await using var server = FakeRpcServer.Start(_ => throw new FakeRpcServer.RpcFailure(-32602, "bad params"));
        await using var connection = await ConnectAsync(server);

        var ex = await Assert.ThrowsAsync<JsonRpcException>(() => connection.InvokeAsync("x", (EmptyResult?)null, RpcJsonContext.Default.EmptyResult, RpcJsonContext.Default.PingResult, CancellationToken.None));
        Assert.Equal(-32602, ex.Code);
        Assert.Equal("bad params", ex.Message);
    }

    [Fact]
    public async Task Concurrent_requests_resolve_even_when_answered_out_of_order()
    {
        var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var server = FakeRpcServer.Start(async r =>
        {
            if (r.Params!.Value.GetProperty("thing_hash").GetInt32() == 1)
            {
                firstStarted.SetResult();
                await releaseFirst.Task;
            }
            return FakeRpcServer.Json(new { thing_hash = r.Params.Value.GetProperty("thing_hash").GetInt32(), title = "t", description = "d" });
        });
        await using var connection = await ConnectAsync(server);

        var first = connection.InvokeAsync("art_description", new ArtDescriptionParams(1, "", "", TestArt.Piece, SupportedLanguage.English, KeepTitle: false), RpcJsonContext.Default.ArtDescriptionParams, RpcJsonContext.Default.ArtDescriptionWireResult, CancellationToken.None);
        await firstStarted.Task;
        var second = await connection.InvokeAsync("art_description", new ArtDescriptionParams(2, "", "", TestArt.Piece, SupportedLanguage.English, KeepTitle: false), RpcJsonContext.Default.ArtDescriptionParams, RpcJsonContext.Default.ArtDescriptionWireResult, CancellationToken.None);
        Assert.Equal(2, second.ThingHash);
        Assert.False(first.IsCompleted);

        releaseFirst.SetResult();
        Assert.Equal(1, (await first).ThingHash);
    }

    [Fact]
    public async Task Cancellation_sends_a_cancel_notification_and_throws()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var server = FakeRpcServer.Start(async _ => { started.SetResult(); await Task.Delay(TimeSpan.FromSeconds(30)); return "{}"; });
        await using var connection = await ConnectAsync(server);
        using var cts = new CancellationTokenSource();

        var call = connection.InvokeAsync("slow", (EmptyResult?)null, RpcJsonContext.Default.EmptyResult, RpcJsonContext.Default.EmptyResult, cts.Token);
        await started.Task;
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call);
        for (int i = 0; i < 50 && server.Cancelled.Count == 0; i++) await Task.Delay(20);
        Assert.Equal(server.Requests.Single().Id, Assert.Single(server.Cancelled));
    }

    [Fact]
    public async Task Server_going_away_fails_pending_requests_and_completes_Closed()
    {
        await using var server = FakeRpcServer.Start(async _ => { await Task.Delay(TimeSpan.FromSeconds(30)); return "{}"; });
        var connection = await ConnectAsync(server);
        var call = connection.InvokeAsync("slow", (EmptyResult?)null, RpcJsonContext.Default.EmptyResult, RpcJsonContext.Default.EmptyResult, CancellationToken.None);
        for (int i = 0; i < 50 && server.Requests.Count == 0; i++) await Task.Delay(20);

        await server.DisposeAsync();

        await Assert.ThrowsAsync<IOException>(() => call);
        await connection.Closed.WaitAsync(TimeSpan.FromSeconds(5)); // a clean close completes normally
        Assert.False(connection.IsOpen);
        await connection.DisposeAsync();
    }

    [Fact]
    public async Task Notifications_carry_no_id()
    {
        await using var server = FakeRpcServer.Start(r => FakeRpcServer.Standard(r));
        await using var connection = await ConnectAsync(server);

        await connection.NotifyAsync("note", new CancelParams(5), RpcJsonContext.Default.CancelParams, CancellationToken.None);
        for (int i = 0; i < 50 && server.Requests.Count == 0; i++) await Task.Delay(20);

        var request = Assert.Single(server.Requests);
        Assert.Null(request.Id);
        Assert.Equal(5, request.Params!.Value.GetProperty("id").GetInt64());
    }

    [Fact]
    public async Task Malformed_server_lines_are_ignored()
    {
        await using var server = FakeRpcServer.Start(r => FakeRpcServer.Standard(r));
        await using var connection = await ConnectAsync(server);
        await server.FirstClientConnected.Task;
        await server.Writer!.WriteLineAsync("this is not json");
        await server.Writer.WriteLineAsync("{\"jsonrpc\":\"2.0\",\"id\":99999,\"result\":1}");

        var ping = await connection.InvokeAsync("ping", (EmptyResult?)null, RpcJsonContext.Default.EmptyResult, RpcJsonContext.Default.PingResult, CancellationToken.None);
        Assert.True(ping.Ready);
    }
}
