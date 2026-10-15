using AICore.Diagnostics;

namespace AICore;

// Every ModLog line goes to Verse.Log, which is thread-safe on 1.7. Installed first thing by AICoreMod.
public sealed class GameLogOutput : ILogOutput
{
    public void Write(LogLevel level, string formattedLogMessage)
    {
        switch (level)
        {
            case LogLevel.Warning:
                Verse.Log.Warning(formattedLogMessage);
                break;
            case LogLevel.Error:
                Verse.Log.Error(formattedLogMessage);
                break;
            default:
                Verse.Log.Message(formattedLogMessage);
                break;
        }
    }
}
