using UnityEngine;
using Verse;

namespace AICore;

// The accounts strip under the status bar: one row per hosted provider the build offers, each with its state in
// plain words and the one action that follows, visible whichever provider answers the jobs and in every runtime
// state. Signing in or setting up from here selects that provider, starts the server when it is not running, and
// shows the notice first when the player has not read this version of it.
public sealed class AccountsRow(AICoreSettings settings, RuntimeSupervisor runtime, RuntimeCommands commands, ChatGptAccount account, CustomServerSetup setup)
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
        else if (account.Current is ChatGptAccount.Phase.WaitingForBrowser or ChatGptAccount.Phase.Finishing)
        {
            text = (account.Current == ChatGptAccount.Phase.Finishing ? "RWAI_AccountFinishing" : "RWAI_ProviderWaitingForBrowser").Translate();
            button = "RWAI_Cancel".Translate();
            action = account.CancelSignIn;
        }
        else if (account.Current == ChatGptAccount.Phase.Failed && account.Error.Length > 0)
        {
            text = (account.PlanNeeded ? "RWAI_AccountPlanNeeded" : "RWAI_AccountSignInFailed").Translate();
            button = account.PlanNeeded ? "RWAI_SeePlans".Translate() : "RWAI_AccountSignIn".Translate();
            action = account.PlanNeeded ? () => Application.OpenURL(ChatGptAccount.PlansPage) : () => SignInToChatGpt(settings, commands, runtime, account);
            DrawRow(row, "ChatGPT", text, selected, button, action, ("RWAI_ShowDetails".Translate(), () => ChatGptAccount.ShowError(account)));
            return;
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
            if (status.Account.Length > 0 && (status.LimitDetail.Length > 0 || status.LastError.Length > 0))
            {
                DrawRow(row, "RWAI_ProviderCustom".Translate(), text, selected, button, action, ("RWAI_ShowDetails".Translate(), ShowCheckError));
                return;
            }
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

    // The provider's name and state on the left, its buttons (sized to their labels) packed on the right.
    private static void DrawRow(Rect row, string name, string text, bool selected, string? button, Action? action, (string Label, Action Action)? details = null)
    {
        var anchor = Text.Anchor;
        var font = Text.Font;
        Text.Font = GameFont.Small;
        Text.Anchor = TextAnchor.MiddleLeft;
        List<ButtonSpec> buttons = [];
        if (details is { } d) buttons.Add(new ButtonSpec(d.Label, d.Action));
        if (button is not null && action is not null) buttons.Add(new ButtonSpec(button, action));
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
        var status = setup.Status;
        var details = setup.Error.Length > 0 ? setup.Error : status?.LimitDetail.Length > 0 ? status.LimitDetail : status?.LastError ?? "";
        ErrorNotice.Show("RWAI_CheckFailedTitle".Translate(), "RWAI_CheckFailedReason".Translate(), details);
    }
}
