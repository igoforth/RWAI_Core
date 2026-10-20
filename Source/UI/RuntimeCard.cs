using System.Globalization;
using UnityEngine;
using Verse;

namespace AICore;

// Core's own card. On the shelf it shows the server version and the update preference; behind it sit the
// knobs the player rarely touches: automatic updates, the tier, where the files are, where the answers come
// from and the chosen provider's settings. Every action (start, stop, update, reset, the accounts) lives in
// the status bar and the accounts strip above the shelf.
public sealed class RuntimeCardPage(AICoreSettings settings, RuntimeSupervisor runtime, RuntimeInstall install, RuntimeCommands commands) : SettingsCardPage
{
    private const float ButtonWidth = 180f;
    private const float ButtonHeight = 30f;
    private readonly IReadOnlyDictionary<ModelSize, (string name, int vramMb)> tiers = ModelTiers.Available(AICoreMod.VramMb);
    private readonly ChatGptAccount account = AICoreMod.ChatGptAccount ?? new(() => AICoreMod.Server?.Transport);
    private readonly ClaudeCodeAccount claude = AICoreMod.ClaudeCodeAccount ?? new(() => AICoreMod.Server?.Transport);
    private readonly CustomServerSetup setup = AICoreMod.CustomServerSetup ?? new(() => AICoreMod.Server?.Transport);
    // What the key field shows: one mark per typed character; the key itself stays in the setup
    private string keyMask = "";
    // The directory walk is done once per runtime state while the page is open.
    private (RuntimeState State, long Bytes)? files;
    // Last frame's content height and the scroll position, for the page's scroll view.
    private float contentHeight;
    private Vector2 pageScroll;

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
            // the server's state is the status bar's job; the card's dot and tooltip say only which parts could not be
            // patched in (ModPatches), since that is fixed by the mod list rather than by a button
            () => AICoreMod.Patches.Failed,
            ModPatches.Tooltip(content.ModMetaData.Description, AICoreMod.Patches));
    }

    public static string StatusLine(AICoreSettings settings, RuntimeSupervisor runtime, RuntimeInstall install)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(runtime);
        ArgumentNullException.ThrowIfNull(install);
        if (!runtime.IsInstalled(settings.ActiveModelSize)) return "RWAI_RuntimeNotInstalled".Translate();
        if (settings.Provider == ModelProvider.ChatGpt)
        {
            var known = AICoreMod.ChatGptAccount;
            var who = known is { SignedIn: true } ? known.AccountName : "RWAI_ProviderNotSignedIn".Translate().ToString();
            return "RWAI_RuntimeStatusChatGpt".Translate(who);
        }
        if (settings.Provider == ModelProvider.ClaudeCode)
        {
            var known = AICoreMod.ClaudeCodeAccount;
            var who = known is { SignedIn: true } ? known.AccountName : "RWAI_ProviderNotSignedIn".Translate().ToString();
            return "RWAI_RuntimeStatusClaude".Translate(who);
        }
        if (settings.Provider == ModelProvider.CustomServer)
        {
            var known = AICoreMod.CustomServerSetup;
            var where = known is { SetUp: true } ? known.KnownAddress : "RWAI_ProviderNoAddress".Translate().ToString();
            return "RWAI_RuntimeStatusCustom".Translate(where);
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
        // the page can outgrow the host: it draws into a view as tall as last frame's content, with the scrollbar
        // only when that exceeds the viewport (the wheel scrolls either way)
        var needsBar = contentHeight > inRect.height;
        Rect view = new(0f, 0f, inRect.width - (needsBar ? 16f : 0f), Math.Max(inRect.height, contentHeight));
        Widgets.BeginScrollView(inRect, ref pageScroll, view, showScrollbars: needsBar);
        Listing_Standard listing = new();
        listing.Begin(view);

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

        var showBackstories = settings.ShowBackstories;
        var backstoriesLabel = "RWAI_ShowBackstories".Translate();
        InfoNotice.CheckboxWithInfo(listing, backstoriesLabel, ref showBackstories, backstoriesLabel, "RWAI_ShowBackstoriesInfo".Translate());
        settings.ShowBackstories = showBackstories;

        listing.Gap(4f);
        DrawProvider(listing);

        if (settings.Provider == ModelProvider.Local)
        {
            listing.Gap(4f);
            var sizeLabel = "RWAI_ModelSize".Translate();
            Rect sizeRow = new(0f, listing.CurHeight, listing.ColumnWidth, 30f);
            InfoNotice.ButtonAtRowEnd(sizeRow, sizeLabel, "RWAI_ModelSizeInfo".Translate());
            ModelSizePicker.Draw(listing, tiers, settings.ActiveModelSize, commands.ChangeTier);

            listing.Gap(12f);
            GUI.color = ColoredText.SubtleGrayColor;
            _ = listing.Label(FilesLine());
            GUI.color = Color.white;
        }
        else if (settings.Provider == ModelProvider.CustomServer)
        {
            DrawCustom(listing);
        }
        else if (settings.Provider == ModelProvider.ClaudeCode)
        {
            DrawClaude(listing);
        }
        else
        {
            DrawChatGpt(listing);
        }

#if DEVLOG
        if (Prefs.DevMode)
        {
            listing.GapLine();
            _ = listing.Label("Diagnostics");
            listing.Gap(4f);
            if (Button(listing, "Open diagnostics feed", active: true)) DevLogWindow.Toggle();
        }
#endif

        contentHeight = listing.CurHeight + 8f;
        listing.End();
        Widgets.EndScrollView();
    }

    public override void Write() => settings.Write();

    public override void Closed()
    {
        files = null;
        account.Forget();
        claude.Forget();
        setup.Forget();
        keyMask = "";
    }

    // Where the answers come from. A hosted choice shows the notice first, once per notice version; the change
    // itself goes through RuntimeCommands so a running server restarts on it.
    private void DrawProvider(Listing_Standard listing)
    {
        var label = "RWAI_Provider".Translate();
        if (!PickerRow(listing, label, ProviderNotice.ProviderName(settings.Provider), "RWAI_ProviderInfo".Translate())) return;
        var options = ModelProviders.Offered
            .Select(provider => new FloatMenuOption(ProviderNotice.ProviderName(provider), () => ChooseProvider(provider)))
            .ToList();
        Find.WindowStack.Add(new FloatMenu(options));
    }

    private void ChooseProvider(ModelProvider provider)
    {
        if (provider != ModelProvider.Local && ProviderNotice.Needed(settings))
        {
            ProviderNotice.Show(provider, settings, () => commands.ChangeProvider(provider));
            return;
        }
        commands.ChangeProvider(provider);
    }

    // The ChatGPT provider's settings: the model picker, and the usage and limit lines while the ChatGPT server is
    // up. Signing in and out, the limit's action and the usage page are the accounts strip's; while the account is
    // not signed in the block only says so.
    private void DrawChatGpt(Listing_Standard listing)
    {
        listing.Gap(4f);
        if (!account.SignedIn)
        {
            GUI.color = ColoredText.SubtleGrayColor;
            _ = listing.Label(account.AccountName.Length > 0
                ? "RWAI_ProviderPlanNotGranted".Translate(account.AccountName)
                : "RWAI_ProviderSignIn".Translate());
            GUI.color = Color.white;
            return;
        }
        if (account.Live is not { } live) return;
        DrawModelPicker(listing, ModelProvider.ChatGpt, "RWAI_ProviderModel".Translate(), "RWAI_ProviderModelInfo".Translate(),
            DefaultModelLabel(live, account.Models), account.Models, account.RefreshModels);
        UsageLines(listing, "RWAI_ProviderUsingPlan".Translate(), live);
    }

    // Claude Code's settings: which copy answers, and for the copy installed here its update and sign-out (Claude
    // Code's own claude auth logout; the player's own install is signed out in Claude Code itself), then the model
    // alias picker and the usage line while the Claude Code server is up. Installing and signing in are the accounts
    // strip's; while the program is not ready the block only says so.
    private void DrawClaude(Listing_Standard listing)
    {
        listing.Gap(4f);
        if (claude.Installed && claude.Version.Length > 0)
        {
            GUI.color = ColoredText.SubtleGrayColor;
            _ = listing.Label((claude.Managed ? "RWAI_ClaudeManagedCopy" : "RWAI_ClaudeOwnCopy").Translate(claude.Version));
            GUI.color = Color.white;
            if (claude.Managed && !claude.Busy)
            {
                var actions = new List<ButtonSpec> { new("RWAI_ClaudeUpdate".Translate(), claude.RequestUpdate) };
                if (claude.SignedIn) actions.Add(new ButtonSpec("RWAI_ProviderSignOut".Translate(), claude.RequestSignOut));
                Buttons(listing, actions);
            }
        }
        if (claude.Current is not (ClaudeCodeAccount.State.SignedIn or ClaudeCodeAccount.State.Limited))
        {
            GUI.color = ColoredText.SubtleGrayColor;
            _ = listing.Label(claude.Current switch
            {
                ClaudeCodeAccount.State.NotSignedIn => "RWAI_AccountInstalledNotSignedIn".Translate(),
                ClaudeCodeAccount.State.OutsideSandbox => "RWAI_AccountOutsideSandbox".Translate(),
                _ => "RWAI_AccountNotInstalled".Translate(),
            });
            GUI.color = Color.white;
            return;
        }
        if (claude.Live is not { } live) return;
        var models = claude.Models;
        string Name(string slug) => models?.FirstOrDefault(m => string.Equals(m.Slug, slug, StringComparison.Ordinal))?.DisplayName ?? slug;
        var picked = settings.ModelFor(ModelProvider.ClaudeCode);
        var shown = picked.Length > 0 ? Name(picked)
            : live.Model.Length > 0 ? "RWAI_ProviderModelDefault".Translate(Name(live.Model)).ToString()
            : "RWAI_ProviderModelCliDefault".Translate().ToString();
        DrawModelPicker(listing, ModelProvider.ClaudeCode, "RWAI_ProviderModelClaude".Translate(), "RWAI_ProviderModelClaudeInfo".Translate(), shown, models, claude.RefreshModels);
        UsageLines(listing, "RWAI_ProviderUsingClaude".Translate(), live);
    }

    private static void UsageLines(Listing_Standard listing, string plan, ProviderStatusWire live)
    {
        GUI.color = ColoredText.SubtleGrayColor;
        _ = listing.Label(plan + " · " + "RWAI_ProviderUsage".Translate(live.Requests, live.TokensIn + live.TokensOut));
        GUI.color = Color.white;
        if (!string.Equals(live.Limit, "ok", StringComparison.Ordinal))
        {
            GUI.color = ColoredText.WarningColor;
            _ = listing.Label("RWAI_ProviderLimitDetail".Translate(live.LimitDetail));
            GUI.color = Color.white;
        }
    }

    // The picker row for a hosted provider's model: the list is fetched on the first click when it is not known yet.
    private void DrawModelPicker(Listing_Standard listing, ModelProvider provider, string label, string info, string shown, IReadOnlyList<ProviderModelWire>? models, Action refresh)
    {
        if (!PickerRow(listing, label, shown, info)) return;
        if (models is null || models.Count == 0)
        {
            refresh();
            return;
        }
        var options = models
            .Select(model => new FloatMenuOption(model.DisplayName, () => commands.ChangeProvider(provider, model.Slug)))
            .ToList();
        Find.WindowStack.Add(new FloatMenu(options));
    }

    // A server the player runs: the address, the key, the model, and Check, which saves the three through the
    // server (the key goes into its owner-only record, never the settings file) and reports what it reached.
    private void DrawCustom(Listing_Standard listing)
    {
        listing.Gap(4f);
        if (AICoreMod.Server?.Transport is null)
        {
            GUI.color = ColoredText.SubtleGrayColor;
            _ = listing.Label("RWAI_ProviderStartServer".Translate());
            GUI.color = Color.white;
            return;
        }
        setup.LoadOnce();

        var addressLabel = "RWAI_CustomAddress".Translate();
        setup.Address = Widgets.TextField(FieldRow(listing, addressLabel, "RWAI_CustomAddressInfo".Translate()), setup.Address);

        var keyLabel = "RWAI_CustomKey".Translate();
        var keyRect = FieldRow(listing, keyLabel, "RWAI_CustomKeyInfo".Translate());
        var typed = Widgets.TextField(keyRect, keyMask);
        if (!string.Equals(typed, keyMask, StringComparison.Ordinal)) EditKey(typed);
        if (keyMask.Length == 0 && setup.HasKey)
        {
            GUI.color = ColoredText.SubtleGrayColor;
            var hint = new Rect(keyRect.x + 4f, keyRect.y, keyRect.width, keyRect.height);
            Widgets.Label(hint, "RWAI_CustomKeySaved".Translate());
            GUI.color = Color.white;
        }

        var modelLabel = "RWAI_CustomModel".Translate();
        if (setup.Models.Count > 0)
        {
            var shown = setup.Models.FirstOrDefault(m => string.Equals(m.Slug, setup.Model, StringComparison.Ordinal))?.DisplayName ?? setup.Model;
            if (PickerRow(listing, modelLabel, shown, "RWAI_CustomModelInfo".Translate()))
            {
                var options = setup.Models
                    .Select(model => new FloatMenuOption(model.DisplayName, () => { setup.Model = model.Slug; setup.Check(); }))
                    .ToList();
                Find.WindowStack.Add(new FloatMenu(options));
            }
        }
        else
        {
            setup.Model = Widgets.TextField(FieldRow(listing, modelLabel, "RWAI_CustomModelInfo".Translate()), setup.Model);
        }

        var checking = setup.Current == CustomServerSetup.Phase.Checking;
        Buttons(listing, [new ButtonSpec((checking ? "RWAI_CustomChecking" : "RWAI_CustomCheck").Translate(), setup.Check, !checking)]);

        var status = setup.Checked ?? setup.Live;
        if (setup.Error.Length > 0 && (status is null || !status.Ready))
        {
            GUI.color = ColoredText.WarningColor;
            _ = listing.Label("RWAI_CustomCheckFailed".Translate());
            GUI.color = Color.white;
            var technical = setup.Error;
            Buttons(listing, [new ButtonSpec("RWAI_ShowDetails".Translate(), () => ErrorNotice.Show("RWAI_CheckFailedTitle".Translate(), "RWAI_CheckFailedReason".Translate(), technical))]);
        }
        else if (status is { Ready: true })
        {
            GUI.color = ColoredText.SubtleGrayColor;
            _ = listing.Label("RWAI_CustomReachable".Translate(status.Account, setup.Models.Count) + " " + "RWAI_CustomUsage".Translate(status.Requests, status.TokensIn + status.TokensOut));
            GUI.color = Color.white;
        }
        else if (status is { Limit: not "ok" })
        {
            GUI.color = ColoredText.WarningColor;
            _ = listing.Label("RWAI_CustomCheckFailed".Translate());
            GUI.color = Color.white;
            var technical = status.LimitDetail;
            Buttons(listing, [new ButtonSpec("RWAI_ShowDetails".Translate(), () => ErrorNotice.Show("RWAI_CheckFailedTitle".Translate(), "RWAI_CheckFailedReason".Translate(), technical))]);
        }
        if (setup.Checked is { Ready: true } && (settings.Provider != ModelProvider.CustomServer || !string.Equals(settings.ModelFor(ModelProvider.CustomServer), setup.Model, StringComparison.Ordinal)))
            commands.ChangeProvider(ModelProvider.CustomServer, setup.Model);
    }

    // The key field shows one mark per character; what the player adds or removes applies to the key itself.
    private void EditKey(string typed)
    {
        var key = setup.Key ?? "";
        if (typed.StartsWith(keyMask, StringComparison.Ordinal))
            key += typed[keyMask.Length..];
        else if (keyMask.StartsWith(typed, StringComparison.Ordinal) && typed.Length <= key.Length)
            key = key[..typed.Length];
        else
            key = typed;
        setup.Key = key;
        keyMask = new string('*', key.Length);
    }

    // What the picker shows: the picked model's name, or the default with the job that goes elsewhere named, in plain
    // words. A pick the account's list does not hold is one the server set aside for its default.
    private string DefaultModelLabel(ProviderStatusWire status, IReadOnlyList<ProviderModelWire>? models)
    {
        string Name(string slug) => models?.FirstOrDefault(m => string.Equals(m.Slug, slug, StringComparison.Ordinal))?.DisplayName ?? slug;
        var picked = settings.ModelFor(ModelProvider.ChatGpt);
        if (picked.Length > 0 && (models is null || models.Any(m => string.Equals(m.Slug, picked, StringComparison.Ordinal)))) return Name(picked);
        if (status.Model.Length == 0) return "RWAI_ProviderModelsLoading".Translate();
        string? Elsewhere(string job) => status.PreferredModels is { } preferred && preferred.TryGetValue(job, out var model) && !string.Equals(model, status.Model, StringComparison.Ordinal) ? model : null;
        var memories = Elsewhere("consolidate");
        var conversations = Elsewhere("converse");
        if (memories is not null && conversations is not null)
        {
            return string.Equals(memories, conversations, StringComparison.Ordinal)
                ? "RWAI_ProviderModelDefaultMemoriesConversations".Translate(Name(status.Model), Name(memories))
                : "RWAI_ProviderModelDefaultSplit".Translate(Name(status.Model), Name(memories), Name(conversations));
        }
        if (memories is not null) return "RWAI_ProviderModelDefaultMemories".Translate(Name(status.Model), Name(memories));
        if (conversations is not null) return "RWAI_ProviderModelDefaultConversations".Translate(Name(status.Model), Name(conversations));
        return "RWAI_ProviderModelDefault".Translate(Name(status.Model));
    }

    // A row of buttons sized to their labels, packed to the left of the listing by drawing the row mirrored:
    // the layout packs from the right, so the row rect is as wide as the buttons need.
    private static void Buttons(Listing_Standard listing, IReadOnlyList<ButtonSpec> buttons)
    {
        var probe = ButtonRow.Layout(new Rect(0f, 0f, 10_000f, ButtonHeight), buttons);
        var width = probe.Buttons.Count > 0 ? 10_000f - probe.Buttons[0].x : 0f;
        var row = new Rect(0f, listing.CurHeight, Math.Min(width, listing.ColumnWidth), ButtonHeight);
        _ = ButtonRow.Draw(row, buttons);
        listing.Gap(ButtonHeight + 4f);
    }

    // A labelled row with the field before the info column; returns the field's rect (SettingsRowLayout).
    private static Rect FieldRow(Listing_Standard listing, string label, string body)
    {
        var row = listing.GetRect(30f);
        var layout = SettingsRowLayout.Compute(row, 0.4f, Text.LineHeight);
        var anchor = Text.Anchor;
        Text.Anchor = TextAnchor.MiddleLeft;
        Widgets.Label(layout.Label, label);
        Text.Anchor = anchor;
        _ = InfoNotice.Button(layout.Info, label, body);
        listing.Gap(listing.verticalSpacing);
        return layout.Control;
    }

    // A labelled picker button before the info column; true when pressed.
    private static bool PickerRow(Listing_Standard listing, string label, string value, string body)
    {
        Rect row = new(0f, listing.CurHeight, listing.ColumnWidth, 30f);
        var full = listing.ColumnWidth;
        listing.ColumnWidth = full - SettingsRowLayout.InfoColumn;
        var pressed = listing.ButtonTextLabeledPct(label, value, 0.8f, TextAnchor.MiddleLeft);
        listing.ColumnWidth = full;
        _ = InfoNotice.Button(SettingsRowLayout.Compute(row, 0f, InfoNotice.IconSize).Info, label, body);
        return pressed;
    }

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
