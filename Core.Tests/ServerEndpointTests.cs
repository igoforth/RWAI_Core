namespace AICore.Tests;

public class ServerEndpointTests
{
    [Fact]
    public void A_pipe_is_launched_on_and_connected_to_at_the_same_endpoint()
    {
        var unix = new RpcEndpoint.Unix("/tmp/rwai-test.sock");
        Assert.Equal(new ServerEndpoint(unix, unix), ServerEndpoint.Pipe(unix));
        var tcp = new RpcEndpoint.Tcp("127.0.0.1", 50061);
        Assert.Equal(tcp, ServerEndpoint.Pipe(tcp).Connect);
    }
}
