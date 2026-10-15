using LudeonTK;

namespace AICore;

// The dev actions menu entry for the diagnostics feed; the RWAI main button and the Runtime card are the other two ways in.
public static class DevLogDebugActions
{
    [DebugAction("RWAI", "Open diagnostics feed", allowedGameStates = AllowedGameStates.Entry | AllowedGameStates.Playing)]
    public static void OpenDiagnosticsFeed() => DevLogWindow.Toggle();
}
