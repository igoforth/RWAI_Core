namespace AICore.Tests;

public class ModLogTests
{
    private sealed class RecordingSink(string name) : ISink
    {
        public string Name { get; } = name;
        public List<(string Text, int Level)> Written { get; } = [];
        public void Write(string formattedLogMessage, int level) => Written.Add((formattedLogMessage, level));
        public void Dispose() { }
    }

    [Fact]
    public void Message_reaches_every_sink_with_prefix_and_level()
    {
        var log = new ModLog("RWAI Test");
        var a = new RecordingSink("a");
        var b = new RecordingSink("b");
        log.AddSink(a);
        log.AddSink(b);

        log.Message("hello");

        Assert.Equal([("[RWAI Test] [Message] hello", 0)], a.Written);
        Assert.Equal(a.Written, b.Written);
    }

    [Fact]
    public void Targeted_message_reaches_only_the_named_sink()
    {
        var log = new ModLog("RWAI Test");
        var server = new RecordingSink("server");
        var other = new RecordingSink("other");
        log.AddSink(server);
        log.AddSink(other);

        log.Message("line", sinkName: "server");

        Assert.Single(server.Written);
        Assert.Empty(other.Written);
    }

    [Fact]
    public void Removed_sink_stops_receiving()
    {
        var log = new ModLog("RWAI Test");
        var sink = new RecordingSink("gone");
        log.AddSink(sink);
        log.RemoveSink(sink);

        log.Message("after removal");

        Assert.Empty(sink.Written);
    }

    [Fact]
    public void Each_mod_has_its_own_prefix()
    {
        Assert.Equal("RWAI Core", LogTool.Core.Prefix);
        Assert.Equal("RWAI Other", new ModLog("RWAI Other").Prefix);
    }
}
