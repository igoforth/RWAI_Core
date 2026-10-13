namespace AICore;

// updates the ServerStatus
//
public static class UpdateServerStatus
{
    public static ServerManager.ServerStatus serverStatusEnum =
        ServerManager.currentServerStatusEnum;
    public static string serverStatus = ServerManager.currentServerStatus;

    // True while the status text carries a download percentage.
    public static bool showsProgress;

    public static void Task()
    {
        serverStatusEnum = ServerManager.currentServerStatusEnum;
        serverStatus = ServerManager.currentServerStatus;
        showsProgress = serverStatusEnum == ServerManager.ServerStatus.Busy && BootstrapTool.IsBootstrapping;
    }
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
