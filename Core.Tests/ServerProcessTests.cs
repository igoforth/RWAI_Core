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
    public void The_chosen_endpoint_is_a_pipe_the_mod_both_launches_on_and_connects_to()
    {
        var endpoint = ServerProcess.ChooseEndpoint();
        Assert.Equal(endpoint.Listen, endpoint.Connect);
        Assert.Equal(ServerProcess.ChoosePipe().GetType(), endpoint.Listen.GetType());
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
        // a hosted provider loads no model file, so the tier stays off its command line
        Assert.DoesNotContain("--modelsize", hosted, StringComparison.Ordinal);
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
        Assert.Equal("custom", ModelProviders.WireName(ModelProvider.CustomServer));
        Assert.Equal([ModelProvider.Local, ModelProvider.ChatGpt, ModelProvider.ClaudeCode, ModelProvider.CustomServer], ModelProviders.Offered);
        var (_, custom) = ServerProcess.BuildLaunchCommand(ModelSize.MINI, new RpcEndpoint.Tcp("127.0.0.1", 1), new ProviderChoice(ModelProvider.CustomServer, "qwen-local"));
        Assert.Contains("--provider custom --provider-model qwen-local", custom, StringComparison.Ordinal);
        // Claude Code is a program on the player's machine: no model file, the alias travels as the provider model
        var (_, claude) = ServerProcess.BuildLaunchCommand(ModelSize.MINI, new RpcEndpoint.Tcp("127.0.0.1", 1), new ProviderChoice(ModelProvider.ClaudeCode, "sonnet"));
        Assert.Contains("--provider claude_cli --provider-model sonnet", claude, StringComparison.Ordinal);
        Assert.DoesNotContain("--model ", claude, StringComparison.Ordinal);
        var (_, claudeDefault) = ServerProcess.BuildLaunchCommand(ModelSize.MINI, new RpcEndpoint.Tcp("127.0.0.1", 1), new ProviderChoice(ModelProvider.ClaudeCode, null));
        Assert.Contains("--provider claude_cli --rpc", claudeDefault, StringComparison.Ordinal);
        Assert.True(new ProviderChoice(ModelProvider.ChatGpt, null).Hosted);
        Assert.False(ProviderChoice.LocalModel.Hosted);
    }
}
