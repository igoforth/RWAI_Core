using System.Diagnostics;

namespace AICore;

// A prefixed logger that writes to Verse.Log (thread-safe on 1.7) and to any registered sinks.
// Debug compiles away in Release builds, arguments included.
public sealed class ModLog(string prefix)
{
    private readonly List<ISink> sinks = [];
    private readonly Lock sinkLock = new();

    public string Prefix { get; } = prefix;

    public void AddSink(ISink sink)
    {
        lock (sinkLock) sinks.Add(sink);
    }

    public void RemoveSink(ISink sink)
    {
        lock (sinkLock) _ = sinks.Remove(sink);
    }

    public void Message(string txt, string? sinkName = null) => Write(0, txt, sinkName);

    public void Warning(string txt, string? sinkName = null) => Write(1, txt, sinkName);

    public void Error(string txt, string? sinkName = null) => Write(2, txt, sinkName);

    [Conditional("DEBUG")]
    public void Debug(string txt, string? sinkName = null) => Write(0, txt, sinkName);

    private void Write(int level, string txt, string? sinkName)
    {
        string formatted = Format(level, txt);

        // a named sink gets the line exclusively; otherwise the game log and every sink get it
        if (sinkName == null)
        {
            switch (level)
            {
                case 0:
                    Verse.Log.Message(formatted);
                    break;
                case 1:
                    Verse.Log.Warning(formatted);
                    break;
                default:
                    Verse.Log.Error(formatted);
                    break;
            }
        }

        lock (sinkLock)
        {
            foreach (ISink sink in sinks)
            {
                if (sinkName == null || string.Equals(sink.Name, sinkName, StringComparison.Ordinal))
                    sink.Write(formatted, level);
            }
        }
    }

    private string Format(int level, string txt)
    {
        string kind = level switch
        {
            0 => "Message",
            1 => "Warning",
            2 => "Error",
            _ => "Unknown",
        };
        return $"[{Prefix}] [{kind}] {txt}";
    }
}

public interface ISink : IDisposable
{
    string Name { get; }
    void Write(string formattedLogMessage, int level);
}

// AICore's own logger, kept as a static facade because almost every file in the mod logs.
public static class LogTool
{
    public static ModLog Core { get; } = new("RWAI Core");

    public static void AddSink(ISink sink) => Core.AddSink(sink);

    public static void RemoveSink(ISink sink) => Core.RemoveSink(sink);

    public static void Message(string txt, string? sinkName = null) => Core.Message(txt, sinkName);

    public static void Warning(string txt, string? sinkName = null) => Core.Warning(txt, sinkName);

    public static void Error(string txt, string? sinkName = null) => Core.Error(txt, sinkName);

    [Conditional("DEBUG")]
    public static void Debug(string txt, string? sinkName = null) => Core.Debug(txt, sinkName);
}
