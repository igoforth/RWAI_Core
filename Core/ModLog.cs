using System.Diagnostics;
using AICore.Diagnostics;

namespace AICore;

// Where a ModLog line ends up besides the feed: the game's log in the mod (AICore installs GameLogOutput), the trace
// listeners anywhere else.
public interface ILogOutput
{
    void Write(LogLevel level, string formattedLogMessage);
}

public sealed class TraceLogOutput : ILogOutput
{
    public void Write(LogLevel level, string formattedLogMessage) => Trace.WriteLine(formattedLogMessage);
}

// A prefixed logger. Message, Warning and Error go to ModLog.Output and to the feed under the category named after
// the prefix; Debug goes to the feed only, and compiles away in Release builds, arguments included.
public sealed class ModLog(string prefix)
{
    private static ILogOutput output = new TraceLogOutput();

    // Shared by every ModLog; set once by the host before anything logs.
    public static ILogOutput Output
    {
        get => output;
        set => output = value ?? throw new ArgumentNullException(nameof(value));
    }

    public string Prefix { get; } = prefix;

    public TraceCategory Category { get; } = DevLog.Category(prefix);

    public void Message(string txt) => Write(LogLevel.Info, txt);

    public void Warning(string txt) => Write(LogLevel.Warning, txt);

    public void Error(string txt) => Write(LogLevel.Error, txt);

    [Conditional("DEBUG")]
    public void Debug(string txt) => _ = Category.Write(LogLevel.Debug, txt);

    private void Write(LogLevel level, string txt)
    {
        _ = Category.Write(level, txt);
        output.Write(level, Format(level, txt));
    }

    private string Format(LogLevel level, string txt)
    {
        var kind = level switch
        {
            LogLevel.Warning => "Warning",
            LogLevel.Error => "Error",
            _ => "Message",
        };
        return $"[{Prefix}] [{kind}] {txt}";
    }
}

// AICore's own logger, kept as a static facade because almost every file in the mod logs.
public static class LogTool
{
    public static ModLog Core { get; } = new("RWAI Core");

    public static void Message(string txt) => Core.Message(txt);

    public static void Warning(string txt) => Core.Warning(txt);

    public static void Error(string txt) => Core.Error(txt);

    [Conditional("DEBUG")]
    public static void Debug(string txt) => Core.Debug(txt);
}
