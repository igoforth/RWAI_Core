namespace AICore;

// Every ModLog line goes to Verse.Log, which is thread-safe on 1.7. Installed first thing by AICoreMod.
public sealed class GameLogOutput : ILogOutput
{
    public void Write(int level, string formattedLogMessage)
    {
        switch (level)
        {
            case 0:
                Verse.Log.Message(formattedLogMessage);
                break;
            case 1:
                Verse.Log.Warning(formattedLogMessage);
                break;
            default:
                Verse.Log.Error(formattedLogMessage);
                break;
        }
    }
}
