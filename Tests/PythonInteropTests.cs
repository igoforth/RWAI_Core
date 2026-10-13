using System.Diagnostics;

namespace AICore.Tests;

// Drives the C# transport against the real Python server and method table (with a fake model).
// Needs `uv` and the AIServer checkout; opt in with RWAI_INTEROP_TESTS=1.
public class PythonInteropTests
{
    private static bool Enabled => Environment.GetEnvironmentVariable("RWAI_INTEROP_TESTS") is not null && !OperatingSystem.IsWindows();

    private static string ServerDir => Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "AIServer"));

    [Fact]
    public async Task Hello_job_ping_and_shutdown_round_trip_through_the_real_server()
    {
        if (!Enabled) return;

        var socket = Path.Combine(Path.GetTempPath(), $"rwai-interop-{Environment.ProcessId}.sock");
        var endpoint = new RpcEndpoint.Unix(socket);
        var root = Path.Combine(Path.GetTempPath(), $"rwai-interop-root-{Environment.ProcessId}");
        using var server = Process.Start(new ProcessStartInfo("uv", $"run python tests/support/rpc_stub_server.py {endpoint} \"{root}\"")
        {
            WorkingDirectory = ServerDir,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            UseShellExecute = false,
        })!;
        var stderr = server.StandardError.ReadToEndAsync();
        try
        {
            await using var transport = new JsonRpcTransport(endpoint, "test", new JsonRpcTransport.Options(
                TimeSpan.FromSeconds(60), TimeSpan.FromMilliseconds(200), TimeSpan.FromMilliseconds(200), TimeSpan.FromSeconds(10)));

            await transport.ConnectAsync(CancellationToken.None);
            Assert.True(transport.Ready);
            Assert.Equal(1, transport.Server!.ProtocolVersion);
            Assert.Equal("mini", transport.Server.ModelSize);

            var request = new JobRequest { JobId = 1, Language = SupportedLanguage.Japanese, ArtDescription = new ArtDescriptionJob(123, "<saveable/>", "Untitled", "Plain") };
            var response = await transport.SendAsync(request, CancellationToken.None);
            Assert.Equal(123, response.ArtDescription!.ThingHash);
            Assert.Equal("Named Untitled", response.ArtDescription.Title);
            Assert.Equal("Plain (language 13)", response.ArtDescription.Description);

            await Task.Delay(500); // a few heartbeats
            Assert.True(transport.IsConnected);

            Assert.True(await transport.ShutdownServerAsync(TimeSpan.FromSeconds(5)));
            Assert.True(await Task.Run(() => server.WaitForExit(10_000)), "server did not exit on shutdown: " + await stderr);
        }
        finally
        {
            if (!server.HasExited) server.Kill(entireProcessTree: true);
            if (File.Exists(socket)) File.Delete(socket);
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }
}
