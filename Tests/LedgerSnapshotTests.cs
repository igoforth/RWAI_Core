using System.IO.Compression;
using System.Text;
using AICore.Ledger;

namespace AICore.Tests;

public class LedgerSnapshotTests : LedgerTest
{
    private static async Task<LedgerSession> Populated(LedgerFile file)
    {
        var session = OpenSession(file);
        _ = session.SetState("art", "S1", "{\"title\":\"old\"}");
        _ = session.SetState("art", "S1", "{\"title\":\"new\"}");
        _ = session.SetState("memory", "P7", "{\"m\":1}");
        for (var i = 1; i <= 10; i++)
            _ = session.Append(Note(i * 10, $"event {i}", 7, 8));
        await session.FlushAsync();
        return session;
    }

    [Fact]
    public async Task Round_trips_states_events_and_manifest()
    {
        await using var session = await Populated(OpenFile());
        var built = session.BuildSnapshot("0.0.1.0", "Seed", watermark: 13);

        Assert.Equal(new SnapshotManifest(LedgerSnapshot.Version, "0.0.1.0", session.TimelineId, 13, "Seed", 2, 10, 0), built.Manifest);
        Assert.Equal([("art", "S1"), ("memory", "P7")], built.States.Select(s => (s.Kind, s.Key)));
        Assert.Equal("{\"title\":\"new\"}", built.States[0].Payload.GetRawText());
        Assert.Equal(Enumerable.Range(1, 10).Select(i => i * 10L), built.Events.Select(e => e.Tick));

        var decoded = LedgerSnapshot.Decode(built.Encode());
        Assert.NotNull(decoded);
        Assert.Equal(built.Manifest, decoded.Manifest);
        Assert.Equal(built.States.Select(s => (s.Kind, s.Key, s.Payload.GetRawText())), decoded.States.Select(s => (s.Kind, s.Key, s.Payload.GetRawText())));
        Assert.Equal(built.Events.Select(e => (e.Tick, e.Kind, e.Severity, e.Payload.GetRawText())), decoded.Events.Select(e => (e.Tick, e.Kind, e.Severity, e.Payload.GetRawText())));
        Assert.Equal([new SnapshotPawn(7, 0), new SnapshotPawn(8, 0)], decoded.Events[0].Pawns);
        Assert.Equal(built.RawBytes, decoded.RawBytes);
    }

    [Fact]
    public async Task Budget_cuts_the_oldest_events_first_and_never_the_state()
    {
        await using var session = await Populated(OpenFile());
        var full = session.BuildSnapshot("v", "s", 0);
        var stateOnly = session.BuildSnapshot("v", "s", 0, budgetBytes: 0);
        Assert.Equal(2, stateOnly.States.Count);
        Assert.Empty(stateOnly.Events);
        Assert.Equal(0, stateOnly.Manifest.EventCount);

        var halfway = session.BuildSnapshot("v", "s", 0, budgetBytes: stateOnly.RawBytes + (full.RawBytes - stateOnly.RawBytes) / 2);
        Assert.InRange(halfway.Events.Count, 3, 7);
        Assert.Equal(Enumerable.Range(11 - halfway.Events.Count, halfway.Events.Count).Select(i => i * 10L), halfway.Events.Select(e => e.Tick));
        Assert.True(halfway.RawBytes <= stateOnly.RawBytes + (full.RawBytes - stateOnly.RawBytes) / 2);
    }

    [Fact]
    public async Task Imports_as_a_new_timeline_rooted_at_its_contents()
    {
        string blob;
        await using (var source = await Populated(OpenFile("source")))
        {
            blob = source.BuildSnapshot("v", "s", 12).Encode();
        }

        await using var imported = OpenSession(OpenFile("elsewhere"), new SaveToken("foreign-timeline", 12), LedgerSnapshot.Decode(blob));
        Assert.Equal(TimelineOutcome.Imported, imported.Resolution.Outcome);
        Assert.NotEqual("foreign-timeline", imported.TimelineId);
        Assert.Equal(12, imported.Resolution.Head);
        Assert.Equal(12, imported.Head);
        Assert.Equal("{\"title\":\"new\"}", imported.LatestState("art", "S1")!.PayloadJson);
        Assert.Equal(1, imported.CountStateKeys("art"));
        Assert.Equal(10, imported.Query.CountVisibleEvents());
        Assert.Equal([100L, 90L], imported.EventsForPawn(7, 0, 2).Select(e => e.Tick));
        Assert.Equal(10, imported.Projection.Count);

        _ = imported.Append(Note(110, "continues locally", 7));
        Assert.Equal(13, imported.Head);
    }

    [Fact]
    public void Unreadable_or_newer_blobs_are_ignored()
    {
        Assert.Null(LedgerSnapshot.Decode("not base64!"));
        Assert.Null(LedgerSnapshot.Decode(Convert.ToBase64String("not gzip"u8.ToArray())));
        Assert.Null(LedgerSnapshot.Decode(Encode($"{{\"version\":{LedgerSnapshot.Version + 1},\"mod_version\":\"9\",\"timeline_id\":\"t\",\"watermark\":1,\"world_seed\":\"s\",\"state_count\":0,\"event_count\":0}}")));
    }

    [Fact]
    public void Unknown_record_kinds_and_newer_record_versions_are_skipped()
    {
        var decoded = LedgerSnapshot.Decode(Encode(
            "{\"version\":1,\"mod_version\":\"v\",\"timeline_id\":\"t\",\"watermark\":1,\"world_seed\":\"s\",\"state_count\":1,\"event_count\":0}",
            "{\"kind\":\"state\",\"version\":1,\"payload\":{\"kind\":\"art\",\"key\":\"S1\",\"payload\":{\"x\":1}}}",
            "{\"kind\":\"mood\",\"version\":1,\"payload\":{\"anything\":true}}",
            "{\"kind\":\"state\",\"version\":2,\"payload\":{\"kind\":\"art\",\"key\":\"S2\",\"payload\":{}}}"));

        Assert.NotNull(decoded);
        Assert.Single(decoded.States);
        Assert.Equal("S1", decoded.States[0].Key);
        Assert.Empty(decoded.Events);
    }

    private static string Encode(params string[] lines)
    {
        using var buffer = new MemoryStream();
        using (var gzip = new GZipStream(buffer, CompressionLevel.Fastest, leaveOpen: true))
        {
            var bytes = Encoding.UTF8.GetBytes(string.Join('\n', lines) + "\n");
            gzip.Write(bytes);
        }
        return Convert.ToBase64String(buffer.ToArray());
    }
}
