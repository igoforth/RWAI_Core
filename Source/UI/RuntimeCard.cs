using System.Globalization;
using UnityEngine;
using Verse;

namespace AICore;

// Core's own card. On the shelf it shows the server version and the update preference; behind it sit the
// knobs the player rarely touches: automatic updates, the tier, where the files are, the update check and
// the reset. The day-to-day actions stay in the status bar.
public sealed class RuntimeCardPage(AICoreSettings settings, RuntimeSupervisor runtime, RuntimeInstall install, RuntimeCommands commands) : SettingsCardPage
{
    private const float ButtonWidth = 180f;
    private const float ButtonHeight = 30f;
    private static readonly Color DestructiveColor = new(1f, 0.3f, 0.35f);
    private const string UsagePage = "https://chatgpt.com/settings/usage";
    private readonly IReadOnlyDictionary<ModelSize, (string name, int vramMb)> tiers = ModelTiers.Available(AICoreMod.VramMb);
    private readonly ChatGptAccount account = new(() => AICoreMod.Server?.Transport);
    // The directory walk is done once per runtime state while the page is open.
    private (RuntimeState State, long Bytes)? files;
    // What the port field shows while it is being typed into.
    private string? portBuffer;

    public static SettingsCard Card(ModContentPack content, AICoreSettings settings, RuntimeSupervisor runtime, RuntimeInstall install, RuntimeCommands commands)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(runtime);
        return new SettingsCard(
            "RWAI_RuntimeCard".Translate(),
            () => SettingsCardBanner.Load(content),
            () => StatusLine(settings, runtime, install),
            new RuntimeCardPage(settings, runtime, install, commands),
            SettingsCards.RuntimeOrder,
            null, // the server's state is the status bar's job; the card carries only what it configures
            content.ModMetaData.Description);
    }

    public static string StatusLine(AICoreSettings settings, RuntimeSupervisor runtime, RuntimeInstall install)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(runtime);
        ArgumentNullException.ThrowIfNull(install);
        if (!runtime.IsInstalled(settings.ActiveModelSize)) return "RWAI_RuntimeNotInstalled".Translate();
        if (settings.Provider == ModelProvider.ChatGpt)
        {
            var status = AICoreMod.Server?.Transport?.Provider;
            var who = status is { Account.Length: > 0 } ? status.Account : "RWAI_ProviderNotSignedIn".Translate().ToString();
            return "RWAI_RuntimeStatusChatGpt".Translate(who);
        }
        var updates = (settings.AutoUpdateCheck ? "RWAI_AutoUpdateOn" : "RWAI_AutoUpdateOff").Translate();
        return "RWAI_RuntimeStatus".Translate(VersionLabel(install), updates);
    }

    // The installed server's version, marked when it is a test version.
    public static string VersionLabel(RuntimeInstall install)
    {
        ArgumentNullException.ThrowIfNull(install);
        return install.IsPrerelease ? install.ServerVersion + " " + "RWAI_TestVersion".Translate() : install.ServerVersion;
    }

    public override void Draw(Rect inRect)
    {
        Listing_Standard listing = new();
        listing.Begin(inRect);

        var autoUpdate = settings.AutoUpdateCheck;
        var autoUpdateLabel = "RWAI_AutoUpdate".Translate();
        InfoNotice.CheckboxWithInfo(listing, autoUpdateLabel, ref autoUpdate, autoUpdateLabel, "RWAI_AutoUpdateInfo".Translate());
        settings.AutoUpdateCheck = autoUpdate;

        var prereleases = settings.IncludePrereleases;
        var prereleasesLabel = "RWAI_IncludePrereleases".Translate();
        InfoNotice.CheckboxWithInfo(listing, prereleasesLabel, ref prereleases, prereleasesLabel, "RWAI_IncludePrereleasesInfo".Translate());
        settings.IncludePrereleases = prereleases;

        var includeSnapshot = settings.IncludeSnapshotInSaves;
        var snapshotLabel = "RWAI_IncludeSnapshot".Translate();
        InfoNotice.CheckboxWithInfo(listing, snapshotLabel, ref includeSnapshot, snapshotLabel, "RWAI_IncludeSnapshotInfo".Translate());
        settings.IncludeSnapshotInSaves = includeSnapshot;

        var recordEvents = settings.RecordEvents;
        var recordLabel = "RWAI_RecordEvents".Translate();
        InfoNotice.CheckboxWithInfo(listing, recordLabel, ref recordEvents, recordLabel, "RWAI_RecordEventsInfo".Translate());
        settings.RecordEvents = recordEvents;

        listing.Gap(4f);
        DrawProvider(listing);

        if (settings.Provider == ModelProvider.Local)
        {
            listing.Gap(4f);
            var sizeLabel = "RWAI_ModelSize".Translate();
            Rect sizeRow = new(0f, listing.CurHeight, listing.ColumnWidth, 30f);
            InfoNotice.ButtonAfterLabel(sizeRow, sizeLabel, sizeLabel, "RWAI_ModelSizeInfo".Translate());
            ModelSizePicker.Draw(listing, tiers, settings.ActiveModelSize, commands.ChangeTier);

            listing.Gap(12f);
            GUI.color = ColoredText.SubtleGrayColor;
            _ = listing.Label(FilesLine());
            GUI.color = Color.white;
        }
        else
        {
            DrawChatGpt(listing);
        }

        listing.Gap(12f);
        var installed = runtime.IsInstalled(settings.ActiveModelSize);
        var canUpdate = RuntimeActions.For(runtime.State, installed).Overflow.Contains(RuntimeAction.Update);
        if (Button(listing, RuntimeCommands.Label(RuntimeAction.Update), canUpdate)) commands.Run(RuntimeAction.Update);

        listing.GapLine();
        DrawAdvanced(listing);

        if (Prefs.DevMode)
        {
            listing.GapLine();
            _ = listing.Label("Diagnostics");
            listing.Gap(4f);
            if (Button(listing, "Open diagnostics feed", active: true)) DevLogWindow.Toggle();
        }

        listing.GapLine();
        _ = listing.Label("RWAI_Reset".Translate());
        listing.Gap(4f);
        GUI.color = DestructiveColor;
        var reset = Button(listing, RuntimeCommands.Label(RuntimeAction.Reset), active: true);
        GUI.color = Color.white;
        if (reset) commands.Run(RuntimeAction.Reset);

        listing.End();
    }

    public override void Write() => settings.Write();

    public override void Closed()
    {
        files = null;
        portBuffer = null;
        account.Forget();
    }

    // Where the answers come from. A hosted choice shows the notice first, once per notice version; the change
    // itself goes through RuntimeCommands so a running server restarts on it.
    private void DrawProvider(Listing_Standard listing)
    {
        var label = "RWAI_Provider".Translate();
        Rect row = new(0f, listing.CurHeight, listing.ColumnWidth, 30f);
        InfoNotice.ButtonAfterLabel(row, label, label, "RWAI_ProviderInfo".Translate());
        if (!listing.ButtonTextLabeledPct(label, ProviderNotice.ProviderName(settings.Provider), 0.8f, TextAnchor.MiddleLeft)) return;
        var options = ModelProviders.Offered
            .Select(provider => new FloatMenuOption(ProviderNotice.ProviderName(provider), () => ChooseProvider(provider)))
            .ToList();
        Find.WindowStack.Add(new FloatMenu(options));
    }

    private void ChooseProvider(ModelProvider provider)
    {
        if (provider != ModelProvider.Local && ProviderNotice.Needed(settings))
        {
            ProviderNotice.Show(provider, settings, () => commands.ChangeProvider(provider, settings.ProviderModel));
            return;
        }
        commands.ChangeProvider(provider, settings.ProviderModel);
    }

    // The ChatGPT account: sign in, the model, the plan's state, sign out, and whether the plan may be used while
    // the player plays. Everything here reads the status the heartbeat brought; nothing blocks the frame.
    private void DrawChatGpt(Listing_Standard listing)
    {
        listing.Gap(4f);
        var status = account.Status;
        if (status is null || AICoreMod.Server?.Transport is null)
        {
            GUI.color = ColoredText.SubtleGrayColor;
            _ = listing.Label("RWAI_ProviderStartServer".Translate());
            GUI.color = Color.white;
            return;
        }

        if (account.Current == ChatGptAccount.Phase.WaitingForBrowser)
        {
            _ = listing.Label("RWAI_ProviderWaitingForBrowser".Translate());
            if (Button(listing, "RWAI_Cancel".Translate(), active: true)) account.CancelSignIn();
            return;
        }

        if (status.NeedsLogin)
        {
            _ = listing.Label(status.Account.Length > 0
                ? "RWAI_ProviderPlanNotGranted".Translate(status.Account)
                : "RWAI_ProviderSignIn".Translate());
            if (Button(listing, ProviderNotice.ContinueLabel(ModelProvider.ChatGpt), active: account.Current != ChatGptAccount.Phase.Starting))
                StartSignIn();
            DrawAccountError(listing);
            return;
        }

        _ = listing.Label("RWAI_ProviderSignedIn".Translate(status.Account));
        DrawModelPicker(listing, status);

        var allow = settings.AllowBackgroundProviderUse;
        var allowLabel = "RWAI_AllowBackground".Translate();
        InfoNotice.CheckboxWithInfo(listing, allowLabel, ref allow, allowLabel, "RWAI_AllowBackgroundInfo".Translate());
        settings.AllowBackgroundProviderUse = allow;

        GUI.color = ColoredText.SubtleGrayColor;
        _ = listing.Label("RWAI_ProviderUsingPlan".Translate() + " · " + "RWAI_ProviderUsage".Translate(status.Requests, status.TokensIn + status.TokensOut));
        GUI.color = Color.white;
        if (!string.Equals(status.Limit, "ok", StringComparison.Ordinal))
        {
            GUI.color = ColoredText.WarningColor;
            _ = listing.Label("RWAI_ProviderLimitDetail".Translate(status.LimitDetail));
            GUI.color = Color.white;
        }
        var buttons = listing.GetRect(ButtonHeight);
        if (Widgets.ButtonText(new Rect(buttons.x, buttons.y, ButtonWidth, ButtonHeight), "RWAI_ProviderManageUsage".Translate()))
            Application.OpenURL(UsagePage);
        if (Widgets.ButtonText(new Rect(buttons.x + ButtonWidth + 8f, buttons.y, ButtonWidth, ButtonHeight), "RWAI_ProviderSignOut".Translate()))
            account.SignOut();
        DrawAccountError(listing);
    }

    private void StartSignIn()
    {
        if (ProviderNotice.Needed(settings))
        {
            ProviderNotice.Show(ModelProvider.ChatGpt, settings, account.BeginSignIn);
            return;
        }
        account.BeginSignIn();
    }

    private void DrawModelPicker(Listing_Standard listing, ProviderStatusWire status)
    {
        var label = "RWAI_ProviderModel".Translate();
        Rect row = new(0f, listing.CurHeight, listing.ColumnWidth, 30f);
        InfoNotice.ButtonAfterLabel(row, label, label, "RWAI_ProviderModelInfo".Translate());
        var models = account.Models;
        var current = status.Model.Length > 0 ? status.Model : settings.ProviderModel;
        var shown = models?.FirstOrDefault(m => string.Equals(m.Slug, current, StringComparison.Ordinal))?.DisplayName
            ?? (current.Length > 0 ? current : "RWAI_ProviderModelsLoading".Translate().ToString());
        if (!listing.ButtonTextLabeledPct(label, shown, 0.8f, TextAnchor.MiddleLeft)) return;
        if (models is null || models.Count == 0)
        {
            account.RefreshModels();
            return;
        }
        var options = models
            .Select(model => new FloatMenuOption(model.DisplayName, () => commands.ChangeProvider(ModelProvider.ChatGpt, model.Slug)))
            .ToList();
        Find.WindowStack.Add(new FloatMenu(options));
    }

    private void DrawAccountError(Listing_Standard listing)
    {
        if (account.Current != ChatGptAccount.Phase.Failed || account.Error.Length == 0) return;
        GUI.color = ColoredText.WarningColor;
        _ = listing.Label("RWAI_ProviderFailed".Translate(account.Error));
        GUI.color = Color.white;
    }

    // How the mod reaches the server: the pipe it picks itself, or a TCP host and port the player names. The
    // fields write straight to the settings; an unusable address is flagged here and falls back to the pipe at
    // launch (ServerEndpoint.ValidTcp).
    private void DrawAdvanced(Listing_Standard listing)
    {
        _ = listing.Label("RWAI_Advanced".Translate());
        listing.Gap(4f);

        var modeLabel = "RWAI_Endpoint".Translate();
        Rect modeRow = new(0f, listing.CurHeight, listing.ColumnWidth, 30f);
        InfoNotice.ButtonAfterLabel(modeRow, modeLabel, modeLabel, "RWAI_EndpointInfo".Translate());
        if (listing.ButtonTextLabeledPct(modeLabel, EndpointModeName(settings.Connection), 0.8f, TextAnchor.MiddleLeft))
        {
            List<FloatMenuOption> options =
            [
                new FloatMenuOption(EndpointModeName(EndpointMode.Pipe), () => settings.Connection = EndpointMode.Pipe),
                new FloatMenuOption(EndpointModeName(EndpointMode.Tcp), () => settings.Connection = EndpointMode.Tcp),
            ];
            Find.WindowStack.Add(new FloatMenu(options));
        }
        if (settings.Connection != EndpointMode.Tcp) return;

        var hostLabel = "RWAI_TcpHost".Translate();
        settings.TcpHost = Widgets.TextField(FieldRow(listing, hostLabel, "RWAI_TcpHostInfo".Translate()), settings.TcpHost);

        var portLabel = "RWAI_TcpPort".Translate();
        var port = settings.TcpPort;
        var buffer = portBuffer ?? port.ToString(CultureInfo.InvariantCulture);
        Widgets.TextFieldNumeric(FieldRow(listing, portLabel, "RWAI_TcpPortInfo".Translate()), ref port, ref buffer, ServerEndpoint.MinPort, ServerEndpoint.MaxPort);
        settings.TcpPort = port;
        portBuffer = buffer;

        if (ServerEndpoint.ValidTcp(settings.TcpHost, settings.TcpPort) is not null) return;
        GUI.color = ColoredText.WarningColor;
        _ = listing.Label("RWAI_EndpointInvalid".Translate());
        GUI.color = Color.white;
    }

    // A labelled row with the info icon after the label; returns the rect for the field on its right.
    private static Rect FieldRow(Listing_Standard listing, string label, string body)
    {
        var row = listing.GetRect(30f);
        var labelRect = row.LeftPart(0.6f);
        var anchor = Text.Anchor;
        Text.Anchor = TextAnchor.MiddleLeft;
        Widgets.Label(labelRect, label);
        Text.Anchor = anchor;
        InfoNotice.ButtonAfterLabel(labelRect, label, label, body);
        listing.Gap(listing.verticalSpacing);
        var field = row.RightPart(0.4f);
        return new Rect(field.x, field.y + ((field.height - Text.LineHeight) / 2f), field.width, Text.LineHeight);
    }

    private static string EndpointModeName(EndpointMode mode) =>
        (mode == EndpointMode.Tcp ? "RWAI_EndpointTcp" : "RWAI_EndpointPipe").Translate();

    private static bool Button(Listing_Standard listing, string label, bool active)
    {
        var pressed = Widgets.ButtonText(new Rect(0f, listing.CurHeight, ButtonWidth, ButtonHeight), label, active: active);
        listing.Gap(ButtonHeight);
        return pressed;
    }

    private string FilesLine()
    {
        var root = install.Layout.Root;
        if (!runtime.IsInstalled(settings.ActiveModelSize)) return "RWAI_RuntimeFilesMissing".Translate(root);

        var state = runtime.State;
        if (files is not { } known || known.State != state)
        {
            known = (state, DirectorySize(root));
            files = known;
        }
        return "RWAI_RuntimeFiles".Translate(VersionLabel(install), Gigabytes(known.Bytes), root);
    }

    private static long DirectorySize(string root)
    {
        try
        {
            return new DirectoryInfo(root).EnumerateFiles("*", SearchOption.AllDirectories).Sum(file => file.Length);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LogTool.Warning($"Could not measure the runtime directory: {ex.Message}");
            return 0;
        }
    }

    private static string Gigabytes(long bytes) =>
        (bytes / (1024.0 * 1024 * 1024)).ToString("0.0", CultureInfo.CurrentCulture) + " GB";
}
