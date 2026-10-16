using System.Reflection;
using AICore.Diagnostics;
using Newtonsoft.Json;
using RimBridgeServer.Sdk;
using Verse;

namespace AICore.Bridge;

// The in-process MCP endpoint at http://127.0.0.1:5175/mcp (RWAI_MCP_PORT overrides the port), so an MCP client
// such as Claude Code reaches every bridge tool directly, without a GABP token or a second hop. It starts when
// the bridge registers this companion: the bridge creates an instance of a tool class that has instance tools,
// and this one's constructor starts the listener once per process. It stops when the process exits.
public sealed class McpEndpoint
{
    private static readonly Lock gate = new();
    private static McpServer? server;
    private static string? failure;

    public McpEndpoint() => EnsureStarted();

    [Tool("rwai/mcp_status",
        Description = "The in-process MCP endpoint this companion hosts: its URL, whether it is listening, how many HTTP requests it has served, and why it failed to start if it did.",
        ResultDescription = "{success, url, listening, requests, error}",
        Tags = ["rwai"])]
#pragma warning disable CA1822 // an instance tool, so the bridge creates the class and the constructor starts the endpoint
    public object McpStatus()
#pragma warning restore CA1822
    {
        lock (gate)
        {
            return new
            {
                success = server is { Running: true },
                url = server is { } s ? $"http://127.0.0.1:{s.Port}{McpProtocol.EndpointPath}" : null,
                listening = server is { Running: true },
                requests = server?.Requests ?? 0,
                error = failure,
            };
        }
    }

    private static void EnsureStarted()
    {
        lock (gate)
        {
            if (server is not null || failure is not null) return;
            // the feed and the job history are Debug-only in AICore; the bridge reads both, so it turns them on itself
            DevLog.Enable();
            var monitor = AICoreMod.Client.Monitor;
            monitor.HistoryLimit = Math.Max(monitor.HistoryLimit, JobMonitor.DefaultHistoryLimit);
            var port = McpServer.ConfiguredPort(Environment.GetEnvironmentVariable(McpServer.PortVariable));
            var version = typeof(McpEndpoint).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0";
            McpServer? started = new(new McpProtocol(new BridgeToolHost(), version), port);
            try
            {
                started.Start();
                server = started;
                started = null;
            }
            catch (System.Net.Sockets.SocketException ex)
            {
                failure = $"could not listen on 127.0.0.1:{port}: {ex.Message}";
                Log.Warning($"[RWAI.Bridge] MCP endpoint {failure}");
                return;
            }
            finally
            {
                started?.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(2));
            }
            AppDomain.CurrentDomain.ProcessExit += (_, _) => Stop();
            Log.Message($"[RWAI.Bridge] MCP endpoint listening on http://127.0.0.1:{server.Port}{McpProtocol.EndpointPath}");
        }
    }

    private static void Stop()
    {
        McpServer? running;
        lock (gate)
        {
            running = server;
            server = null;
        }
        running?.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(2));
    }
}

// The bridge's tools through the SDK: the list as the registry holds it, a call with the arguments as the JSON
// object text (the registry parses it as it parses a GABP call), the reply as the bridge's JSON.
internal sealed class BridgeToolHost : IMcpToolHost
{
    public IReadOnlyList<McpToolInfo> ListTools() => [.. RimBridge.Tools.List().Select(McpTools.From)];

    public async Task<McpToolOutcome> CallAsync(string bridgeName, string argumentsJson, CancellationToken cancellationToken)
    {
        var result = await RimBridge.Tools.CallAsync(bridgeName, argumentsJson, cancellationToken: cancellationToken).ConfigureAwait(false);
        var text = result.Success
            ? JsonConvert.SerializeObject(result.Result)
            : JsonConvert.SerializeObject(new { success = false, status = result.Status, operationId = result.OperationId, error = result.Error });
        return new McpToolOutcome(!result.Succeeded(), text);
    }
}
