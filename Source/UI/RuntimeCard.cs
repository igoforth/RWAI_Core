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
    private readonly IReadOnlyDictionary<AICoreSettings.ModelSize, (string name, int vramMb)> tiers = ModelTiers.AvailableNow();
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
        var updates = (settings.AutoUpdateCheck ? "RWAI_AutoUpdateOn" : "RWAI_AutoUpdateOff").Translate();
        return "RWAI_RuntimeStatus".Translate(install.ServerVersion.ToString(), updates);
    }

    public override void Draw(Rect inRect)
    {
        Listing_Standard listing = new();
        listing.Begin(inRect);

        var autoUpdate = settings.AutoUpdateCheck;
        var autoUpdateLabel = "RWAI_AutoUpdate".Translate();
        InfoNotice.CheckboxWithInfo(listing, autoUpdateLabel, ref autoUpdate, autoUpdateLabel, "RWAI_AutoUpdateInfo".Translate());
        settings.AutoUpdateCheck = autoUpdate;

        var includeSnapshot = settings.IncludeSnapshotInSaves;
        var snapshotLabel = "RWAI_IncludeSnapshot".Translate();
        InfoNotice.CheckboxWithInfo(listing, snapshotLabel, ref includeSnapshot, snapshotLabel, "RWAI_IncludeSnapshotInfo".Translate());
        settings.IncludeSnapshotInSaves = includeSnapshot;

        var recordEvents = settings.RecordEvents;
        var recordLabel = "RWAI_RecordEvents".Translate();
        InfoNotice.CheckboxWithInfo(listing, recordLabel, ref recordEvents, recordLabel, "RWAI_RecordEventsInfo".Translate());
        settings.RecordEvents = recordEvents;

        listing.Gap(4f);
        var sizeLabel = "RWAI_ModelSize".Translate();
        Rect sizeRow = new(0f, listing.CurHeight, listing.ColumnWidth, 30f);
        InfoNotice.ButtonAfterLabel(sizeRow, sizeLabel, sizeLabel, "RWAI_ModelSizeInfo".Translate());
        ModelSizePicker.Draw(listing, tiers, settings.ActiveModelSize, commands.ChangeTier);

        listing.Gap(12f);
        GUI.color = ColoredText.SubtleGrayColor;
        _ = listing.Label(FilesLine());
        GUI.color = Color.white;

        listing.Gap(12f);
        var installed = runtime.IsInstalled(settings.ActiveModelSize);
        var canUpdate = RuntimeActions.For(runtime.State, installed).Overflow.Contains(RuntimeAction.Update);
        if (Button(listing, RuntimeCommands.Label(RuntimeAction.Update), canUpdate)) commands.Run(RuntimeAction.Update);

        listing.GapLine();
        DrawAdvanced(listing);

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
                new FloatMenuOption(EndpointModeName(AICoreSettings.EndpointMode.Pipe), () => settings.Connection = AICoreSettings.EndpointMode.Pipe),
                new FloatMenuOption(EndpointModeName(AICoreSettings.EndpointMode.Tcp), () => settings.Connection = AICoreSettings.EndpointMode.Tcp),
            ];
            Find.WindowStack.Add(new FloatMenu(options));
        }
        if (settings.Connection != AICoreSettings.EndpointMode.Tcp) return;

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

    private static string EndpointModeName(AICoreSettings.EndpointMode mode) =>
        (mode == AICoreSettings.EndpointMode.Tcp ? "RWAI_EndpointTcp" : "RWAI_EndpointPipe").Translate();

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
        return "RWAI_RuntimeFiles".Translate(install.ServerVersion.ToString(), Gigabytes(known.Bytes), root);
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
