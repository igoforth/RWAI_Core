namespace AICore;

// Verse.Log is thread-safe on 1.7, so messages go straight through; sinks get the same formatted line.
public static class LogTool
{
    private static readonly List<ISink> sinks = [];
    private static readonly Lock sinkLock = new();

    public static void AddSink(ISink sink)
    {
        lock (sinkLock) sinks.Add(sink);
    }

    public static void RemoveSink(ISink sink)
    {
        lock (sinkLock) _ = sinks.Remove(sink);
    }

    public static void Message(string txt, string? sinkName = null) => Write(0, txt, sinkName);

    public static void Warning(string txt, string? sinkName = null) => Write(1, txt, sinkName);

    public static void Error(string txt, string? sinkName = null) => Write(2, txt, sinkName);

#if DEBUG
    public static void Debug(string txt, string? sinkName = null) => Write(0, txt, sinkName);
#endif

    private static void Write(int level, string txt, string? sinkName)
    {
        string formatted = FormatMessage(level, txt);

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
                if (sinkName == null || sink.Name == sinkName)
                    sink.Write(formatted, level);
            }
        }
    }

    private static string FormatMessage(int level, string txt)
    {
        string prefix = level switch
        {
            0 => "[RWAI Core] [Message] ",
            1 => "[RWAI Core] [Warning] ",
            2 => "[RWAI Core] [Error] ",
            _ => "[RWAI Core] [Unknown] "
        };
        return prefix + txt;
    }
}

public interface ISink : IDisposable
{
    string Name { get; }
    void Write(string formattedLogMessage, int level);
}
