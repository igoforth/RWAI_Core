namespace AICore.Tests;

public class LogToolTests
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
        var a = new RecordingSink("a");
        var b = new RecordingSink("b");
        LogTool.AddSink(a);
        LogTool.AddSink(b);
        try
        {
            LogTool.Message("hello");
            Assert.Equal([("[RWAI Core] [Message] hello", 0)], a.Written);
            Assert.Equal(a.Written, b.Written);
        }
        finally
        {
            LogTool.RemoveSink(a);
            LogTool.RemoveSink(b);
        }
    }

    [Fact]
    public void Targeted_message_reaches_only_the_named_sink()
    {
        var server = new RecordingSink("server");
        var other = new RecordingSink("other");
        LogTool.AddSink(server);
        LogTool.AddSink(other);
        try
        {
            LogTool.Message("line", sinkName: "server");
            Assert.Single(server.Written);
            Assert.Empty(other.Written);
        }
        finally
        {
            LogTool.RemoveSink(server);
            LogTool.RemoveSink(other);
        }
    }

    [Fact]
    public void Removed_sink_stops_receiving()
    {
        var sink = new RecordingSink("gone");
        LogTool.AddSink(sink);
        LogTool.RemoveSink(sink);
        LogTool.Message("after removal");
        Assert.Empty(sink.Written);
    }
}
