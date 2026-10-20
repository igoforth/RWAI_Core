using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace AICore.Tests;

// A scriptable newline-delimited JSON-RPC server on loopback TCP. Handlers return the raw JSON of the
// result, or throw RpcFailure to answer with an error object.
internal sealed class FakeRpcServer : IAsyncDisposable
{
    public sealed class RpcFailure(int code, string message) : Exception(message)
    {
        public int Code { get; } = code;
    }

    public sealed record Received(string Method, long? Id, JsonElement? Params);

    private readonly TcpListener _listener;
    private readonly Func<Received, Task<string>> _handle;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly List<Task> _clients = [];
    private readonly Lock _clientsLock = new();

    public List<Received> Requests { get; } = [];
    public List<long> Cancelled { get; } = [];
    public int Connections { get; private set; }
    public TaskCompletionSource FirstClientConnected { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public StreamWriter? Writer { get; private set; }

    private FakeRpcServer(TcpListener listener, Func<Received, Task<string>> handle)
    {
        _listener = listener;
        _handle = handle;
    }

    public RpcEndpoint.Tcp Endpoint => new("127.0.0.1", ((IPEndPoint)_listener.LocalEndpoint).Port);

    public static FakeRpcServer Start(Func<Received, Task<string>> handle, int port = 0)
    {
        var listener = new TcpListener(IPAddress.Loopback, port);
        listener.Start();
        var server = new FakeRpcServer(listener, handle);
        _ = Task.Run(server.AcceptLoopAsync);
        return server;
    }

    // A free port nobody listens on yet, for connect-retry tests.
    public static RpcEndpoint.Tcp FreeEndpoint()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return new RpcEndpoint.Tcp("127.0.0.1", port);
    }

    public static string Json<T>(T value) => JsonSerializer.Serialize(value);

    // The provider status the way the server reports it for the launched llamafile.
    public static object ProviderStatus(bool ready) => new
    {
        name = "local", ready, account = "local", model = "models/m.gguf", requests = 3, tokens_in = 120L, tokens_out = 45L,
        limit = "ok", limit_detail = "", last_error = "", needs_login = false, preferred_models = new Dictionary<string, string>(StringComparer.Ordinal) { ["consolidate"] = "gpt-6-luna" },
    };

    // The hosted providers' records on disk the way hello reports them: a signed-in ChatGPT account and no server set up.
    public static object Accounts => new
    {
        chatgpt = new { name = "chatgpt", signed_in = true, account = "player@example.com", model = "", expires_at = "2026-10-15T13:00:00Z" },
        custom = new { name = "custom", signed_in = false, account = "", model = "", expires_at = "" },
    };

    // Answers hello/ping/shutdown the way the real server does; art_description echoes with a fixed title.
    public static Task<string> Standard(Received request, bool ready = true) => Task.FromResult(request.Method switch
    {
        "hello" => Json(new { protocol_version = 1, server_version = "9.9.9", ready, model = "models/m.gguf", provider = "local", provider_status = ProviderStatus(ready), accounts = Accounts }),
        "ping" => Json(new { ready, provider_status = ProviderStatus(ready) }),
        "shutdown" => "{}",
        "provider_status" => Json(ProviderStatus(ready)),
        "provider_login" => Json(new { login_id = "login-1", url = "https://auth.example/authorize?state=x" }),
        "provider_login_status" => Json(new { state = request.Params!.Value.GetProperty("login_id").GetString() == "login-1" ? "done" : "failed", error = "", error_code = "", provider_status = ProviderStatus(ready), leg = 2, url = "https://auth.example/authorize?leg=2" }),
        "provider_login_cancel" => "{}",
        "provider_logout" => Json(new { revoked = true }),
        "provider_uninstall" => Json(new { signed_out = true, account = new { name = "claude_cli", signed_in = false, account = "", model = "", expires_at = "", installed = false, version = "", method = "", sandboxed = false, detail = "no claude", managed = false } }),
        "provider_models" => Json(new { models = new[] { new { slug = "gpt-a", display_name = "A" }, new { slug = "gpt-b", display_name = "B" } } }),
        "provider_config" => Json(new { url = "http://127.0.0.1:50062", model = "qwen-local", has_key = true, shape = "json_schema", grammar = true }),
        "provider_check" => Json(new
        {
            provider_status = ProviderStatus(ready),
            models = new[] { new { slug = request.Params!.Value.GetProperty("model").GetString(), display_name = "M" } },
            config = new { url = request.Params.Value.GetProperty("url").GetString(), model = request.Params.Value.GetProperty("model").GetString(), has_key = request.Params.Value.TryGetProperty("key", out var key) && key.ValueKind == JsonValueKind.String && key.GetString()!.Length > 0, shape = (string?)null, grammar = (bool?)null },
        }),
        "art_description" => Json(new
        {
            thing_hash = request.Params!.Value.GetProperty("thing_hash").GetInt32(),
            title = "Named",
            description = "Story in language " + request.Params.Value.GetProperty("language").GetInt32(),
        }),
        "write_epitaph" => Json(new
        {
            pawn = request.Params!.Value.GetProperty("pawn").GetInt32(),
            text = "Here rests " + request.Params.Value.GetProperty("name").GetString(),
        }),
        "write_relic_legend" => Json(new
        {
            precept = request.Params!.Value.GetProperty("precept").GetInt32(),
            text = "Legend in language " + request.Params.Value.GetProperty("language").GetInt32(),
        }),
        "describe_book" => Json(new
        {
            thing_hash = request.Params!.Value.GetProperty("thing_hash").GetInt32(),
            title = "Bound",
            description = "Blurb in language " + request.Params.Value.GetProperty("language").GetInt32(),
        }),
        _ => throw new RpcFailure(-32601, "unknown method " + request.Method),
    });

    private async Task AcceptLoopAsync()
    {
        try
        {
            while (!_lifetime.IsCancellationRequested)
            {
                var client = await _listener.AcceptTcpClientAsync(_lifetime.Token);
                Connections++;
                _ = FirstClientConnected.TrySetResult();
                var task = Task.Run(() => ServeAsync(client));
                lock (_clientsLock) _clients.Add(task);
            }
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
    }

    private async Task ServeAsync(TcpClient client)
    {
        using (client)
        {
            var stream = client.GetStream();
            using var reader = new StreamReader(stream, Encoding.UTF8);
            var writer = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true };
            Writer = writer;
            var writeLock = new SemaphoreSlim(1, 1);
            try
            {
                while (await reader.ReadLineAsync(_lifetime.Token) is { } line)
                {
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    using var doc = JsonDocument.Parse(line);
                    var root = doc.RootElement;
                    var method = root.GetProperty("method").GetString()!;
                    long? id = root.TryGetProperty("id", out var idEl) ? idEl.GetInt64() : null;
                    JsonElement? parameters = root.TryGetProperty("params", out var p) ? p.Clone() : null;
                    var received = new Received(method, id, parameters);

                    if (method == "$/cancelRequest")
                    {
                        Cancelled.Add(parameters!.Value.GetProperty("id").GetInt64());
                        continue;
                    }
                    Requests.Add(received);
                    if (id is null) continue;

                    _ = Task.Run(async () =>
                    {
                        string response;
                        try
                        {
                            var result = await _handle(received);
                            response = $"{{\"jsonrpc\":\"2.0\",\"id\":{id},\"result\":{result}}}";
                        }
                        catch (RpcFailure f)
                        {
                            response = $"{{\"jsonrpc\":\"2.0\",\"id\":{id},\"error\":{{\"code\":{f.Code},\"message\":{Json(f.Message)}}}}}";
                        }
                        catch (OperationCanceledException)
                        {
                            response = $"{{\"jsonrpc\":\"2.0\",\"id\":{id},\"error\":{{\"code\":-32800,\"message\":\"cancelled\"}}}}";
                        }
                        await writeLock.WaitAsync();
                        try
                        {
                            await writer.WriteLineAsync(response);
                        }
                        catch (IOException) { }
                        finally
                        {
                            writeLock.Release();
                        }
                    });
                }
            }
            catch (OperationCanceledException) { }
            catch (IOException) { }
        }
    }

    private bool _disposed;

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        await _lifetime.CancelAsync();
        _listener.Stop();
        Task[] clients;
        lock (_clientsLock) clients = [.. _clients];
        await Task.WhenAll(clients.Select(t => t.ContinueWith(_ => { }, TaskScheduler.Default)));
        _lifetime.Dispose();
    }
}

// An artwork's facts as AIItems sends them: labels in the game's language and the record of its event.
internal static class TestArt
{
    public static ArtPiece Piece { get; } = new("grand sculpture", "wooden", "masterwork",
        new ArtTale("Ana getting hypothermia", "15th of Septober, 5500", null, [new ArtPerson("Ana Reed", "female", "colonist", "New Arrivals")]));
}

// A book's facts as AIItems sends them: a tome that advances a dark study, with a chance of a break and a lead.
internal static class TestBook
{
    public static BookFacts Facts { get; } = new("tome", "excellent", [], [], ["Void provocation"], null, "2.5%", Quest: true);
}
