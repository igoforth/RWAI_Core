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
            Assert.Equal("local", transport.Server.Provider);

            var request = new JobRequest(1, DateTime.UtcNow, SupportedLanguage.Japanese, new Job.ArtDescription(123, "<saveable/>", "Untitled", "Plain"));
            var response = await transport.SendAsync(request, CancellationToken.None);
            var art = Assert.IsType<JobResult.ArtDescription>(response.Result);
            Assert.Equal(123, art.ThingHash);
            Assert.Equal("Named Untitled", art.Title);
            Assert.Equal("Plain (language 13)", art.Description);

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

// One consolidation through the real server: the C# side writes a ledger, the server reads the window from the file
// through the chain with its own grammar and prompt (the stub only stands in for the model), and the result applies
// back as salience rows and the memory row. Opt in with RWAI_INTEROP_TESTS=1.
public class PythonConsolidationInteropTests : LedgerTest
{
    [Fact]
    public async Task A_consolidation_round_trips_through_the_real_server_and_applies()
    {
        if (Environment.GetEnvironmentVariable("RWAI_INTEROP_TESTS") is null || OperatingSystem.IsWindows()) return;

        await using var session = OpenSession(OpenFile());
        const int pawn = 7;
        long Seen(long tick, int severity, string text) =>
            session.Append(new AICore.Ledger.EventEnvelope(tick, severity, new AICore.Ledger.EventPayload.Note(text), new AICore.Ledger.EventPawn(pawn, AICore.Ledger.PawnRole.Witness)));
        var first = Seen(100, 3, "a quiet meal");
        var second = Seen(200, 9, "a friend fell in the raid");
        var third = Seen(300, 5, "a long night watch");
        await session.FlushAsync();
        var request = AICore.Perception.ConsolidationLedger.Plan(session, pawn);
        Assert.Equal((0L, third, 3), (request.SinceSeq, request.ThroughSeq, request.Count));

        var socket = Path.Combine(Path.GetTempPath(), $"rwai-interop-c-{Environment.ProcessId}.sock");
        var endpoint = new RpcEndpoint.Unix(socket);
        var root = Path.Combine(Path.GetTempPath(), $"rwai-interop-c-root-{Environment.ProcessId}");
        using var server = Process.Start(new ProcessStartInfo("uv", $"run python tests/support/rpc_stub_server.py {endpoint} \"{root}\"")
        {
            WorkingDirectory = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "AIServer")),
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            UseShellExecute = false,
        })!;
        var stderr = server.StandardError.ReadToEndAsync();
        try
        {
            await using var transport = new JsonRpcTransport(endpoint, "test", new JsonRpcTransport.Options(
                TimeSpan.FromSeconds(60), TimeSpan.FromMilliseconds(200), TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(10)));
            await transport.ConnectAsync(CancellationToken.None);

            var job = new Job.Consolidation(session.File.Path, session.Chain, pawn, request.SinceSeq, request.ThroughSeq, 2, 400,
                new PawnFacts("Ana", 31, "female", ["Kind"], 60));
            var response = await transport.SendAsync(new JobRequest(1, DateTime.UtcNow, SupportedLanguage.English, job), CancellationToken.None);
            var result = Assert.IsType<JobResult.Consolidation>(response.Result);

            // max 2 events: the two most severe, oldest first, scored 1 and 2 by the stub
            Assert.Equal([(second, 1), (third, 2)], result.Events.Select(e => (e.Seq, e.Score)));
            Assert.Equal("Ana sorted 2 events.", result.Memory);
            Assert.Equal(2, AICore.Perception.ConsolidationLedger.Apply(session, request, result, 400));
            await session.FlushAsync();
            Assert.Equal([third, second], session.Query.SalienceForPawn(pawn).Select(s => s.EventSeq));
            Assert.Null(session.Query.LatestSalience(pawn, first));
            Assert.Equal(third, AICore.Perception.ConsolidationLedger.Plan(session, pawn).SinceSeq);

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
