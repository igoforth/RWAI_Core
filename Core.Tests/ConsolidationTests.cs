using System.Text.Json;
using AICore.Ledger;
using AICore.Perception;

namespace AICore.Tests;

public class LullDetectorTests
{
    private const int Pawn = 7;
    private static readonly LullPolicy Policy = LullPolicy.Default;

    // Observes from start to end every step ticks with a fixed sleep state; returns the first lull and its tick.
    private static (LullReason? Reason, long Tick) Run(LullDetector detector, long start, long end, bool asleep, bool online = true, long step = 500)
    {
        for (var tick = start; tick <= end; tick += step)
        {
            if (detector.Observe(Pawn, tick, asleep, online) is { } reason) return (reason, tick);
        }
        return (null, end);
    }

    [Fact]
    public void Falling_asleep_is_a_lull_once_the_sleep_settles()
    {
        var detector = new LullDetector();
        Assert.Null(detector.Observe(Pawn, 0, asleep: false, online: true));
        Assert.Null(Run(detector, 500, Policy.MinIntervalTicks, asleep: false).Reason);

        var onset = Policy.MinIntervalTicks + 1_000;
        Assert.Null(detector.Observe(Pawn, onset, asleep: true, online: true));
        Assert.Null(detector.Observe(Pawn, onset + Policy.SettleTicks - 1, asleep: true, online: true));
        Assert.Equal(LullReason.Sleep, detector.Observe(Pawn, onset + Policy.SettleTicks, asleep: true, online: true));
        Assert.True(detector.InFlight(Pawn));
    }

    [Fact]
    public void One_sleep_gives_one_lull_and_the_next_waits_for_the_next_sleep()
    {
        var detector = new LullDetector();
        _ = detector.Observe(Pawn, 0, false, true);
        var onset = Policy.MinIntervalTicks;
        _ = detector.Observe(Pawn, onset, true, true);
        var fired = onset + Policy.SettleTicks;
        Assert.Equal(LullReason.Sleep, detector.Observe(Pawn, fired, true, true));
        detector.Completed(Pawn, fired);

        Assert.Null(Run(detector, fired + 500, fired + 20_000, asleep: true).Reason);
        Assert.Null(Run(detector, fired + 20_500, fired + 50_000, asleep: false).Reason);
        var next = fired + 50_500;
        Assert.Equal((LullReason.Sleep, next + Policy.SettleTicks), Run(detector, next, next + 10_000, asleep: true));
    }

    [Fact]
    public void A_nap_soon_after_a_consolidation_waits_for_the_minimum_interval()
    {
        var detector = new LullDetector();
        detector.Seed(Pawn, 0);
        Assert.Null(detector.Observe(Pawn, 10_000, true, true));
        Assert.Equal((LullReason.Sleep, Policy.MinIntervalTicks), Run(detector, 10_500, 40_000, asleep: true));
    }

    [Fact]
    public void A_pawn_that_does_not_sleep_consolidates_after_a_quiet_spell()
    {
        var detector = new LullDetector();
        _ = detector.Observe(Pawn, 0, false, true);
        detector.Perceived(Pawn, Policy.SleeplessTicks - 5_000, 7);
        detector.Perceived(Pawn, Policy.SleeplessTicks, 3);
        var (reason, tick) = Run(detector, 500, Policy.HardCapTicks, asleep: false);
        Assert.Equal(LullReason.Quiet, reason);
        Assert.Equal(Policy.SleeplessTicks - 5_000 + Policy.QuietTicks, tick);
    }

    [Fact]
    public void The_hard_cap_fires_when_neither_sleep_nor_quiet_comes()
    {
        var detector = new LullDetector();
        _ = detector.Observe(Pawn, 0, false, true);
        for (var t = 0L; t < Policy.HardCapTicks + 10_000; t += 5_000) detector.Perceived(Pawn, t, 9);
        Assert.Equal((LullReason.HardCap, Policy.HardCapTicks), Run(detector, 500, Policy.HardCapTicks + 5_000, asleep: false));
    }

    [Fact]
    public void An_offline_server_holds_the_lull_until_it_returns_while_the_pawn_still_sleeps()
    {
        var detector = new LullDetector();
        detector.Seed(Pawn, -Policy.MinIntervalTicks);
        _ = detector.Observe(Pawn, 0, true, online: false);
        Assert.Null(Run(detector, 500, 10_000, asleep: true, online: false).Reason);
        Assert.False(detector.InFlight(Pawn));
        Assert.Equal(LullReason.Sleep, detector.Observe(Pawn, 10_500, true, online: true));
    }

    [Fact]
    public void A_sleep_missed_while_offline_is_caught_up_at_the_next_lull()
    {
        var detector = new LullDetector();
        detector.Seed(Pawn, -Policy.MinIntervalTicks);
        Assert.Null(Run(detector, 0, 20_000, asleep: true, online: false).Reason);
        Assert.Null(Run(detector, 20_500, 50_000, asleep: false, online: true).Reason);
        Assert.Equal(LullReason.Sleep, Run(detector, 50_500, 60_000, asleep: true).Reason);
    }

    [Fact]
    public void A_seed_from_the_ledger_carries_the_hard_cap_across_a_reload()
    {
        var detector = new LullDetector();
        detector.Seed(Pawn, 1_000);
        Assert.Equal((LullReason.HardCap, 1_000 + Policy.HardCapTicks), Run(detector, 100_000, 200_000, asleep: false, step: 1_000));
    }

    [Fact]
    public void A_job_that_never_answers_frees_the_pawn_after_the_expiry_and_a_failure_frees_it_at_once()
    {
        var detector = new LullDetector();
        detector.Seed(Pawn, -Policy.HardCapTicks);
        Assert.Equal(LullReason.HardCap, detector.Observe(Pawn, 0, false, true));
        Assert.Null(detector.Observe(Pawn, Policy.InFlightExpiryTicks - 1, false, true));
        Assert.Equal(LullReason.HardCap, detector.Observe(Pawn, Policy.InFlightExpiryTicks, false, true));
        detector.Failed(Pawn);
        Assert.False(detector.InFlight(Pawn));
    }

    [Fact]
    public void A_held_pawn_never_lulls_until_released()
    {
        var detector = new LullDetector();
        _ = detector.Observe(Pawn, 0, false, true);
        detector.Hold(Pawn, 0);
        Assert.True(detector.InFlight(Pawn));
        Assert.Null(Run(detector, 500, Policy.HardCapTicks + Policy.InFlightExpiryTicks * 2, asleep: true).Reason);

        var end = Policy.HardCapTicks + (Policy.InFlightExpiryTicks * 2);
        detector.Release(Pawn, end, completed: true);
        Assert.False(detector.InFlight(Pawn));
        Assert.Null(detector.Observe(Pawn, end + 500, true, true));
    }

    [Fact]
    public void Clear_forgets_every_pawn()
    {
        var detector = new LullDetector();
        _ = detector.Observe(Pawn, 0, false, true);
        detector.Clear();
        Assert.Equal(0, detector.Tracked);
    }
}

public class ConsolidationLedgerTests : LedgerTest
{
    private const int Pawn = 7;

    private static EventEnvelope Seen(long tick, int severity, string text, params int[] pawns) =>
        new(tick, severity, new EventPayload.Note(text), [.. pawns.Select(p => new EventPawn(p, PawnRole.Witness))]);

    [Fact]
    public async Task Plan_covers_the_pawns_events_after_its_last_consolidation()
    {
        await using var session = OpenSession(OpenFile());
        var first = session.Append(Seen(10, 5, "a", Pawn));
        _ = session.Append(Seen(20, 5, "other pawn", 8));
        var third = session.Append(Seen(30, 9, "b", Pawn, 8));
        await session.FlushAsync();

        var plan = ConsolidationLedger.Plan(session, Pawn);
        Assert.Equal((0L, third, 2, (PawnMemoryState?)null), (plan.SinceSeq, plan.ThroughSeq, plan.Count, plan.Previous));

        _ = session.SetState(PawnMemoryState.Kind, PawnMemoryState.Key(Pawn), new PawnMemoryState("old", first, 15, 1).ToJson());
        await session.FlushAsync();
        var next = ConsolidationLedger.Plan(session, Pawn);
        Assert.Equal((first, third, 1), (next.SinceSeq, next.ThroughSeq, next.Count));
        Assert.Equal("old", next.Previous?.Text);

        _ = session.SetState(PawnMemoryState.Kind, PawnMemoryState.Key(Pawn), new PawnMemoryState("all", third, 40, 1).ToJson());
        await session.FlushAsync();
        var none = ConsolidationLedger.Plan(session, Pawn);
        Assert.Equal((third, third, 0), (none.SinceSeq, none.ThroughSeq, none.Count));
    }

    [Fact]
    public async Task Apply_writes_one_salience_row_per_valid_score_and_the_memory_row()
    {
        await using var session = OpenSession(OpenFile());
        var before = session.Append(Seen(5, 5, "before the window", Pawn));
        var a = session.Append(Seen(10, 5, "a", Pawn));
        var b = session.Append(Seen(20, 8, "b", Pawn));
        await session.FlushAsync();
        var request = new ConsolidationRequest(Pawn, before, b, 2, null);
        var result = new JobResult.Consolidation(Pawn, b,
        [
            new ScoredEvent(a, 3, "fleeting", "a passing scare"),
            new ScoredEvent(b, 9, "Lasting", "lost a friend", "private"),
            new ScoredEvent(b, 1, "ordinary", "repeat of b is ignored"),
            new ScoredEvent(before, 5, "ordinary", "outside the window"),
            new ScoredEvent(b + 100, 5, "ordinary", "past the window"),
            new ScoredEvent(a, 11, "ordinary", "out of range"),
            new ScoredEvent(a, 4, "forever", "unknown class"),
        ], "  Ana still grieves for Bo.  ");

        var scored = ConsolidationLedger.Apply(session, request, result, 30, language: SupportedLanguage.German);
        await session.FlushAsync();

        Assert.Equal(2, scored);
        var rows = session.Query.SalienceForPawn(Pawn);
        Assert.Equal([(b, 9, MemoryDecay.Lasting, "lost a friend"), (a, 3, MemoryDecay.Fleeting, "a passing scare")],
            rows.Select(r => (r.EventSeq, r.Score, r.Decay, r.Reason)));
        // a judged word is stored; a verdict without one (an older server) is left not judged
        Assert.Equal([MemoryOpenness.Private, (MemoryOpenness?)null], rows.Select(r => r.Openness));
        var memory = PawnMemoryState.FromJson(session.LatestState(PawnMemoryState.Kind, "7")!.PayloadJson);
        Assert.Equal(new PawnMemoryState("Ana still grieves for Bo.", b, 30, 2, SupportedLanguage.German), memory);
        var after = ConsolidationLedger.Plan(session, Pawn);
        Assert.Equal((b, b, 0), (after.SinceSeq, after.ThroughSeq, after.Count));
        Assert.Equal([(Pawn, 30L)], ConsolidationLedger.ConsolidatedTicks(session));
    }

    [Fact]
    public async Task An_empty_memory_keeps_the_previous_text_and_a_result_for_another_pawn_is_refused()
    {
        await using var session = OpenSession(OpenFile());
        var a = session.Append(Seen(10, 5, "a", Pawn));
        var request = new ConsolidationRequest(Pawn, 0, a, 1, new PawnMemoryState("kept", 0, 0, 0));
        _ = ConsolidationLedger.Apply(session, request, new JobResult.Consolidation(Pawn, a, [], " "), 20);
        Assert.Equal("kept", PawnMemoryState.FromJson(session.LatestState(PawnMemoryState.Kind, "7")!.PayloadJson)!.Text);
        _ = Assert.Throws<ArgumentException>(() => ConsolidationLedger.Apply(session, request, new JobResult.Consolidation(8, a, [], "x"), 20));
    }

    [Fact]
    public async Task A_rebuild_splits_the_whole_history_into_windows_oldest_first()
    {
        await using var session = OpenSession(OpenFile());
        var seqs = new List<long>();
        for (var i = 0; i < 7; i++)
        {
            seqs.Add(session.Append(Seen(10 * (i + 1), 5, $"e{i}", Pawn)));
            _ = session.Append(Seen(10 * (i + 1), 5, "other pawn", 8));
        }
        // a memory row through the newest event: an ordinary plan has nothing left, a rebuild starts over
        _ = session.SetState(PawnMemoryState.Kind, PawnMemoryState.Key(Pawn), new PawnMemoryState("old text", seqs[^1], 80, 7).ToJson());
        await session.FlushAsync();
        Assert.Equal(0, ConsolidationLedger.Plan(session, Pawn).Count);

        var windows = ConsolidationLedger.PlanRebuild(session, Pawn, windowSize: 3);

        Assert.Equal([(0L, seqs[2], 3), (seqs[2], seqs[5], 3), (seqs[5], seqs[6], 1)], windows.Select(w => (w.SinceSeq, w.ThroughSeq, w.Count)));
        Assert.All(windows, w => Assert.Null(w.Previous));
        Assert.Equal((0L, seqs[6], 7), Assert.Single(ConsolidationLedger.PlanRebuild(session, Pawn)) is var whole ? (whole.SinceSeq, whole.ThroughSeq, whole.Count) : default);
        Assert.Empty(ConsolidationLedger.PlanRebuild(session, 404));
    }

    [Fact]
    public async Task A_rebuild_window_starts_from_the_memory_the_run_wrote_before_it()
    {
        await using var session = OpenSession(OpenFile());
        var a = session.Append(Seen(10, 5, "a", Pawn));
        var b = session.Append(Seen(20, 5, "b", Pawn));
        _ = session.SetState(PawnMemoryState.Kind, PawnMemoryState.Key(Pawn), new PawnMemoryState("old text", b, 30, 2).ToJson());
        await session.FlushAsync();
        var windows = ConsolidationLedger.PlanRebuild(session, Pawn, windowSize: 1);

        Assert.Null(ConsolidationLedger.RebuiltSoFar(session, windows[0]));
        Assert.Null(ConsolidationLedger.RebuiltSoFar(session, windows[1]));

        _ = ConsolidationLedger.Apply(session, windows[0], new JobResult.Consolidation(Pawn, a, [new ScoredEvent(a, 6, "lasting", "new verdict")], "Ana anew."), 40);
        Assert.Equal("Ana anew.", ConsolidationLedger.RebuiltSoFar(session, windows[1])?.Text);
        await session.FlushAsync();
        Assert.Equal((6, MemoryDecay.Lasting), session.Query.LatestSalience(Pawn, a) is { } row ? (row.Score, row.Decay) : default);
    }

    [Fact]
    public void Decay_names_parse_case_insensitively_and_numbers_are_refused()
    {
        Assert.True(ConsolidationLedger.TryDecay("permanent", out var permanent));
        Assert.Equal(MemoryDecay.Permanent, permanent);
        Assert.False(ConsolidationLedger.TryDecay("2", out _));
        Assert.False(ConsolidationLedger.TryDecay(null, out _));
        Assert.False(ConsolidationLedger.TryDecay("forever", out _));
    }

    [Fact]
    public void Memory_state_round_trips_in_snake_case()
    {
        var json = new PawnMemoryState("text", 12, 3400, 5).ToJson();
        Assert.Equal("{\"text\":\"text\",\"consolidated_through_seq\":12,\"consolidated_tick\":3400,\"scored\":5}", json);
        Assert.Equal(new PawnMemoryState("text", 12, 3400, 5), PawnMemoryState.FromJson(json));
        Assert.Null(PawnMemoryState.FromJson("not json"));
    }
}

public class ConsolidationTransportTests
{
    [Fact]
    public async Task Consolidate_maps_the_job_onto_the_wire_and_back()
    {
        await using var server = FakeRpcServer.Start(r => r.Method == "consolidate"
            ? Task.FromResult(FakeRpcServer.Json(new
            {
                pawn = 7,
                through_seq = 42,
                events = new[] { new { seq = 40, score = 8, decay = "lasting", reason = "saw a friend fall", openness = "close" } },
                memory = "Ana remembers the raid.",
            }))
            : FakeRpcServer.Standard(r));
        await using var transport = new JsonRpcTransport(server.Endpoint, "1", new JsonRpcTransport.Options(TimeSpan.FromSeconds(5), TimeSpan.FromMilliseconds(50), TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(5)));
        await transport.ConnectAsync(CancellationToken.None);
        var chain = new TimelineChain([("tl-b", long.MaxValue), ("tl-a", 30)]);
        var job = new Job.Consolidation("/tmp/world.db", chain, 7, 10, 42, 40, 123_456, new PawnFacts("Ana", 31, "female", ["Kind", "Tough"], 64));

        var response = await transport.SendAsync(new JobRequest(5, DateTime.UtcNow, SupportedLanguage.French, job), CancellationToken.None);

        var result = Assert.IsType<JobResult.Consolidation>(response.Result);
        Assert.Equal((7, 42L, "Ana remembers the raid."), (result.Pawn, result.ThroughSeq, result.Memory));
        Assert.Equal(new ScoredEvent(40, 8, "lasting", "saw a friend fall", "close"), Assert.Single(result.Events));
        var wire = Assert.Single(server.Requests, r => r.Method == "consolidate").Params!.Value;
        Assert.Equal("/tmp/world.db", wire.GetProperty("ledger_path").GetString());
        Assert.Equal(JsonValueKind.Array, wire.GetProperty("chain").ValueKind);
        Assert.Equal("tl-b", wire.GetProperty("chain")[0][0].GetString());
        Assert.Equal(long.MaxValue, wire.GetProperty("chain")[0][1].GetInt64());
        Assert.Equal(30, wire.GetProperty("chain")[1][1].GetInt64());
        Assert.Equal((7, 10L, 42L, 40, 123_456L), (wire.GetProperty("pawn").GetInt32(), wire.GetProperty("since_seq").GetInt64(), wire.GetProperty("through_seq").GetInt64(), wire.GetProperty("max_events").GetInt32(), wire.GetProperty("now_tick").GetInt64()));
        Assert.Equal(("Ana", 31, "female", 64), (wire.GetProperty("name").GetString(), wire.GetProperty("age").GetInt32(), wire.GetProperty("gender").GetString(), wire.GetProperty("mood").GetInt32()));
        Assert.Equal(["Kind", "Tough"], wire.GetProperty("traits").EnumerateArray().Select(t => t.GetString()));
        Assert.Equal((int)SupportedLanguage.French, wire.GetProperty("language").GetInt32());
        Assert.False(wire.GetProperty("rebuild").GetBoolean());

        _ = await transport.SendAsync(new JobRequest(6, DateTime.UtcNow, SupportedLanguage.French, job with { Rebuild = true }), CancellationToken.None);
        Assert.True(server.Requests.Last(r => r.Method == "consolidate").Params!.Value.GetProperty("rebuild").GetBoolean());
    }
}
