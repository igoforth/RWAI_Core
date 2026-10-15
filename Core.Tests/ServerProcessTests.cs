namespace AICore.Tests;

public class ServerProcessTests
{
    [Fact]
    public void Launch_command_goes_through_a_shell_and_passes_the_tier_and_its_model_file()
    {
        var (fileName, arguments) = ServerProcess.BuildLaunchCommand(ModelSize.SMALL, new RpcEndpoint.Tcp("127.0.0.1", 50053));

#if DEBUG
        const string logLevel = "DEBUG";
#else
        const string logLevel = "INFO";
#endif
        Assert.EndsWith($"AIServer.pyz --loglevel {logLevel} --modelsize SMALL --model Qwen3.5-4B-Q4_K_M.gguf --rpc tcp:127.0.0.1:50053 --parent-pid {Environment.ProcessId}", arguments, StringComparison.Ordinal);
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
        var (_, arguments) = ServerProcess.BuildLaunchCommand(ModelSize.CUSTOM, new RpcEndpoint.Tcp("127.0.0.1", 50053));

        Assert.Contains(" --modelsize CUSTOM --rpc ", arguments, StringComparison.Ordinal);
        Assert.DoesNotContain("--model ", arguments, StringComparison.Ordinal);
    }

    [Fact]
    public void Tcp_setting_launches_the_server_on_that_address_and_connects_to_it()
    {
        var endpoint = ServerProcess.ChooseEndpoint(EndpointMode.Tcp, "127.0.0.1", 50061);

        Assert.Equal(new RpcEndpoint.Tcp("127.0.0.1", 50061), endpoint.Listen);
        Assert.Equal(endpoint.Listen, endpoint.Connect);
        var (_, arguments) = ServerProcess.BuildLaunchCommand(ModelSize.MINI, endpoint.Listen);
        Assert.Contains(" --rpc tcp:127.0.0.1:50061 ", arguments, StringComparison.Ordinal);
    }

    [Fact]
    public void Wildcard_bind_is_connected_through_loopback()
    {
        var endpoint = ServerProcess.ChooseEndpoint(EndpointMode.Tcp, "0.0.0.0", 50061);

        Assert.Equal(new RpcEndpoint.Tcp("0.0.0.0", 50061), endpoint.Listen);
        Assert.Equal(new RpcEndpoint.Tcp("127.0.0.1", 50061), endpoint.Connect);
    }

    [Theory]
    [InlineData("", 50061)]
    [InlineData("not a host", 50061)]
    [InlineData("127.0.0.1", 0)]
    [InlineData("127.0.0.1", 70000)]
    public void Unusable_tcp_setting_falls_back_to_the_pipe(string host, int port)
    {
        var endpoint = ServerProcess.ChooseEndpoint(EndpointMode.Tcp, host, port);

        Assert.Equal(endpoint.Listen, endpoint.Connect);
        Assert.Equal(ServerProcess.ChoosePipe().GetType(), endpoint.Listen.GetType());
    }

    [Fact]
    public void Pipe_setting_ignores_the_tcp_fields()
    {
        var endpoint = ServerProcess.ChooseEndpoint(EndpointMode.Pipe, "192.168.1.5", 50061);

        Assert.NotEqual(new RpcEndpoint.Tcp("192.168.1.5", 50061), endpoint.Listen);
    }

    [Fact]
    public void Pipe_is_a_short_unix_socket_or_a_free_loopback_port()
    {
        var endpoint = ServerProcess.ChoosePipe();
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
    public void Each_launch_gets_its_own_pipe()
    {
        Assert.NotEqual(ServerProcess.ChoosePipe(), ServerProcess.ChoosePipe());
    }

    [Fact]
    public void BuildLaunchCommand_names_a_hosted_provider_and_its_model_instead_of_a_model_file()
    {
        var endpoint = new RpcEndpoint.Tcp("127.0.0.1", 50053);
        var (_, hosted) = ServerProcess.BuildLaunchCommand(ModelSize.SMALL, endpoint, new ProviderChoice(ModelProvider.ChatGpt, "gpt-6.1-sol"));
        Assert.Contains("--provider chatgpt --provider-model gpt-6.1-sol", hosted, StringComparison.Ordinal);
        Assert.Contains("--modelsize SMALL", hosted, StringComparison.Ordinal);
        Assert.DoesNotContain("--model ", hosted, StringComparison.Ordinal);

        var (_, noModel) = ServerProcess.BuildLaunchCommand(ModelSize.SMALL, endpoint, new ProviderChoice(ModelProvider.ChatGpt, null));
        Assert.Contains("--provider chatgpt --rpc", noModel, StringComparison.Ordinal);

        var (_, local) = ServerProcess.BuildLaunchCommand(ModelSize.SMALL, endpoint, ProviderChoice.LocalModel);
        var (_, unnamed) = ServerProcess.BuildLaunchCommand(ModelSize.SMALL, endpoint);
        Assert.Equal(unnamed, local);
        Assert.DoesNotContain("--provider", local, StringComparison.Ordinal);
        Assert.Contains("--model Qwen3.5-4B-Q4_K_M.gguf", local, StringComparison.Ordinal);
    }

    [Fact]
    public void Wire_names_follow_the_server_and_only_shipped_providers_are_offered()
    {
        Assert.Equal("local", ModelProviders.WireName(ModelProvider.Local));
        Assert.Equal("chatgpt", ModelProviders.WireName(ModelProvider.ChatGpt));
        Assert.Equal("claude_cli", ModelProviders.WireName(ModelProvider.ClaudeCode));
        Assert.Equal([ModelProvider.Local, ModelProvider.ChatGpt], ModelProviders.Offered);
        Assert.True(new ProviderChoice(ModelProvider.ChatGpt, null).Hosted);
        Assert.False(ProviderChoice.LocalModel.Hosted);
    }
}
