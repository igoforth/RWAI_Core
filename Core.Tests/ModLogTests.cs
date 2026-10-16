using System.Collections.Concurrent;
using AICore.Diagnostics;

namespace AICore.Tests;

// ModLog.Output is process-wide, so these tests install a recording output for their own prefix and restore it.
[Collection("ModLog.Output")]
public class ModLogTests
{
    private sealed class RecordingOutput(string prefix) : ILogOutput
    {
        public ConcurrentQueue<(LogLevel Level, string Text)> Written { get; } = new();

        public void Write(LogLevel level, string formattedLogMessage)
        {
            if (formattedLogMessage.StartsWith($"[{prefix}]", StringComparison.Ordinal)) Written.Enqueue((level, formattedLogMessage));
        }
    }

    private static (ModLog Log, RecordingOutput Output, long Since) Arrange(string prefix)
    {
        var log = new ModLog(prefix);
        log.Category.MinLevel = LogLevel.Trace;
        return (log, new RecordingOutput(prefix), DevLog.Enable().Head);
    }

    private static List<TraceRecord> Feed(ModLog log, long since) =>
        [.. DevLog.Enable().ReadSince(since).Where(r => ReferenceEquals(r.Category, log.Category))];

    [Fact]
    public void Message_warning_and_error_reach_the_output_with_prefix_and_level()
    {
        var (log, output, _) = Arrange("RWAI Test Output");
        var previous = ModLog.Output;
        ModLog.Output = output;
        try
        {
            log.Message("hello");
            log.Warning("careful");
            log.Error("broken");
        }
        finally
        {
            ModLog.Output = previous;
        }

        Assert.Equal(
            [(LogLevel.Info, "[RWAI Test Output] [Message] hello"), (LogLevel.Warning, "[RWAI Test Output] [Warning] careful"), (LogLevel.Error, "[RWAI Test Output] [Error] broken")],
            output.Written);
    }

    [Fact]
    public void Every_line_also_reaches_the_feed_under_the_prefix_category()
    {
        var (log, output, since) = Arrange("RWAI Test Feed");
        var previous = ModLog.Output;
        ModLog.Output = output;
        try
        {
            log.Message("hello");
            log.Warning("careful");
            log.Error("broken");
        }
        finally
        {
            ModLog.Output = previous;
        }

        Assert.Equal("RWAI Test Feed", log.Category.Name);
        Assert.Same(DevLog.Category("RWAI Test Feed"), log.Category);
        Assert.Equal(
            [(LogLevel.Info, "hello"), (LogLevel.Warning, "careful"), (LogLevel.Error, "broken")],
            Feed(log, since).Select(r => (r.Level, r.Message)));
    }

    [Fact]
    public void Debug_goes_to_the_feed_only()
    {
        var (log, output, since) = Arrange("RWAI Test Debug");
        var previous = ModLog.Output;
        ModLog.Output = output;
        try
        {
            log.Debug("quiet");
        }
        finally
        {
            ModLog.Output = previous;
        }

        Assert.Empty(output.Written);
#if DEBUG
        Assert.Equal([(LogLevel.Debug, "quiet")], Feed(log, since).Select(r => (r.Level, r.Message)));
#else
        Assert.Empty(Feed(log, since));
#endif
    }

    [Fact]
    public void Output_rejects_null() => Assert.Throws<ArgumentNullException>(() => ModLog.Output = null!);

    [Fact]
    public void Each_mod_has_its_own_prefix()
    {
        Assert.Equal("RWAI Core", LogTool.Core.Prefix);
        Assert.Equal("RWAI Other", new ModLog("RWAI Other").Prefix);
        Assert.Same(DevLog.Category("RWAI Core"), LogTool.Core.Category);
    }
}
