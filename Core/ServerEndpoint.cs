using System.Net;

namespace AICore;

// How the mod reaches the server, as the settings keep it: a pipe the mod picks at launch, or a TCP address.
public enum EndpointMode
{
    Pipe,
    Tcp,
}

// How the mod and the server find each other, resolved in one place from the settings: the endpoint the server
// is launched on and the one the mod connects to. A server bound to every interface is reached through loopback;
// a mode that connects to a server launched elsewhere would add its case here.
public sealed record ServerEndpoint(RpcEndpoint Listen, RpcEndpoint Connect)
{
    public const string DefaultTcpHost = "127.0.0.1";
    public const int DefaultTcpPort = 50061;
    public const int MinPort = 1;
    public const int MaxPort = 65535;

    public static ServerEndpoint Pipe(RpcEndpoint endpoint) => new(endpoint, endpoint);

    public static ServerEndpoint Tcp(RpcEndpoint.Tcp listen)
    {
        ArgumentNullException.ThrowIfNull(listen);
        return new(listen, ConnectAddress(listen));
    }

    // The validation rule for the TCP setting: the host is an IPv4 or IPv6 literal (brackets allowed and dropped)
    // or a DNS name, the port is 1 to 65535. The settings page keeps whatever the player typed and shows a hint
    // while it is unusable; the launch falls back to the pipe with a logged warning, so a bad entry never leaves
    // the server unreachable.
    public static RpcEndpoint.Tcp? ValidTcp(string? host, int port) =>
        NormalizeHost(host) is { } normalized && IsValidPort(port) ? new RpcEndpoint.Tcp(normalized, port) : null;

    public static bool IsValidHost(string? host) => NormalizeHost(host) is not null;

    public static bool IsValidPort(int port) => port is >= MinPort and <= MaxPort;

    // The host as it travels on the wire, or null when it is not an address or name.
    public static string? NormalizeHost(string? host)
    {
        if (string.IsNullOrWhiteSpace(host)) return null;
        var trimmed = host.Trim();
        if (trimmed.Length > 2 && trimmed[0] == '[' && trimmed[^1] == ']') trimmed = trimmed[1..^1];
        return Uri.CheckHostName(trimmed) is UriHostNameType.IPv4 or UriHostNameType.IPv6 or UriHostNameType.Dns ? trimmed : null;
    }

    // A wildcard bind (0.0.0.0 or ::) is reached through the loopback of the same family.
    public static RpcEndpoint ConnectAddress(RpcEndpoint.Tcp listen)
    {
        ArgumentNullException.ThrowIfNull(listen);
        if (!IPAddress.TryParse(listen.Host, out var address)) return listen;
        if (address.Equals(IPAddress.Any)) return listen with { Host = IPAddress.Loopback.ToString() };
        if (address.Equals(IPAddress.IPv6Any)) return listen with { Host = IPAddress.IPv6Loopback.ToString() };
        return listen;
    }
}
