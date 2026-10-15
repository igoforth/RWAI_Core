namespace AICore.Tests;

public class ServerEndpointTests
{
    [Theory]
    [InlineData("127.0.0.1", "127.0.0.1")]
    [InlineData("0.0.0.0", "0.0.0.0")]
    [InlineData("::1", "::1")]
    [InlineData("[::1]", "::1")]
    [InlineData("fe80::1", "fe80::1")]
    [InlineData("localhost", "localhost")]
    [InlineData("dev-host.local", "dev-host.local")]
    [InlineData("  192.168.1.5 ", "192.168.1.5")]
    public void Addresses_and_names_are_hosts(string host, string normalized)
    {
        Assert.True(ServerEndpoint.IsValidHost(host));
        Assert.Equal(normalized, ServerEndpoint.NormalizeHost(host));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not a host")]
    [InlineData("host:50061")]
    [InlineData("http://host")]
    [InlineData("[]")]
    public void Anything_else_is_not_a_host(string? host)
    {
        Assert.False(ServerEndpoint.IsValidHost(host));
        Assert.Null(ServerEndpoint.NormalizeHost(host));
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(50061, true)]
    [InlineData(65535, true)]
    [InlineData(0, false)]
    [InlineData(-1, false)]
    [InlineData(65536, false)]
    public void Ports_are_1_to_65535(int port, bool valid)
    {
        Assert.Equal(valid, ServerEndpoint.IsValidPort(port));
    }

    [Fact]
    public void Valid_tcp_carries_the_normalized_host()
    {
        Assert.Equal(new RpcEndpoint.Tcp("::1", 50061), ServerEndpoint.ValidTcp("[::1]", 50061));
        Assert.Null(ServerEndpoint.ValidTcp("::1", 0));
        Assert.Null(ServerEndpoint.ValidTcp("", 50061));
    }

    [Theory]
    [InlineData("0.0.0.0", "127.0.0.1")]
    [InlineData("::", "::1")]
    [InlineData("127.0.0.1", "127.0.0.1")]
    [InlineData("192.168.1.5", "192.168.1.5")]
    [InlineData("dev-host", "dev-host")]
    public void Wildcard_binds_are_reached_through_loopback(string listen, string connect)
    {
        var endpoint = ServerEndpoint.Tcp(new RpcEndpoint.Tcp(listen, 50061));

        Assert.Equal(new RpcEndpoint.Tcp(listen, 50061), endpoint.Listen);
        Assert.Equal(new RpcEndpoint.Tcp(connect, 50061), endpoint.Connect);
    }

    [Fact]
    public void Pipe_is_reached_where_it_listens()
    {
        var unix = new RpcEndpoint.Unix("/tmp/rwai.sock");
        Assert.Equal(new ServerEndpoint(unix, unix), ServerEndpoint.Pipe(unix));
    }

    [Fact]
    public void Defaults_are_a_loopback_tcp_address()
    {
        Assert.NotNull(ServerEndpoint.ValidTcp(ServerEndpoint.DefaultTcpHost, ServerEndpoint.DefaultTcpPort));
    }
}
