namespace AICore;

// How the mod and the server find each other: the endpoint the server is launched on and the one the mod
// connects to. The mod always launches the server on a pipe it picks itself (ServerProcess.ChoosePipe), so the
// two are the same endpoint; the pair stays so a launch and a connection are never confused.
public sealed record ServerEndpoint(RpcEndpoint Listen, RpcEndpoint Connect)
{
    public static ServerEndpoint Pipe(RpcEndpoint endpoint) => new(endpoint, endpoint);
}
