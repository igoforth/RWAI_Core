namespace AICore.Tests;

public class ServerManagerTests
{
    [Fact]
    public void Launch_command_goes_through_a_shell_and_passes_the_tier_and_its_model_file()
    {
        var (fileName, arguments) = ServerManager.BuildLaunchCommand(AICoreSettings.ModelSize.SMALL, new RpcEndpoint.Tcp("127.0.0.1", 50053));

        Assert.EndsWith($"AIServer.pyz --loglevel INFO --modelsize SMALL --model Qwen3.5-4B-Q4_K_M.gguf --rpc tcp:127.0.0.1:50053 --parent-pid {Environment.ProcessId}", arguments, StringComparison.Ordinal);
        Assert.Contains("bin/python", arguments, StringComparison.Ordinal);
        if (OperatingSystem.IsWindows())
            Assert.Equal("powershell.exe", fileName);
        else if (OperatingSystem.IsLinux() && File.Exists("/usr/bin/setsid"))
        {
            Assert.Equal("/usr/bin/setsid", fileName);
            Assert.StartsWith("-w sh bin/python", arguments, StringComparison.Ordinal);
        }
        else
            Assert.Equal("sh", fileName);
    }

    [Fact]
    public void Custom_tier_leaves_the_model_file_to_the_server()
    {
        var (_, arguments) = ServerManager.BuildLaunchCommand(AICoreSettings.ModelSize.CUSTOM, new RpcEndpoint.Tcp("127.0.0.1", 50053));

        Assert.Contains(" --modelsize CUSTOM --rpc ", arguments, StringComparison.Ordinal);
        Assert.DoesNotContain("--model ", arguments, StringComparison.Ordinal);
    }

    [Fact]
    public void Endpoint_is_a_short_unix_socket_or_a_free_loopback_port()
    {
        var endpoint = ServerManager.ChooseEndpoint();
        if (OperatingSystem.IsWindows())
        {
            var tcp = Assert.IsType<RpcEndpoint.Tcp>(endpoint);
            Assert.Equal("127.0.0.1", tcp.Host);
            Assert.InRange(tcp.Port, 1024, 65535);
        }
        else
        {
            var unix = Assert.IsType<RpcEndpoint.Unix>(endpoint);
            Assert.True(unix.Path.Length < 100, unix.Path);
            Assert.EndsWith(".sock", unix.Path, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Each_launch_gets_its_own_endpoint()
    {
        Assert.NotEqual(ServerManager.ChooseEndpoint(), ServerManager.ChooseEndpoint());
    }
}
