namespace AICore.Tests;

public class ServerManagerTests
{
    [Fact]
    public void Launch_command_goes_through_a_shell_and_passes_the_model_size()
    {
        var (fileName, arguments) = ServerManager.BuildLaunchCommand(AICoreSettings.ModelSize.SMALL);

        Assert.EndsWith("AIServer.pyz --loglevel INFO --modelsize SMALL", arguments, StringComparison.Ordinal);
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
}
