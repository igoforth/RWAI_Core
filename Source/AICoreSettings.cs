using Verse;

namespace AICore;

// Persisted data only. Starting and stopping the runtime is the job of the page or dialog that changes it.
public class AICoreSettings : ModSettings
{
    private bool enabled;
    private bool autoUpdateCheck;
    private ModelSize activeModelSize;
    private bool includeSnapshotInSaves = true;
    private bool recordEvents = true;
    private EndpointMode endpointMode;
    private string tcpHost = ServerEndpoint.DefaultTcpHost;
    private int tcpPort = ServerEndpoint.DefaultTcpPort;
    private ModelProvider provider;
    private string providerModel = "";
    private bool allowBackgroundProviderUse;
    private int acceptedProviderNotice;
    private bool includePrereleases;

    public bool Enabled
    {
        get => enabled;
        set => enabled = value;
    }

    public bool AutoUpdateCheck
    {
        get => autoUpdateCheck;
        set => autoUpdateCheck = value;
    }

    // Whether the installer and the update check may take a test version (a GitHub prerelease) of the server.
    public bool IncludePrereleases
    {
        get => includePrereleases;
        set => includePrereleases = value;
    }

    public ModelSize ActiveModelSize
    {
        get => activeModelSize;
        set => activeModelSize = value;
    }

    // Whether a save carries the portable ledger snapshot (state and recent events, bounded) for play on another machine.
    public bool IncludeSnapshotInSaves
    {
        get => includeSnapshotInSaves;
        set => includeSnapshotInSaves = value;
    }

    // Whether the perception hooks write what happens in the colony (letters, deaths, breaks, raids, tales, notable
    // interactions and strong memories) to the ledger, which is what pawn memories are consolidated from.
    public bool RecordEvents
    {
        get => recordEvents;
        set => recordEvents = value;
    }

    // How the mod reaches the server: a pipe the mod picks at launch, or the TCP address below. A change applies to
    // the next launch of the server.
    public EndpointMode Connection
    {
        get => endpointMode;
        set => endpointMode = value;
    }

    public string TcpHost
    {
        get => tcpHost;
        set => tcpHost = value;
    }

    public int TcpPort
    {
        get => tcpPort;
        set => tcpPort = value;
    }

    // Who answers the jobs; a hosted provider is billed to a plan the player already has. A change applies through
    // RuntimeCommands.ChangeProvider, which restarts the server on it.
    public ModelProvider Provider
    {
        get => provider;
        set => provider = value;
    }

    // The hosted provider's model slug; empty leaves the choice to the server.
    public string ProviderModel
    {
        get => providerModel;
        set => providerModel = value;
    }

    // The notice's checkbox: whether a hosted provider may be used while the player plays, without a prompt each
    // time. Off, only art descriptions the player opens are sent; memories wait.
    public bool AllowBackgroundProviderUse
    {
        get => allowBackgroundProviderUse;
        set => allowBackgroundProviderUse = value;
    }

    // The version of the provider notice the player accepted; a newer notice shows again before a hosted provider is used.
    public int AcceptedProviderNotice
    {
        get => acceptedProviderNotice;
        set => acceptedProviderNotice = value;
    }

    public ProviderChoice ProviderChoice => new(provider, string.IsNullOrWhiteSpace(providerModel) ? null : providerModel.Trim());

    // The welcome dialog's answer.
    public void ApplyFirstRun(FirstRunResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        enabled = result.Enabled;
        autoUpdateCheck = result.AutoUpdate;
        activeModelSize = result.ModelSize;
        Write();
    }

    public override void ExposeData()
    {
        base.ExposeData();

        Scribe_Values.Look(ref enabled, "enabled", false);
        Scribe_Values.Look(ref autoUpdateCheck, "autoUpdateCheck", false);
        Scribe_Values.Look(ref activeModelSize, "activeModelSize", ModelSize.MINI);
        Scribe_Values.Look(ref includeSnapshotInSaves, "includeSnapshotInSaves", true);
        Scribe_Values.Look(ref recordEvents, "recordEvents", true);
        Scribe_Values.Look(ref endpointMode, "endpointMode", EndpointMode.Pipe);
        Scribe_Values.Look(ref tcpHost, "tcpHost", ServerEndpoint.DefaultTcpHost);
        Scribe_Values.Look(ref tcpPort, "tcpPort", ServerEndpoint.DefaultTcpPort);
        Scribe_Values.Look(ref provider, "provider", ModelProvider.Local);
        Scribe_Values.Look(ref providerModel, "providerModel", "");
        Scribe_Values.Look(ref allowBackgroundProviderUse, "allowBackgroundProviderUse", false);
        Scribe_Values.Look(ref acceptedProviderNotice, "acceptedProviderNotice", 0);
        Scribe_Values.Look(ref includePrereleases, "includePrereleases", false);
        tcpHost ??= ServerEndpoint.DefaultTcpHost;
        providerModel ??= "";
    }

    public static readonly IReadOnlyList<ModelSize> ModelSizeOrder =
    [
        ModelSize.LARGE,
        ModelSize.MEDIUM,
        ModelSize.SMALL,
        ModelSize.MINI,
        ModelSize.CUSTOM,
    ];
}
