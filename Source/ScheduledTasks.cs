namespace AICore;

// What the UI shows for the server: the state, its translated text, and whether that text carries a
// download percentage (the chip is wider then). Swapped as one object so a reader never sees a torn pair.
public sealed record ServerStatusSnapshot(ServerManager.ServerStatus Status, string Text, bool ShowsProgress)
{
    public static ServerStatusSnapshot Of(ServerManager.ServerStatus status, string text, bool bootstrapping) =>
        new(status, text, status == ServerManager.ServerStatus.Busy && bootstrapping);
}

// updates the ServerStatus
//
public static class UpdateServerStatus
{
    public static ServerStatusSnapshot Current { get; private set; } = Capture();

    // AIItems compiles against this name.
#pragma warning disable IDE1006
    public static ServerManager.ServerStatus serverStatusEnum => Current.Status;
#pragma warning restore IDE1006

    public static void Task() => Current = Capture();

    private static ServerStatusSnapshot Capture() =>
        ServerStatusSnapshot.Of(ServerManager.currentServerStatusEnum, ServerManager.currentServerStatus, BootstrapTool.IsBootstrapping);
}

// monitor jobs for Server
//
public static class MonitorJobStatus
{
    public static void Task()
    {
        Tools.SafeAsync(AICoreMod.Client.MonitorJobsAsync);
    }
}

// update language for harmony patches
//
public static class UpdateLanguage
{
    public static SupportedLanguage activeLanguage = LanguageMapping.GetLanguage();
    public static void Task() => activeLanguage = LanguageMapping.GetLanguage();
}
