using System.Globalization;
using System.Net;
using System.Net.Sockets;

namespace AICore.Bridge;

// The MCP endpoint's listener: HTTP/1.1 on 127.0.0.1 only, one task per connection, each request handed to the
// protocol. A plain TcpListener rather than HttpListener, whose prefixes match the Host header: a client reaching
// the port through an SSH forward sends another port, and the only prefix that ignores the host binds every
// interface.
public sealed class McpServer(McpProtocol protocol, int port) : IAsyncDisposable
{
    public const int DefaultPort = 5175;
    public const string PortVariable = "RWAI_MCP_PORT";

    private readonly CancellationTokenSource stopping = new();
    private TcpListener? listener;
    private Task? accepting;
    private long requests;

    public int Port { get; private set; } = port;

    public long Requests => Interlocked.Read(ref requests);

    public bool Running => accepting is { IsCompleted: false };

    // RWAI_MCP_PORT when it holds a port number, else 5175.
    public static int ConfiguredPort(string? value) =>
        ushort.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) && parsed > 0 ? parsed : DefaultPort;

    public void Start()
    {
        if (listener is not null) return;
        var started = new TcpListener(IPAddress.Loopback, Port);
        started.Start();
        listener = started;
        Port = ((IPEndPoint)started.LocalEndpoint).Port;
        accepting = AcceptAsync(started, stopping.Token);
    }

    private async Task AcceptAsync(TcpListener server, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await server.AcceptTcpClientAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or SocketException)
            {
                return;
            }
            _ = Task.Run(() => ServeAsync(client, cancellationToken), CancellationToken.None);
        }
    }

    private async Task ServeAsync(TcpClient client, CancellationToken cancellationToken)
    {
        using (client)
        {
            client.NoDelay = true;
            var stream = client.GetStream();
            await using (stream.ConfigureAwait(false))
            {
                var reader = new McpHttpReader(stream);
                try
                {
                    while (!cancellationToken.IsCancellationRequested)
                    {
                        var request = await McpHttpWire.ReadRequestAsync(reader, cancellationToken).ConfigureAwait(false);
                        if (request is null) return;
                        _ = Interlocked.Increment(ref requests);
                        var keepAlive = McpHttpWire.KeepAlive(request);
                        var response = await protocol.HandleAsync(request, cancellationToken).ConfigureAwait(false);
                        await McpHttpWire.WriteResponseAsync(stream, response, keepAlive, cancellationToken).ConfigureAwait(false);
                        if (!keepAlive) return;
                    }
                }
                catch (InvalidDataException ex)
                {
                    await TryWriteAsync(stream, new McpHttpResponse(400, ex.Message, McpHttpResponse.Text)).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException or SocketException)
                {
                    // the client went away or the server is stopping
                }
            }
        }
    }

    private static async Task TryWriteAsync(Stream stream, McpHttpResponse response)
    {
        try
        {
            await McpHttpWire.WriteResponseAsync(stream, response, keepAlive: false, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or SocketException)
        {
            // nothing more to tell a client that is gone
        }
    }

    public async ValueTask DisposeAsync()
    {
        await stopping.CancelAsync().ConfigureAwait(false);
        listener?.Stop();
        if (accepting is { } task) await task.ConfigureAwait(false);
        listener?.Dispose();
        stopping.Dispose();
    }
}
