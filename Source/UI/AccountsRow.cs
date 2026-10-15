using UnityEngine;
using Verse;

namespace AICore;

// The accounts strip under the status bar: one row per hosted provider the build offers, each with its state in
// plain words and the one action that follows, visible whichever provider answers the jobs and in every runtime
// state. Signing in or setting up from here selects that provider, starts the server when it is not running, and
// shows the notice first when the player has not read this version of it.
public sealed class AccountsRow(AICoreSettings settings, RuntimeSupervisor runtime, RuntimeCommands commands, ChatGptAccount account, CustomServerSetup setup)
{
    private const float ButtonWidth = 110f;
    private const float ButtonHeight = 22f;
    private const float Padding = 10f;
    private static readonly Color Background = new(0f, 0f, 0f, 0.25f);

    public static int Rows => ModelProviders.Offered.Count(provider => provider != ModelProvider.Local);

    public void Draw(Rect rect)
    {
        Widgets.DrawBoxSolid(rect, Background);
        account.Pump(runtime.State);
        var row = new Rect(rect.x, rect.y, rect.width, ShelfLayout.AccountRowHeight);
        foreach (var provider in ModelProviders.Offered)
        {
            if (provider == ModelProvider.Local) continue;
            if (provider == ModelProvider.ChatGpt) DrawChatGpt(row);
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
        commands.ChangeProvider(ModelProvider.ChatGpt, settings.ProviderModel);
        if (runtime.State is RuntimeState.Disabled or RuntimeState.Faulted) commands.Run(RuntimeAction.Start);
        account.RequestSignIn();
    }

    private void DrawChatGpt(Rect row)
    {
        var selected = settings.Provider == ModelProvider.ChatGpt;
        var status = selected ? account.Status : null;
        string text;
        string? button = null;
        Action? action = null;
        if (account.Pending)
        {
            text = "RWAI_AccountStarting".Translate();
            button = "RWAI_Cancel".Translate();
            action = account.CancelSignIn;
        }
        else if (account.Current == ChatGptAccount.Phase.WaitingForBrowser)
        {
            text = "RWAI_ProviderWaitingForBrowser".Translate();
            button = "RWAI_Cancel".Translate();
            action = account.CancelSignIn;
        }
        else if (account.Current == ChatGptAccount.Phase.Failed && account.Error.Length > 0)
        {
            text = "RWAI_ProviderFailed".Translate(account.Error);
            button = "RWAI_AccountSignIn".Translate();
            action = () => SignInToChatGpt(settings, commands, runtime, account);
        }
        else if (status is { NeedsLogin: false, Account.Length: > 0 })
        {
            text = string.Equals(status.Limit, "ok", StringComparison.Ordinal)
                ? "RWAI_ProviderSignedIn".Translate(status.Account)
                : "RWAI_ProviderLimited".Translate() + ", " + status.Account;
            button = "RWAI_ProviderSignOut".Translate();
            action = account.SignOut;
        }
        else
        {
            text = "RWAI_AccountNotSignedIn".Translate();
            button = "RWAI_AccountSignIn".Translate();
            action = () => SignInToChatGpt(settings, commands, runtime, account);
        }
        DrawRow(row, "ChatGPT", text, selected, button, action);
    }

    private void DrawCustom(Rect row)
    {
        var selected = settings.Provider == ModelProvider.CustomServer;
        var status = selected ? setup.Status : null;
        string text;
        string? button;
        Action? action;
        if (!selected || runtime.State is RuntimeState.Disabled or RuntimeState.Faulted)
        {
            text = "RWAI_AccountNotSetUp".Translate();
            button = "RWAI_AccountSetUp".Translate();
            action = SetUpCustom;
        }
        else if (status is { Account.Length: 0 })
        {
            setup.LoadOnce();
            text = "RWAI_AccountEnterAddress".Translate();
            button = null;
            action = null;
        }
        else if (status is { Ready: true })
        {
            text = "RWAI_AccountServer".Translate(status.Account, status.Model);
            button = "RWAI_CustomCheck".Translate();
            action = setup.Check;
        }
        else if (status is not null)
        {
            text = status.Account.Length > 0 ? "RWAI_AccountCouldNotReach".Translate(status.Account) : "RWAI_AccountStarting".Translate();
            button = "RWAI_CustomCheck".Translate();
            action = setup.Check;
        }
        else
        {
            text = "RWAI_AccountStarting".Translate();
            button = null;
            action = null;
        }
        DrawRow(row, "RWAI_ProviderCustom".Translate(), text, selected, button, action);
    }

    private void SetUpCustom()
    {
        void Begin()
        {
            commands.ChangeProvider(ModelProvider.CustomServer, settings.ProviderModel);
            if (runtime.State is RuntimeState.Disabled or RuntimeState.Faulted) commands.Run(RuntimeAction.Start);
        }
        if (ProviderNotice.Needed(settings))
        {
            ProviderNotice.Show(ModelProvider.CustomServer, settings, Begin);
            return;
        }
        Begin();
    }

    private static void DrawRow(Rect row, string name, string text, bool selected, string? button, Action? action)
    {
        var anchor = Text.Anchor;
        var font = Text.Font;
        Text.Font = GameFont.Small;
        Text.Anchor = TextAnchor.MiddleLeft;
        var label = selected ? $"{name}: {text} {"RWAI_AccountInUse".Translate()}" : $"{name}: {text}";
        var textRect = new Rect(row.x + Padding, row.y, row.width - (2 * Padding) - ButtonWidth - Padding, row.height);
        if (!selected) GUI.color = ColoredText.SubtleGrayColor;
        Widgets.Label(textRect, label);
        GUI.color = Color.white;
        Text.Anchor = anchor;
        Text.Font = font;
        if (button is null || action is null) return;
        var buttonRect = new Rect(row.xMax - Padding - ButtonWidth, row.y + ((row.height - ButtonHeight) / 2f), ButtonWidth, ButtonHeight);
        if (Widgets.ButtonText(buttonRect, button)) action();
    }
}
