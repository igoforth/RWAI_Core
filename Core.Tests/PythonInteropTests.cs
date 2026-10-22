using System.Diagnostics;

namespace AICore.Tests;

// Drives the C# transport against the real Python server and method table (with a fake model).
// Needs `uv` and the AIServer checkout; opt in with RWAI_INTEROP_TESTS=1.
public class PythonInteropTests
{
    private static bool Enabled => Environment.GetEnvironmentVariable("RWAI_INTEROP_TESTS") is not null && !OperatingSystem.IsWindows();

    private static string ServerDir => Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "AIServer"));

    // The romance again with pair knowledge: an impression in the prompt, both pairs asked, each learns a fact.
    private static async Task KnowsRoundTrip(JsonRpcTransport transport, Job.Conversation rebuffed, JobResult.Conversation unasked)
    {
        Assert.Empty(unasked.Knows ?? []);
        var knowing = rebuffed with
        {
            Key = "c2k",
            Impressions = [new Conversations.PairImpression(1, 0, "Blunt, but she means well.")],
            Knows = [new Conversations.KnowsAsk(0, 1), new Conversations.KnowsAsk(1, 0)],
        };
        var known = Assert.IsType<JobResult.Conversation>((await transport.SendAsync(new JobRequest(7, DateTime.UtcNow, SupportedLanguage.English, knowing), CancellationToken.None)).Result);
        Assert.Equal([(0, 1), (1, 0)], known.Knows!.Select(k => (k.From, k.To)));
        Assert.All(known.Knows!, k => Assert.False(string.IsNullOrWhiteSpace(k.Learned)));
    }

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
            Assert.Equal("local", transport.Server.Provider);
            Assert.Equal(1, transport.MaxConcurrentJobs);

            // English: the stub runs from the source tree, which has no translation blob for the other languages
            var request = new JobRequest(1, DateTime.UtcNow, SupportedLanguage.English, new Job.ArtDescription(123, TestArt.Piece, "Untitled", "Plain"));
            var response = await transport.SendAsync(request, CancellationToken.None);
            var art = Assert.IsType<JobResult.ArtDescription>(response.Result);
            Assert.Equal(123, art.ThingHash);
            // one structured request through the local provider, in the job's language
            Assert.Equal("Stub Title", art.Title);
            Assert.Contains("in language 6,", art.Description, StringComparison.Ordinal);

            // a sarcophagus's plate carries the one who lies in it; a book goes to describe_book
            var plate = TestArt.Piece with { Deceased = new ArtDeceased("Ana Reed", "15th of Septober, 5500", "Ana Reed. Wants: a quiet workshop.") };
            var plated = Assert.IsType<JobResult.ArtDescription>((await transport.SendAsync(new JobRequest(3, DateTime.UtcNow, SupportedLanguage.English, new Job.ArtDescription(124, plate, "Untitled", "Plain")), CancellationToken.None)).Result);
            Assert.Equal(124, plated.ThingHash);
            var book = Assert.IsType<JobResult.BookDescription>((await transport.SendAsync(new JobRequest(4, DateTime.UtcNow, SupportedLanguage.English, new Job.BookDescription(125, TestBook.Facts, "Whispers of the Void", "A cracked leather tome that smells of ash.")), CancellationToken.None)).Result);
            Assert.Equal(125, book.ThingHash);
            Assert.Equal("Stub Title", book.Title);
            Assert.Contains("in language 6,", book.Description, StringComparison.Ordinal);

            // an epitaph without a ledger and a relic legend through their own methods
            var epitaph = Assert.IsType<JobResult.Epitaph>((await transport.SendAsync(new JobRequest(5, DateTime.UtcNow, SupportedLanguage.English,
                new Job.Epitaph(126, new EpitaphFacts("Ana Reed", "female", 34, null, "5th of Aprimay, 5501", "sarcophagus"))), CancellationToken.None)).Result);
            Assert.Equal(126, epitaph.Pawn);
            Assert.Contains("in language 6,", epitaph.Text, StringComparison.Ordinal);
            var ideo = new IdeoFacts("Ashvale", null, ["Ritualist"], [new DeityFacts("Oru", "god of hearths", null)], "We keep the flame.");
            var legend = Assert.IsType<JobResult.RelicLegend>((await transport.SendAsync(new JobRequest(6, DateTime.UtcNow, SupportedLanguage.English,
                new Job.RelicLegend(12, new RelicFacts("Thorn of Ashvale", "dagger", null), ideo)), CancellationToken.None)).Result);
            Assert.Equal(12, legend.Precept);
            Assert.Contains("in language 6,", legend.Text, StringComparison.Ordinal);

            // the stub gives each text back as the prompt showed it: names as markers, which the server writes back as the
            // current names, and words lowercased
            var translation = new Job.Translation(7, "Anabel",
            [
                new Profiles.TranslationText("origin", "⟦pawn:7|Ana⟧ grew up among the reeds.", Profiles.TranslationKind.Origin, SupportedLanguage.German),
                new Profiles.TranslationText("speech", "Knapp", Profiles.TranslationKind.PersonaWord, null),
            ], new Dictionary<string, string>(StringComparer.Ordinal) { ["pawn:7"] = "Anabel" });
            var translated = Assert.IsType<JobResult.Translation>((await transport.SendAsync(new JobRequest(2, DateTime.UtcNow, SupportedLanguage.English, translation), CancellationToken.None)).Result);
            Assert.Equal("Anabel grew up among the reeds.", translated.Texts["origin"]);
            Assert.Equal("knapp", translated.Texts["speech"]);

            // a rolled fight: the ending and its word alone, the fight's budget; the stub fills the reply's schema
            var fight = new Job.Conversation("c1",
                new Conversations.ConversationTrigger("interaction", "Insult", "insult", Conversations.ConversationTier.B, 5, "Ada insults Bo.", null,
                    Conversations.ConversationCatalog.Insult.DyadSides(), Conversations.ConversationCatalog.Offered(Conversations.ConversationCatalog.Insult, -30, fightRolled: true),
                    Conversations.ConversationCatalog.Ending(fightRolled: true)),
                [new Conversations.ConversationSpeaker(412, "Ada", "female", 34, "Ada, blunt.", "Ada is eating."), new Conversations.ConversationSpeaker(977, "Bo", "male", 29, "Bo, proud.", "Bo is tired.")],
                [], "Evening.", "", Conversations.ConversationCatalog.Lines(Conversations.ConversationCatalog.Insult, fightRolled: true), [],
                ["the stew (3 hours ago)"], [new Conversations.TopicOffer(1, "a want", "a quiet workshop"), new Conversations.TopicOffer(0, "shared, 2 days ago", "the raid")]);
            var spoken = Assert.IsType<JobResult.Conversation>((await transport.SendAsync(new JobRequest(3, DateTime.UtcNow, SupportedLanguage.English, fight), CancellationToken.None)).Result);
            Assert.Equal("social_fight", spoken.Escalation);
            Assert.InRange(spoken.Lines.Count, 1, 8);
            Assert.Equal(0, spoken.Lines[0].Speaker);
            // the talked line and the topics pass the server's checks; the stub names no topic and fills the gist
            Assert.Empty(spoken.Used!);
            Assert.Equal("stub", spoken.Gist);

            // a rolled romance: its ending beside the calm word, no sides
            var romance = Conversations.ConversationCatalog.RomanceAttempt;
            var rebuffed = fight with
            {
                Key = "c2",
                Trigger = new Conversations.ConversationTrigger("interaction", romance.Def, "romance attempt", romance.Tier, romance.Severity, "Ada makes a romantic advance on Bo.", null,
                    romance.DyadSides(), Conversations.ConversationCatalog.Offered(romance, 0, fightRolled: false), Conversations.ConversationEnding.RomanceRebuffed),
                Lines = Conversations.ConversationCatalog.Lines(romance, fightRolled: false),
            };
            var voiced = Assert.IsType<JobResult.Conversation>((await transport.SendAsync(new JobRequest(4, DateTime.UtcNow, SupportedLanguage.English, rebuffed), CancellationToken.None)).Result);
            Assert.Equal("none", voiced.Escalation);
            Assert.Empty(voiced.Sides);
            await OneAndManyRoundTrip(transport, fight);
            await KnowsRoundTrip(transport, rebuffed, voiced);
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

    // a break line, one speaker alone; and a few gathered: four speakers, only the sides with a choice asked (each other
    // speaker's view of the initiator)
    private static async Task OneAndManyRoundTrip(JsonRpcTransport transport, Job.Conversation fight)
    {
        var alone = Conversations.ConversationCatalog.MentalBreak;
        var monologue = fight with
        {
            Key = "c3",
            Trigger = new Conversations.ConversationTrigger(alone.Trigger, null, alone.Def, alone.Tier, alone.Severity, "Ada is losing control (sad wander) and speaks aloud, to no one in particular.", null,
                [], Conversations.ConversationCatalog.Offered(alone, 0, fightRolled: false)),
            Speakers = [fight.Speakers[0]],
            Lines = Conversations.ConversationCatalog.Lines(alone, fightRolled: false),
            Talked = [],
            Topics = [],
        };
        var said = Assert.IsType<JobResult.Conversation>((await transport.SendAsync(new JobRequest(5, DateTime.UtcNow, SupportedLanguage.English, monologue), CancellationToken.None)).Result);
        Assert.InRange(said.Lines.Count, 1, 2);
        Assert.All(said.Lines, line => Assert.Equal(0, line.Speaker));

        // a remark of two who saw and heard a death: the senses on the wire, the lines a short exchange, no sides
        var remark = Conversations.ConversationCatalog.EventRemarkPair;
        var reaction = fight with
        {
            Key = "c3r",
            Trigger = new Conversations.ConversationTrigger(remark.Trigger, null, remark.Def, remark.Tier, remark.Severity, "Cy was killed by a raider (gunshot).", null,
                [], Conversations.ConversationCatalog.Offered(remark, 0, fightRolled: false), Perceived: [new Conversations.PerceivedBy(0, Saw: true), new Conversations.PerceivedBy(1, Saw: false)]),
            Lines = Conversations.ConversationCatalog.Lines(remark, fightRolled: false),
            Talked = [],
            Topics = [],
        };
        var reacted = Assert.IsType<JobResult.Conversation>((await transport.SendAsync(new JobRequest(9, DateTime.UtcNow, SupportedLanguage.English, reaction), CancellationToken.None)).Result);
        Assert.InRange(reacted.Lines.Count, 2, Conversations.RemarkRules.PairMaxLines);
        Assert.Equal(0, reacted.Lines[0].Speaker);
        Assert.Empty(reacted.Sides);

        var gathered = Conversations.ConversationCatalog.GroupChat;
        var four = new[] { fight.Speakers[0], fight.Speakers[1], new Conversations.ConversationSpeaker(5, "Cy", null, 20, "Cy.", ""), new Conversations.ConversationSpeaker(6, "Dee", "female", 31, "Dee.", "Dee is dancing.") };
        var group = fight with
        {
            Key = "c4",
            Trigger = new Conversations.ConversationTrigger(gathered.Trigger, "Chitchat", "chitchat", gathered.Tier, gathered.Severity, "Ada gets a conversation going with Bo, Cy and Dee.", null,
                [.. gathered.Sides(four.Length).Where(side => side.HasChoice)], Conversations.ConversationCatalog.Offered(gathered, 0, fightRolled: false)),
            Speakers = four,
            Lines = Conversations.ConversationCatalog.Lines(gathered, fightRolled: false, four.Length),
            Topics = [new Conversations.TopicOffer(3, "a want", "a dance floor")],
        };
        var chatted = Assert.IsType<JobResult.Conversation>((await transport.SendAsync(new JobRequest(6, DateTime.UtcNow, SupportedLanguage.English, group), CancellationToken.None)).Result);
        Assert.InRange(chatted.Lines.Count, 3, 8);
        Assert.Equal(0, chatted.Lines[0].Speaker);
        Assert.All(chatted.Lines, line => Assert.InRange(line.Speaker, 0, 3));
        Assert.Equal([(1, 0), (2, 0), (3, 0)], chatted.Sides.Select(side => (side.From, side.To)));
        Assert.Equal("none", chatted.Escalation);

        // the group with pair knowledge: an impression of the initiator in the prompt, only the initiator's pairs asked
        var knowing = group with
        {
            Key = "c4k",
            Impressions = [new Conversations.PairImpression(2, 0, "Ada deals fair.")],
            Knows = Conversations.AcquaintanceRules.Pairs(four.Length),
        };
        var known = Assert.IsType<JobResult.Conversation>((await transport.SendAsync(new JobRequest(8, DateTime.UtcNow, SupportedLanguage.English, knowing), CancellationToken.None)).Result);
        Assert.Equal([(0, 1), (1, 0), (0, 2), (2, 0), (0, 3), (3, 0)], known.Knows!.Select(k => (k.From, k.To)));
        Assert.Equal([(1, 0), (2, 0), (3, 0)], known.Sides.Select(side => (side.From, side.To)));
    }
}

// Two jobs at once through the real server on a provider that answers two at once (the Claude Code stub, whose art
// request takes a moment and names how many ran together): hello reports the concurrency, JobClient keeps both in
// flight, and the server's job gate lets both run.
public class PythonConcurrencyInteropTests
{
    private static bool Enabled => Environment.GetEnvironmentVariable("RWAI_INTEROP_TESTS") is not null && !OperatingSystem.IsWindows();

    private static string ServerDir => Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "AIServer"));

    [Fact]
    public async Task Two_jobs_run_at_once_on_a_provider_that_answers_two()
    {
        if (!Enabled) return;

        var socket = Path.Combine(Path.GetTempPath(), $"rwai-interop-pair-{Environment.ProcessId}.sock");
        var endpoint = new RpcEndpoint.Unix(socket);
        var root = Path.Combine(Path.GetTempPath(), $"rwai-interop-pair-root-{Environment.ProcessId}");
        using var server = Process.Start(new ProcessStartInfo("uv", $"run python tests/support/rpc_stub_server.py {endpoint} \"{root}\" claude_cli")
        {
            WorkingDirectory = ServerDir,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            UseShellExecute = false,
        })!;
        var stderr = server.StandardError.ReadToEndAsync();
        try
        {
            var transport = new JsonRpcTransport(endpoint, "test", new JsonRpcTransport.Options(
                TimeSpan.FromSeconds(60), TimeSpan.FromMilliseconds(200), TimeSpan.FromMilliseconds(200), TimeSpan.FromSeconds(10)));
            await using var client = new JobClient { Transport = transport };
            await client.UpdateRunningStateAsync(true);
            Assert.Equal(2, transport.MaxConcurrentJobs);
            Assert.Equal(2, client.MaxConcurrentJobs);

            var descriptions = new System.Collections.Concurrent.ConcurrentBag<string>();
            var both = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            for (var hash = 1; hash <= 2; hash++)
            {
                Assert.True(client.AddJob<JobResult.ArtDescription>(new Job.ArtDescription(hash, TestArt.Piece, "Untitled", "Plain"), art =>
                {
                    descriptions.Add(art.Description ?? "");
                    if (descriptions.Count == 2) both.SetResult();
                    return Task.CompletedTask;
                }));
            }
            await both.Task.WaitAsync(TimeSpan.FromSeconds(30));
            Assert.Contains(descriptions, d => d.Contains("Peak 2.", StringComparison.Ordinal));
            // the server picks the model per task and reports the table the card shows
            var tiers = (await transport.ProviderStatusAsync(CancellationToken.None)).TierModels!;
            Assert.Equal(["fast:haiku", "balanced:sonnet", "strong:opus"], tiers.Select(t => $"{t.Tier}:{t.Model}"));

            // the copy RimWorldAI installed is uninstalled: the record and the live status both say none is left
            Assert.True((await transport.ProviderAccountAsync("claude_cli", CancellationToken.None)).Managed);
            var removed = await transport.ProviderUninstallAsync(CancellationToken.None);
            Assert.True(removed.SignedOut);
            Assert.Equal(("claude_cli", false, false, false), (removed.Account.Name, removed.Account.Installed, removed.Account.Managed, removed.Account.SignedIn));
            var after = await transport.ProviderStatusAsync(CancellationToken.None);
            Assert.Equal((false, false, "unavailable"), (after.Ready, after.NeedsLogin, after.Limit));
            var again = await Assert.ThrowsAsync<JsonRpcException>(() => transport.ProviderUninstallAsync(CancellationToken.None));
            Assert.Contains("RimWorldAI", again.Message, StringComparison.Ordinal);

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
            // the stub judges the first open and the second close
            Assert.Equal(["open", "close"], result.Events.Select(e => e.Openness));
            Assert.Equal("Ana sorted 2 events.", result.Memory);
            Assert.Equal(2, AICore.Perception.ConsolidationLedger.Apply(session, request, result, 400));
            await session.FlushAsync();
            Assert.Equal([third, second], session.Query.SalienceForPawn(pawn).Select(s => s.EventSeq));
            Assert.Equal([Ledger.MemoryOpenness.Close, Ledger.MemoryOpenness.Open], session.Query.SalienceForPawn(pawn).Select(s => s.Openness!.Value));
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
