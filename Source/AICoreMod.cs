using AICore.Ledger;
using AICore.Perception;
using AICore.Profiles;
using HarmonyLib;
using UnityEngine;
using Verse;

namespace AICore;

public class AICoreMod : Mod, ISettingsCardProvider
{
    private readonly RuntimeInstall install;
    private readonly RuntimeCommands commands;
    private SettingsPage? settingsPage;
    private SettingsCard? runtimeCard;

    public static AICoreMod? Instance { get; private set; }
    public static AICoreSettings? Settings { get; private set; }
    public static RuntimeSupervisor? Runtime { get; private set; }
    // The server process, for the settings UI's account requests on its live transport.
    public static ServerProcess? Server { get; private set; }
    // The hosted providers' accounts as the settings UI drives them, shared by the accounts strip and the Runtime card.
    public static ChatGptAccount? ChatGptAccount { get; private set; }
    public static CustomServerSetup? CustomServerSetup { get; private set; }
    public static LedgerHost? Ledger { get; private set; }
    // The RWAI/ directory beside the game's config folder, where the runtime files, ledgers and exported bundles live.
    public static RuntimeLayout? Layout { get; private set; }
    public static EventFeed? Events { get; private set; }
    public static Consolidator? Consolidator { get; private set; }
    public static ProfileService? Profiles { get; private set; }
    public static JobClient Client => JobClient.Instance;

    // Graphics memory in MB, read once at startup; decides which model tiers the UI offers.
    public static int VramMb { get; private set; }

    public AICoreMod(ModContentPack content)
        : base(content)
    {
        ArgumentNullException.ThrowIfNull(content);
        ModLog.Output = new GameLogOutput();
        UpdateLanguage.Install(GameLanguage.Current);
        LogTool.Debug("AICoreMod: Constructor called");

        Instance = this;
        VramMb = DetectVram();
        var settings = GetSettings<AICoreSettings>();
        Settings = settings;

        var layout = new RuntimeLayout(Path.Combine(Directory.GetParent(GenFilePaths.ConfigFolderPath).ToStringSafe(), "RWAI"));
        _ = Directory.CreateDirectory(layout.Root);
        Layout = layout;
        install = new RuntimeInstall(layout, () => settings.Provider, () => settings.IncludePrereleases);
        var server = new ServerProcess(
            layout, Client,
            ServerProcess.ChooseEndpoint,
            () => install.ServerVersion,
            () => settings.ProviderChoice);
        Server = server;
        var runtime = new RuntimeSupervisor(install, server, status => ("RWAI_" + status).Translate(), () => "RWAI_SignInNeeded".Translate());
        server.ProviderChanged = status => runtime.SignInNeeded(status.NeedsLogin);
        Runtime = runtime;
        ChatGptAccount = new ChatGptAccount(() => server.Transport);
        CustomServerSetup = new CustomServerSetup(() => server.Transport);
        commands = new RuntimeCommands(Settings, runtime, layout);

        // The native SQLite is loaded once here, before any game can attach a ledger session.
        _ = SqliteNative.Initialize(SqliteNative.ModLibraryPath(content.RootDir));
        var ledger = new LedgerHost(new LedgerFiles(layout.Ledgers));
        Ledger = ledger;
        var events = new EventFeed(() => ledger.Session, () => Settings?.RecordEvents ?? true);
        // Memories are sorted on their own while the player plays: on a paid plan only once the player allowed
        // that in the notice (ProviderNotice.AsksForBackgroundUse); otherwise the lull waits as it does offline.
        var consolidator = new Consolidator(new LullDetector(), () => ledger.Session,
            () => runtime.Snapshot.Status == ServerStatus.Online
                && (settings.Provider == ModelProvider.Local || !ProviderNotice.AsksForBackgroundUse(settings.Provider) || settings.AllowBackgroundProviderUse),
            () => Settings?.RecordEvents ?? true, Client);
        events.Written = consolidator.Perceived;
        Events = events;
        Consolidator = consolidator;
        Profiles = new ProfileService(() => ledger.Session);
        DevActionsRegistration.Install(forgetNotices: () => settings.AcceptedProviderNotice = 0);

        Harmony harmony = new("net.trojan.rimworld.mod.AICore");
        harmony.PatchAll();

        LongEventHandler.ExecuteWhenFinished(() =>
        {
            // Only a finished install starts on its own; otherwise the welcome dialog offers to install.
            if (Settings.Enabled && runtime.IsInstalled(Settings.ActiveModelSize))
                runtime.Enable(Settings.ActiveModelSize, Settings.AutoUpdateCheck);
        });

        Application.wantsToQuit += () =>
        {
            _ = runtime.DisableAndWait(TimeSpan.FromSeconds(4));
            ledger.Close(TimeSpan.FromSeconds(3));
            return true;
        };
    }

    // Core's own card on the shelf, found by the same scan as every other provider's.
    public SettingsCard SettingsCard => runtimeCard ??= RuntimeCardPage.Card(Content, Settings!, Runtime!, install, commands);

    public override void DoSettingsWindowContents(Rect inRect) =>
        (settingsPage ??= new SettingsPage(Settings!, Runtime!, commands, LoadedModManager.ModHandles.OfType<ISettingsCardProvider>)).Draw(inRect);

    // Called by the hosting dialog as it closes.
    public override void WriteSettings()
    {
        base.WriteSettings();
        settingsPage?.Close();
    }

    public override string SettingsCategory() => "RimWorldAI";

    private static int DetectVram()
    {
        try
        {
            return SystemInfo.graphicsMemorySize;  // Already returns in MB
        }
        catch (Exception ex)
        {
            LogTool.Error($"Error getting VRAM info: {ex.Message}");
            return 0;
        }
    }
}
