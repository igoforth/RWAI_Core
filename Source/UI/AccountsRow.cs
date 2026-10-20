using UnityEngine;
using Verse;

namespace AICore;

// The accounts strip under the status bar: one row per hosted provider the build offers, each with its state in
// plain words and the one action that follows, visible whichever provider answers the jobs and in every runtime
// state. Signing in or setting up from here selects that provider, starts the server when it is not running, and
// shows the notice first when the player has not read this version of it.
public sealed class AccountsRow(AICoreSettings settings, RuntimeSupervisor runtime, RuntimeCommands commands, ChatGptAccount account, ClaudeCodeAccount claude, CustomServerSetup setup)
{
    private const float ButtonMinWidth = 90f;
    private const float ButtonPadding = 12f;
    private const float ButtonHeight = 22f;
    private const float Padding = 10f;
    private static readonly Color Background = new(0f, 0f, 0f, 0.25f);

    public static int Rows => ModelProviders.Offered.Count(provider => provider != ModelProvider.Local);

    public void Draw(Rect rect)
    {
        Widgets.DrawBoxSolid(rect, Background);
        account.Pump(runtime.State);
        claude.Pump(runtime.State);
        var row = new Rect(rect.x, rect.y, rect.width, ShelfLayout.AccountRowHeight);
        foreach (var provider in ModelProviders.Offered)
        {
            if (provider == ModelProvider.Local) continue;
            if (provider == ModelProvider.ChatGpt) DrawChatGpt(row);
            else if (provider == ModelProvider.ClaudeCode) DrawClaude(row);
            else if (provider == ModelProvider.CustomServer) DrawCustom(row);
            row.y += ShelfLayout.AccountRowHeight;
        }
    }

    // The sign-in flow shared with the Runtime card: the notice first when it is due, then the account's request,
    // which the strip and the card both pump until the right server is up.
    public static void SignInToChatGpt(AICoreSettings settings, RuntimeCommands commands, RuntimeSupervisor runtime, ChatGptAccount account)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(commands);
        ArgumentNullException.ThrowIfNull(runtime);
        ArgumentNullException.ThrowIfNull(account);
        if (ProviderNotice.Needed(settings))
        {
            ProviderNotice.Show(ModelProvider.ChatGpt, settings, () => Begin(settings, commands, runtime, account));
            return;
        }
        Begin(settings, commands, runtime, account);
    }

    private static void Begin(AICoreSettings settings, RuntimeCommands commands, RuntimeSupervisor runtime, ChatGptAccount account)
    {
        commands.ChangeProvider(ModelProvider.ChatGpt);
        if (runtime.State is RuntimeState.Disabled or RuntimeState.Faulted) commands.Run(RuntimeAction.Start);
        account.RequestSignIn();
    }

    // The sign-out: the record is the ChatGPT server's to delete, so the server is started when it is not up and
    // the request waits for it the way a sign-in does.
    private static void SignOutOfChatGpt(AICoreSettings settings, RuntimeCommands commands, RuntimeSupervisor runtime, ChatGptAccount account)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(commands);
        ArgumentNullException.ThrowIfNull(runtime);
        ArgumentNullException.ThrowIfNull(account);
        commands.ChangeProvider(ModelProvider.ChatGpt);
        if (runtime.State is RuntimeState.Disabled or RuntimeState.Faulted) commands.Run(RuntimeAction.Start);
        account.RequestSignOut();
    }

    // The account's state in plain words and the actions that follow; the limit and the sign-in phases come from
    // the live ChatGPT server, the signed-in state from whatever was last reported about the record.
    private void DrawChatGpt(Rect row)
    {
        var selected = settings.Provider == ModelProvider.ChatGpt;
        ButtonSpec SignIn() => new("RWAI_AccountSignIn".Translate(), () => SignInToChatGpt(settings, commands, runtime, account));
        ButtonSpec Cancel() => new("RWAI_Cancel".Translate(), account.CancelSignIn);
        ButtonSpec ManageUsage() => new("RWAI_ProviderManageUsage".Translate(), () => Application.OpenURL(ChatGptAccount.UsagePage));
        ButtonSpec SignOut() => new("RWAI_ProviderSignOut".Translate(), () => SignOutOfChatGpt(settings, commands, runtime, account));
        ButtonSpec Details() => new("RWAI_ShowDetails".Translate(), () => ChatGptAccount.ShowError(account));
        string text;
        IReadOnlyList<ButtonSpec> buttons;
        if (account.Pending)
        {
            text = "RWAI_AccountStarting".Translate();
            buttons = [Cancel()];
        }
        else if (account.Current is ChatGptAccount.Phase.WaitingForBrowser or ChatGptAccount.Phase.Finishing)
        {
            text = (account.Current == ChatGptAccount.Phase.Finishing ? "RWAI_AccountFinishing" : "RWAI_ProviderWaitingForBrowser").Translate();
            buttons = [Cancel()];
        }
        else if (account.Current == ChatGptAccount.Phase.Failed && account.Error.Length > 0 && account.PlanNeeded)
        {
            text = "RWAI_AccountPlanNeeded".Translate();
            buttons = [Details(), new ButtonSpec("RWAI_SeePlans".Translate(), () => Application.OpenURL(ChatGptAccount.PlansPage))];
        }
        else if (account.Current == ChatGptAccount.Phase.Failed && account.Error.Length > 0)
        {
            text = "RWAI_AccountSignInFailed".Translate();
            buttons = [Details(), SignIn()];
        }
        else if (account.SignedIn)
        {
            text = account.Limited ? "RWAI_ProviderLimited".Translate() + ", " + account.AccountName : "RWAI_ProviderSignedIn".Translate(account.AccountName);
            buttons = [ManageUsage(), SignOut()];
        }
        else
        {
            text = "RWAI_AccountNotSignedIn".Translate();
            buttons = [SignIn()];
        }
        DrawRow(row, "ChatGPT", text, selected, buttons);
    }

    // Claude Code on this machine, as the server's probe last reported it (every hello) and the Claude Code server's
    // status while it runs, with the install, sign-in or uninstall this row started. Install for you and Sign in
    // select Claude Code, start its server when it is not running and ask the account to set up: the official release
    // is installed when no copy runs, then Claude Code's own sign-in opens in the browser. Uninstall is offered for
    // the copy RimWorldAI installed only; which provider answers is the Runtime card's "Answers come from".
    private void DrawClaude(Rect row)
    {
        var selected = settings.Provider == ModelProvider.ClaudeCode;
        ButtonSpec InstallForYou() => new("RWAI_AccountInstallForYou".Translate(), () => SetUpClaude(settings, commands, runtime, claude));
        ButtonSpec SignIn() => new("RWAI_AccountSignIn".Translate(), () => SetUpClaude(settings, commands, runtime, claude));
        ButtonSpec Cancel() => new("RWAI_Cancel".Translate(), claude.Cancel);
        ButtonSpec ManageUsage() => new("RWAI_ProviderManageUsage".Translate(), () => Application.OpenURL(ClaudeCodeAccount.UsagePage));
        ButtonSpec Details() => new("RWAI_ShowDetails".Translate(), () => ClaudeCodeAccount.ShowError(claude));
        ButtonSpec Uninstall() => new("RWAI_AccountUninstall".Translate(), () => ConfirmUninstall(commands, runtime, claude));
        // the managed copy's own states end with Uninstall, the player's own installation's never do
        IReadOnlyList<ButtonSpec> WithUninstall(params ButtonSpec[] first) => claude.Managed ? [.. first, Uninstall()] : first;
        string text;
        IReadOnlyList<ButtonSpec> buttons;
        switch (claude.Activity)
        {
            case ClaudeCodeAccount.Phase.Starting:
                text = "RWAI_AccountStarting".Translate();
                buttons = [Cancel()];
                break;
            case ClaudeCodeAccount.Phase.Installing:
                text = "RWAI_AccountInstallingClaude".Translate(claude.InstallPercent);
                buttons = [];
                break;
            case ClaudeCodeAccount.Phase.SigningIn:
                text = "RWAI_ProviderWaitingForBrowser".Translate();
                buttons = [Cancel()];
                break;
            case ClaudeCodeAccount.Phase.Uninstalling:
                text = "RWAI_AccountUninstallingClaude".Translate();
                buttons = [];
                break;
            case ClaudeCodeAccount.Phase.Failed:
                (text, buttons) = claude.FailedOperation switch
                {
                    ClaudeCodeAccount.Operation.Install => ("RWAI_AccountInstallFailed".Translate().ToString(), (IReadOnlyList<ButtonSpec>)[Details(), InstallForYou()]),
                    ClaudeCodeAccount.Operation.Uninstall => ("RWAI_AccountUninstallFailed".Translate().ToString(), [Details(), Uninstall()]),
                    _ => ("RWAI_AccountSignInFailed".Translate().ToString(), [Details(), SignIn()]),
                };
                break;
            default:
                (text, buttons) = claude.Current switch
                {
                    ClaudeCodeAccount.State.NotInstalled => ("RWAI_AccountNotInstalled".Translate().ToString(), (IReadOnlyList<ButtonSpec>)[InstallForYou()]),
                    ClaudeCodeAccount.State.OutsideSandbox => ("RWAI_AccountOutsideSandbox".Translate().ToString(), [Details(), InstallForYou()]),
                    ClaudeCodeAccount.State.NotSignedIn => ((claude.SignedInOffPlan ? "RWAI_AccountClaudeOffPlan" : "RWAI_AccountInstalledNotSignedIn").Translate().ToString(), WithUninstall(SignIn())),
                    ClaudeCodeAccount.State.Limited => ("RWAI_ProviderLimited".Translate().ToString(), WithUninstall(Details(), ManageUsage())),
                    _ => ("RWAI_AccountClaudePlan".Translate(claude.AccountName).ToString(), WithUninstall(ManageUsage())),
                };
                break;
        }
        DrawRow(row, "Claude Code", text, selected, buttons);
    }

    // The setup shared with the welcome: the notice first when it is due, then Claude Code selected, its server
    // started when it is not running, and the account asked to install and sign in, which the strip and the
    // scheduled task pump until the Claude Code server is up.
    public static void SetUpClaude(AICoreSettings settings, RuntimeCommands commands, RuntimeSupervisor runtime, ClaudeCodeAccount claude)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(commands);
        ArgumentNullException.ThrowIfNull(runtime);
        ArgumentNullException.ThrowIfNull(claude);
        void Begin()
        {
            UseClaude(settings, commands, runtime);
            claude.RequestSetup();
        }
        if (ProviderNotice.Needed(settings))
        {
            ProviderNotice.Show(ModelProvider.ClaudeCode, settings, Begin);
            return;
        }
        Begin();
    }

    // Uninstall behind a destructive confirmation. Any provider's server removes the copy, so the provider stays as
    // it is; a stopped runtime is started for it, the way the ChatGPT sign-out starts its server.
    private static void ConfirmUninstall(RuntimeCommands commands, RuntimeSupervisor runtime, ClaudeCodeAccount claude) =>
        Confirmation.Show(
            "RWAI_ClaudeUninstallTitle".Translate(),
            "RWAI_ClaudeUninstallBody".Translate(),
            "RWAI_AccountUninstall".Translate(),
            () =>
            {
                if (runtime.State is RuntimeState.Disabled or RuntimeState.Faulted) commands.Run(RuntimeAction.Start);
                claude.RequestUninstall();
            },
            destructive: true);

    private static void UseClaude(AICoreSettings settings, RuntimeCommands commands, RuntimeSupervisor runtime)
    {
        if (settings.Provider != ModelProvider.ClaudeCode) commands.ChangeProvider(ModelProvider.ClaudeCode);
        if (runtime.State is RuntimeState.Disabled or RuntimeState.Faulted) commands.Run(RuntimeAction.Start);
    }

    // The saved server as last reported while it is not the one running; the live check's answer while it is.
    private void DrawCustom(Rect row)
    {
        var selected = settings.Provider == ModelProvider.CustomServer;
        var status = selected ? setup.Live : null;
        ButtonSpec Check() => new("RWAI_CustomCheck".Translate(), setup.Check);
        string text;
        IReadOnlyList<ButtonSpec> buttons;
        if (!selected || runtime.State is RuntimeState.Disabled or RuntimeState.Faulted)
        {
            text = setup.SetUp ? "RWAI_AccountServer".Translate(setup.KnownAddress, setup.KnownModel) : "RWAI_AccountNotSetUp".Translate();
            buttons = [new ButtonSpec("RWAI_AccountSetUp".Translate(), SetUpCustom)];
        }
        else if (status is { Account.Length: 0 })
        {
            setup.LoadOnce();
            text = "RWAI_AccountEnterAddress".Translate();
            buttons = [];
        }
        else if (status is { Ready: true })
        {
            text = "RWAI_AccountServer".Translate(status.Account, status.Model);
            buttons = [Check()];
        }
        else if (status is not null)
        {
            text = "RWAI_AccountCouldNotReach".Translate(status.Account);
            buttons = status.LimitDetail.Length > 0 || status.LastError.Length > 0
                ? [new ButtonSpec("RWAI_ShowDetails".Translate(), ShowCheckError), Check()]
                : [Check()];
        }
        else
        {
            text = "RWAI_AccountStarting".Translate();
            buttons = [];
        }
        DrawRow(row, "RWAI_ProviderCustom".Translate(), text, selected, buttons);
    }

    private void SetUpCustom()
    {
        void Begin()
        {
            commands.ChangeProvider(ModelProvider.CustomServer);
            if (runtime.State is RuntimeState.Disabled or RuntimeState.Faulted) commands.Run(RuntimeAction.Start);
        }
        if (ProviderNotice.Needed(settings))
        {
            ProviderNotice.Show(ModelProvider.CustomServer, settings, Begin);
            return;
        }
        Begin();
    }

    // The provider's name and state on the left, its buttons (sized to their labels) packed on the right.
    private static void DrawRow(Rect row, string name, string text, bool selected, IReadOnlyList<ButtonSpec> buttons)
    {
        var anchor = Text.Anchor;
        var font = Text.Font;
        Text.Font = GameFont.Small;
        Text.Anchor = TextAnchor.MiddleLeft;
        var buttonRow = new Rect(row.x + Padding, row.y + ((row.height - ButtonHeight) / 2f), row.width - (2 * Padding), ButtonHeight);
        var layout = ButtonRow.Layout(buttonRow, buttons, minWidth: ButtonMinWidth, padding: ButtonPadding);
        var buttonsLeft = layout.Buttons.Count > 0 ? layout.Buttons[0].x : row.xMax - Padding;
        var label = selected ? $"{name}: {text} {"RWAI_AccountInUse".Translate()}" : $"{name}: {text}";
        var textRect = new Rect(row.x + Padding, row.y, Math.Max(0f, buttonsLeft - Padding - (row.x + Padding)), row.height);
        if (!selected) GUI.color = ColoredText.SubtleGrayColor;
        Widgets.Label(textRect, label);
        GUI.color = Color.white;
        Text.Anchor = anchor;
        _ = ButtonRow.Draw(buttonRow, buttons, minWidth: ButtonMinWidth, padding: ButtonPadding);
        Text.Font = font;
    }

    private void ShowCheckError()
    {
        var status = setup.Live;
        var details = setup.Error.Length > 0 ? setup.Error : status?.LimitDetail.Length > 0 ? status.LimitDetail : status?.LastError ?? "";
        ErrorNotice.Show("RWAI_CheckFailedTitle".Translate(), "RWAI_CheckFailedReason".Translate(), details);
    }
}
