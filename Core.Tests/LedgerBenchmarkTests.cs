using System.Diagnostics;
using System.Globalization;
using AICore.Ledger;
using Xunit.Abstractions;

namespace AICore.Tests;

// The synthetic generator behind STORAGE.md 4.7: a million events over a five-deep timeline chain, measured on the
// real SQLite. Opt in with RWAI_LEDGER_BENCH=1; it takes a few minutes and a gigabyte of temp space.
public class LedgerBenchmarkTests(ITestOutputHelper output) : LedgerTest
{
    private const int Timelines = 5;
    private const int EventsPerTimeline = 200_000;
    private const int SavedPerTimeline = 150_000;
    private const int Pawns = 200;

    private static bool Enabled => Environment.GetEnvironmentVariable("RWAI_LEDGER_BENCH") is not null;

    private void Report(string line)
    {
        output.WriteLine(line);
        Console.WriteLine(line);
    }

    [Fact]
    public async Task Million_events_over_a_five_deep_chain()
    {
        if (!Enabled) return;

        var file = OpenFile("bench");
        var random = new Random(12345);
        SaveToken? token = null;
        var insert = Stopwatch.StartNew();
        var expectedVisible = 0L;
        // Each timeline saves part way and plays on, so the next load forks; the last one saves at its end, so the
        // leaf session continues it and the chain is exactly Timelines deep.
        for (var t = 0; t < Timelines; t++)
        {
            await using var session = OpenSession(file, token);
            Assert.Equal(t == 0 ? TimelineOutcome.Created : TimelineOutcome.Forked, session.Resolution.Outcome);
            var tick = 0L;
            long watermark = 0;
            var savedAt = t == Timelines - 1 ? EventsPerTimeline : SavedPerTimeline;
            for (var i = 0; i < EventsPerTimeline; i++)
            {
                tick += random.Next(1, 20);
                var envelope = Generate(random, i, tick);
                var seq = session.Append(envelope);
                // a third of the events matter to their first pawn, as the scoring job would record
                if (random.Next(0, 3) == 0)
                    _ = session.SetSalience(envelope.Pawns[0].Pawn, seq, random.Next(0, 11), (MemoryDecay)random.Next(0, 4), "bench");
                if (i + 1 == savedAt)
                    watermark = session.SavePoint($"save {t}", DateTime.UtcNow, TimeSpan.FromMinutes(1));
            }
            await session.FlushAsync();
            Assert.False(session.WriterFaulted, session.WriterFault);
            expectedVisible += savedAt;
            token = new SaveToken(session.TimelineId, watermark);
        }
        insert.Stop();
        var total = Timelines * EventsPerTimeline;
        Report($"insert: {total:N0} events in {insert.Elapsed.TotalSeconds:0.0} s = {total / insert.Elapsed.TotalSeconds:N0} events/s (batches of {LedgerWriter.MaxBatch})");

        var size = new FileInfo(file.Path).Length + (File.Exists(file.Path + "-wal") ? new FileInfo(file.Path + "-wal").Length : 0);
        Report($"file: {size / 1024.0 / 1024.0:0.0} MB for {total:N0} events ({size / (double)total:0} bytes/event including event_pawns and indexes)");

        var open = Stopwatch.StartNew();
        await using var leaf = OpenSession(file, token);
        open.Stop();
        Assert.Equal(TimelineOutcome.Continued, leaf.Resolution.Outcome);
        Assert.Equal(Timelines, leaf.Chain.Depth);
        Report($"chain depth {leaf.Chain.Depth}; open (quick_check, resolve, chain, projection of {leaf.Projection.Count:N0} entries) in {open.ElapsedMilliseconds} ms");
        var query = leaf.Query;

        var visible = Time(query.CountVisibleEvents, out var countMs);
        Report($"ancestry predicate: COUNT(*) over the chain = {visible:N0} (expected {expectedVisible:N0}) in {countMs:0} ms");
        Assert.Equal(expectedVisible, visible);

        var byKind = Time(query.CountByKind, out var groupMs);
        Report($"GROUP BY kind over the visible set: {string.Join(", ", byKind.Select(kv => $"{kv.Key}={kv.Value:N0}"))} in {groupMs:0} ms");

        var latencies = new List<double>();
        var found = 0;
        for (var i = 0; i < 200; i++)
        {
            var pawn = random.Next(1, Pawns + 1);
            var since = random.NextInt64(0, 1_500_000);
            var sw = Stopwatch.StartNew();
            found += query.EventsForPawn(pawn, since).Count;
            latencies.Add(sw.Elapsed.TotalMilliseconds);
        }
        latencies.Sort();
        Report($"(pawn, tick) last-50 lookups: median {latencies[latencies.Count / 2]:0.00} ms, p90 {latencies[(int)(latencies.Count * 0.9)]:0.00} ms, max {latencies[^1]:0.00} ms ({found / 200.0:0} rows avg)");

        var memLatencies = new List<double>();
        for (var i = 0; i < 200; i++)
        {
            var pawn = random.Next(1, Pawns + 1);
            var sw = Stopwatch.StartNew();
            _ = leaf.Projection.EventsForPawn(pawn, random.NextInt64(0, 1_500_000));
            memLatencies.Add(sw.Elapsed.TotalMilliseconds);
        }
        memLatencies.Sort();
        Report($"(pawn, tick) from the projection: median {memLatencies[memLatencies.Count / 2] * 1000:0} us, max {memLatencies[^1] * 1000:0} us");

        var memoryLatencies = new List<double>();
        for (var i = 0; i < 50; i++)
        {
            var pawn = random.Next(1, Pawns + 1);
            var sw = Stopwatch.StartNew();
            _ = query.TopMemories(pawn, 20, 3_000_000);
            memoryLatencies.Add(sw.Elapsed.TotalMilliseconds);
        }
        memoryLatencies.Sort();
        Report($"top 20 memories per pawn (decay over the pawn's scored events): median {memoryLatencies[memoryLatencies.Count / 2]:0.00} ms, max {memoryLatencies[^1]:0.00} ms");

        _ = Time(() => { leaf.EnsurePayloadIndexAsync(EventKind.ArtDescribed, "$.thing_id").GetAwaiter().GetResult(); return 0; }, out var indexMs);
        var hits = Time(() => query.EventsWhere(EventKind.ArtDescribed, "$.thing_id", "Sculpture40").Count, out var whereMs);
        Report($"json_extract index on ArtDescribed.$.thing_id: built in {indexMs:0} ms; lookup {hits} rows in {whereMs:0.00} ms");

        var sizeAfter = new FileInfo(file.Path).Length;
        Report($"file after the payload index: {sizeAfter / 1024.0 / 1024.0:0.0} MB");

        var snapshot = Time(() => leaf.BuildSnapshot("bench", "seed", leaf.Head), out var snapshotMs);
        Report($"snapshot: {snapshot.Manifest.EventCount:N0} events, {snapshot.Manifest.SalienceCount:N0} salience rows, {snapshot.RawBytes / 1024.0:0} KB raw, {snapshot.Encode().Length / 1024.0:0} KB base64, built in {snapshotMs:0} ms");
    }

    private static EventEnvelope Generate(Random random, int i, long tick)
    {
        var pawnCount = random.Next(1, 4);
        var pawns = new EventPawn[pawnCount];
        for (var p = 0; p < pawnCount; p++)
            pawns[p] = new EventPawn(random.Next(1, Pawns + 1), (PawnRole)p);
        EventPayload payload = i % 4 == 0
            ? new EventPayload.ArtDescribed($"Sculpture{i % 5000}", $"Title {i}")
            : new EventPayload.Note($"Event {i}: " + new string('x', 120 + random.Next(0, 80)));
        return new EventEnvelope(tick, random.Next(0, 4), payload, pawns);
    }

    private static T Time<T>(Func<T> action, out double milliseconds)
    {
        var sw = Stopwatch.StartNew();
        var result = action();
        milliseconds = sw.Elapsed.TotalMilliseconds;
        return result;
    }
}
