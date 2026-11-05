using AICore.Jobs;
using AICore.Ledger;
using AICore.Perception;
using AICore.Profiles;
using AICore.Providers;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace AICore;

public class AICoreMod : Mod, ISettingsCardProvider
{
    private readonly RuntimeInstall install;
    private readonly RuntimeCommands commands;
    private SettingsPage? settingsPage;
    private SettingsCard? runtimeCard;
    private static bool noticeShown;

    public static AICoreMod? Instance { get; private set; }
    public static AICoreSettings? Settings { get; private set; }
    public static RuntimeSupervisor? Runtime { get; private set; }
    // The server process that still answers for ChatGPT and Claude Code, for the settings UI's account requests on its
    // live transport.
    public static ServerProcess? Server { get; private set; }
    // A server the player runs, answered in process.
    public static CustomServerProvider? CustomServer { get; private set; }
    // The player's ChatGPT plan, answered in process.
    public static ChatGptProvider? ChatGpt { get; private set; }
    // Claude Code on the player's machine, answered in process; also the account the settings UI drives.
    public static ClaudeCodeProvider? ClaudeCode { get; private set; }
    // Who answers while the runtime is enabled, by the chosen provider, and the transport that runs their jobs.
    public static ModelHosts? Hosts { get; private set; }
    public static JobRunner? Runner { get; private set; }

    // The builder for every job kind the runner answers in process.
    private static Dictionary<Type, IJobBuilder> Builders()
    {
        var table = new Dictionary<Type, IJobBuilder>();
        JobBuilders.Register(table);
        return table;
    }
    // One HTTP client for the downloads and the providers, alive for the game's lifetime.
    public static HttpClient Http { get; } = RuntimeInstall.CreateHttpClient();
    // The hosted providers' accounts as the settings UI drives them, shared by the accounts strip and the Runtime card.
    public static ChatGptAccount? ChatGptAccount { get; private set; }
    public static ClaudeCodeAccount? ClaudeCodeAccount { get; private set; }
    public static CustomServerSetup? CustomServerSetup { get; private set; }
    public static LedgerHost? Ledger { get; private set; }
    // The RWAI/ directory beside the game's config folder, where the runtime files, ledgers and exported bundles live.
    public static RuntimeLayout? Layout { get; private set; }
    public static EventFeed? Events { get; private set; }
    public static Consolidator? Consolidator { get; private set; }
    public static ProfileService? Profiles { get; private set; }
    // The starting pawns' origins, written on the new-game screen before the game exists.
    public static StartingStories? Starting { get; private set; }
    public static JobClient Client => JobClient.Instance;

    // What patching left out, for the Runtime card's attention line; empty until the constructor has patched.
    public static PatchReport Patches { get; private set; } = new();

    // Graphics memory in MB, read once at startup; decides which model tiers the UI offers.
    public static int VramMb { get; private set; }

    public AICoreMod(ModContentPack content)
        : base(content)
    {
        ArgumentNullException.ThrowIfNull(content);
#if DEVLOG
        DevFeedRegistration.Enable();
#endif
        ModLog.Output = new GameLogOutput();
        UpdateLanguage.Install(GameLanguage.Current);
        Prompts.Lookup = KeyedText.Text;
        LogTool.Debug("AICoreMod: Constructor called");

        Instance = this;
        VramMb = DetectVram();
        var settings = GetSettings<AICoreSettings>();
        Settings = settings;

        var layout = new RuntimeLayout(Path.Combine(Directory.GetParent(GenFilePaths.ConfigFolderPath).ToStringSafe(), "RWAI"));
        _ = Directory.CreateDirectory(layout.Root);
        layout.RemoveSuperseded();
        Layout = layout;
        install = new RuntimeInstall(layout, () => settings.Provider);
        var http = Http;
        var llamafile = new LlamafileProcess(layout, http);
        var local = new LlamafileProvider(llamafile, http);
        var custom = new CustomServerProvider(layout.Providers, http);
        CustomServer = custom;
        var claudeCode = new ClaudeCodeProvider(layout, new ProcessRunner(), http);
        ClaudeCode = claudeCode;
        var modVersion = content.ModMetaData.ModVersion;
        var server = new ServerProcess(
            layout, Client,
            ServerProcess.ChooseEndpoint,
            () => modVersion,
            () => settings.Provider);
        Server = server;
        var runner = new JobRunner(Builders(), () => Ledger?.Session?.Query, fallback: () => server.Transport);
        Runner = runner;
        RuntimeSupervisor? supervisor = null;
        var (chatGpt, chatGptSlot) = ChatGptParts(layout, http, settings, () => supervisor);
        ClaudeCodeAccount? claudeAccount = null;
        var slots = new Dictionary<ModelProvider, ProviderSlot>
        {
            [ModelProvider.Local] = new(local, llamafile),
            [ModelProvider.ChatGpt] = chatGptSlot,
            [ModelProvider.ClaudeCode] = new(claudeCode, new ProviderHost(claudeCode, claudeCode.StartAsync, status => ClaudeStatus(status, claudeAccount, supervisor))),
            // while Starting the chip says the address is wanted rather than "busy"
            [ModelProvider.CustomServer] = new(custom, new ProviderHost(custom, custom.StartAsync, status => supervisor?.SignInNeeded(status.NeedsLogin))),
        };
        var hosts = new ModelHosts(() => settings.Provider, slots, runner, Client, server);
        Hosts = hosts;
        var runtime = new RuntimeSupervisor(install, hosts, status => RuntimeActions.StatusKey(status, settings.Provider).Translate(), () => "RWAI_SignInNeeded".Translate());
        supervisor = runtime;
        var claude = new ClaudeCodeAccount(claudeCode, () => ReferenceEquals(Hosts?.Active, claudeCode));
        claudeAccount = claude;
        var customServer = new CustomServerSetup(() => custom, () => settings.Provider == ModelProvider.CustomServer && runtime.State is not (RuntimeState.Disabled or RuntimeState.Faulted));
        server.ProviderChanged = status =>
        {
            chatGpt.Observe(status);
            if (status.NeedsLogin) runtime.SignInNeeded(true);
            else runtime.WaitingFor(null);
        };
        server.AccountsReported = chatGpt.Observe;
        // the row says what the machine has from the start, whichever provider answers
        claude.Refresh();
        Runtime = runtime;
        ChatGptAccount = chatGpt;
        ClaudeCodeAccount = claude;
        CustomServerSetup = customServer;
        commands = new RuntimeCommands(Settings, runtime, layout);

        // The native SQLite is loaded once here, before any game can attach a ledger session.
        _ = SqliteNative.Initialize(SqliteNative.ModLibraryPath(content.RootDir));
        var ledger = new LedgerHost(new LedgerFiles(layout.Ledgers));
        Ledger = ledger;
        var events = new EventFeed(() => ledger.Session, () => Settings?.RecordEvents ?? true);
        // Memories are sorted on their own while the player plays whenever the server is Online, which on a hosted
        // provider means signed in and ready; the notice's Continue covers that use.
        var consolidator = new Consolidator(new LullDetector(), () => ledger.Session,
            () => runtime.Snapshot.Status == ServerStatus.Online,
            () => Settings?.RecordEvents ?? true, Client);
        _ = events.Listen((_, envelope) => consolidator.Perceived(envelope));
        Events = events;
        Consolidator = consolidator;
        // Profiles are written one pawn at a time under the same rule, except that on a hosted provider the player must
        // have read the notice version that names them (NoticeRead).
        bool ProfilesAllowed() => runtime.Snapshot.Status == ServerStatus.Online && NoticeRead(ProviderNotice.StoriesVersion);
        var profiles = new ProfileService(() => ledger.Session, ProfilesAllowed, Client);
        consolidator.Remarkable = (pawn, eventSeq) => profiles.SagaFor(pawn, eventSeq);
        consolidator.Prepare = (pawn, run) => profiles.Translations.Then(pawn, _ => run());
        profiles.Translations.OtherWork = consolidator.Detector.InFlight;
        Profiles = profiles;
        Starting = new StartingStories(
            () => runtime.Snapshot.Status == ServerStatus.Online && (settings.Provider == ModelProvider.Local || ProviderNotice.Read(settings, ProviderNotice.StoriesVersion)),
            ProfilesAllowed, Client);
#if DEVLOG
        DevFeedRegistration.Install(forgetNotices: () => settings.AcceptedProviderNotice = 0);
#endif

        // one class at a time: a patch another mod's change breaks costs its feature, never the start below
        Patches = ModPatches.Apply(new Harmony("net.trojan.rimworld.mod.AICore"), typeof(AICoreMod).Assembly, LogTool.Core, "RWAI_FeatureCore");

        LongEventHandler.ExecuteWhenFinished(() =>
        {
            // Only a finished install starts on its own; otherwise the welcome dialog offers to install.
            if (Settings.Enabled && runtime.IsInstalled(Settings.ActiveModelSize))
                runtime.Enable(Settings.ActiveModelSize);
        });

        Application.wantsToQuit += () =>
        {
            _ = runtime.DisableAndWait(TimeSpan.FromSeconds(4));
            ledger.Close(TimeSpan.FromSeconds(3));
            return true;
        };
    }

    // The ChatGPT provider, the account as the settings UI drives it (told the record at once and every status the
    // provider publishes while it runs), and the slot that runs it.
    private static (ChatGptAccount Account, ProviderSlot Slot) ChatGptParts(RuntimeLayout layout, HttpClient http, AICoreSettings settings, Func<RuntimeSupervisor?> supervisor)
    {
        var provider = new ChatGptProvider(layout.Providers, http);
        ChatGpt = provider;
        var account = new ChatGptAccount(() => provider, () => settings.Provider == ModelProvider.ChatGpt && supervisor()?.State is not (null or RuntimeState.Disabled or RuntimeState.Faulted));
        account.Observe(provider.Account);
        var host = new ProviderHost(provider, provider.StartAsync, status =>
        {
            account.Observe(status.ToWire());
            supervisor()?.SignInNeeded(status.NeedsLogin);
        });
        return (account, new ProviderSlot(provider, host));
    }

    private static readonly Func<string> ClaudeNotInstalled = static () => "RWAI_ClaudeNotInstalled".Translate();
    private static readonly Func<string> ClaudeNotReachable = static () => "RWAI_ClaudeNotReachable".Translate();
    private static readonly Func<string> ClaudeInstalling = static () => "RWAI_ClaudeInstallingShort".Translate();

    // The Claude Code provider's status while it answers: the account follows it, and the chip says while Starting
    // whether Claude Code is being installed, waits for a sign-in, or could not be found (the accounts strip has the
    // details); anything else is "busy". One delegate each, since the supervisor republishes only when the text changes.
    private static void ClaudeStatus(ProviderStatus status, ClaudeCodeAccount? account, RuntimeSupervisor? runtime)
    {
        if (account is null || runtime is null) return;
        var wire = status.ToWire();
        account.Observe(wire);
        if (account.Activity == AICore.ClaudeCodeAccount.Phase.Installing) runtime.WaitingFor(ClaudeInstalling);
        else if (status.NeedsLogin) runtime.SignInNeeded(true);
        else if (!status.Ready) runtime.WaitingFor(account.Sandboxed ? ClaudeNotReachable : ClaudeNotInstalled);
        else runtime.WaitingFor(null);
    }

    // Whether jobs that send what a notice version names may go out: always on this computer, else once the player has
    // read that version or a newer one, since an earlier one did not name it. The first time a job waits on the notice
    // in a session, the notice shows by itself.
    public static bool NoticeRead(int version)
    {
        if (Settings is not { } settings) return false;
        if (settings.Provider == ModelProvider.Local || ProviderNotice.Read(settings, version)) return true;
        if (!noticeShown)
        {
            noticeShown = true;
            LogTool.Message($"Requests wait until the {ProviderNotice.ProviderName(settings.Provider)} notice is read");
            _ = GameThread.Perform(() => ProviderNotice.Show(settings.Provider, settings, static () => { }));
        }
        return false;
    }

    // Core's own card on the shelf, found by the same scan as every other provider's.
    public SettingsCard SettingsCard => runtimeCard ??= RuntimeCardPage.Card(Content, Settings!, Runtime!, install, commands);

    public override void DoSettingsWindowContents(Rect inRect) => Page.Draw(inRect);

    private SettingsPage Page => settingsPage ??= new SettingsPage(Settings!, Runtime!, commands, LoadedModManager.ModHandles.OfType<ISettingsCardProvider>);

    // Opens the mod's settings with the Runtime card's page in front: the welcome sends a player who runs their
    // own server here, where the address field and Check are.
    public static void OpenRuntimeCard()
    {
        if (Instance is not { } mod) return;
        mod.Page.OpenRuntimeCard();
        Find.WindowStack.Add(new Dialog_ModSettings(mod));
    }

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
