using UnityEngine;
using Verse;

namespace AICore;

public enum RuntimeAction
{
    Install,
    Start,
    Stop,
    Restart,
    Update,
    Reset,
    OpenLogFolder,
}

// Which actions the status bar offers for a runtime state: at most two buttons, the first of them
// greyed while a stop is in flight, and the rest behind the overflow menu; and the words for them, which
// follow the provider: stopping the server on a hosted provider pauses the sending of requests, so the
// button reads Pause, with a tooltip, and the resting state reads Paused.
public sealed record RuntimeActions(RuntimeAction? Primary, bool PrimaryActive, RuntimeAction? Secondary, IReadOnlyList<RuntimeAction> Overflow)
{
    public int ButtonCount => (Primary is null ? 0 : 1) + (Secondary is null ? 0 : 1);

    // The translation key for an action's label.
    public static string LabelKey(RuntimeAction action, ModelProvider provider) => action switch
    {
        RuntimeAction.Install => "RWAI_Install",
        RuntimeAction.Start => "RWAI_Start",
        RuntimeAction.Stop => provider == ModelProvider.Local ? "RWAI_Stop" : "RWAI_Pause",
        RuntimeAction.Restart => "RWAI_Restart",
        RuntimeAction.Update => "RWAI_Update",
        RuntimeAction.Reset => "RWAI_ResetButton",
        RuntimeAction.OpenLogFolder => "RWAI_OpenLogFolder",
        _ => throw new ArgumentOutOfRangeException(nameof(action), action, null),
    };

    // The translation key for an action's tooltip (its {0} is the provider's name), or null when it needs none.
    public static string? TooltipKey(RuntimeAction action, ModelProvider provider) =>
        action == RuntimeAction.Stop && provider != ModelProvider.Local ? "RWAI_PauseTip" : null;

    // The translation key for the chip's and the status bar's text in a state.
    public static string StatusKey(ServerStatus status, ModelProvider provider) =>
        status == ServerStatus.Offline && provider != ModelProvider.Local ? "RWAI_Paused" : "RWAI_" + status;

    public static RuntimeActions For(RuntimeState state, bool installed) => state switch
    {
        RuntimeState.Disabled when installed => new(RuntimeAction.Start, true, null, [RuntimeAction.Update, RuntimeAction.Reset]),
        RuntimeState.Disabled => new(RuntimeAction.Install, true, null, []),
        RuntimeState.CheckingUpdate or RuntimeState.Installing or RuntimeState.Starting => new(RuntimeAction.Stop, true, null, []),
        RuntimeState.Online => new(RuntimeAction.Stop, true, RuntimeAction.Restart, [RuntimeAction.Update]),
        RuntimeState.Stopping => new(RuntimeAction.Stop, false, null, []),
        RuntimeState.Faulted => new(RuntimeAction.Restart, true, RuntimeAction.Stop, [RuntimeAction.Reset, RuntimeAction.OpenLogFolder]),
        _ => throw new ArgumentOutOfRangeException(nameof(state), state, null),
    };
}

// What each action does to the settings and the supervisor. The status bar and the Runtime card share one
// instance, so a button and its menu entry behave the same wherever they are pressed.
public sealed class RuntimeCommands(AICoreSettings settings, RuntimeSupervisor runtime, RuntimeLayout layout)
{
    public string Label(RuntimeAction action) => RuntimeActions.LabelKey(action, settings.Provider).Translate();

    public string? Tooltip(RuntimeAction action) =>
        RuntimeActions.TooltipKey(action, settings.Provider) is { } key ? key.Translate(ProviderNotice.ProviderNameInSentence(settings.Provider)) : null;

    public void Run(RuntimeAction action)
    {
        switch (action)
        {
            case RuntimeAction.Install:
            case RuntimeAction.Start:
                Start();
                break;
            case RuntimeAction.Stop:
                Stop();
                break;
            case RuntimeAction.Restart:
                runtime.Disable();
                Start();
                break;
            case RuntimeAction.Update:
                Update();
                break;
            case RuntimeAction.Reset:
                ConfirmReset();
                break;
            case RuntimeAction.OpenLogFolder:
                Application.OpenURL(new Uri(layout.Root).AbsoluteUri);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(action), action, null);
        }
    }

    // A new tier takes effect at once: a running runtime comes down and back up on it, installing first if needed.
    public void ChangeTier(ModelSize size)
    {
        settings.ActiveModelSize = size;
        settings.Write();
        if (settings.Enabled && runtime.State is not (RuntimeState.Disabled or RuntimeState.Faulted))
            runtime.Enable(size, checkForUpdates: false);
    }

    // A new provider or model takes effect the same way; the server is launched for it, so a running one restarts,
    // and one at rest publishes its state again so its text follows the provider (Paused or Offline). A model given
    // becomes the provider's pick (empty: the provider's default); without one the provider runs on its own pick.
    public void ChangeProvider(ModelProvider provider, string? model = null)
    {
        var before = settings.ProviderChoice;
        settings.Provider = provider;
        if (model is not null) settings.SetModel(provider, model);
        var changed = settings.ProviderChoice != before;
        settings.Write();
        runtime.ForgetInstalled();
        if (!changed) return;
        runtime.RefreshSnapshot();
        if (settings.Enabled && runtime.State is not (RuntimeState.Disabled or RuntimeState.Faulted))
        {
            runtime.Disable();
            runtime.Enable(settings.ActiveModelSize, checkForUpdates: false);
        }
    }

    // Start never runs the update check; Update does. With the install incomplete the run installs first.
    private void Start()
    {
        Enable();
        runtime.Enable(settings.ActiveModelSize, checkForUpdates: false);
    }

    private void Stop()
    {
        settings.Enabled = false;
        settings.Write();
        runtime.Disable();
    }

    // Stops the server so the check can replace its files, then comes back up on whatever is current.
    private void Update()
    {
        Enable();
        runtime.Disable();
        runtime.Enable(settings.ActiveModelSize, checkForUpdates: true);
    }

    private void ConfirmReset()
    {
        Confirmation.Show(
            "RWAI_ResetTitle".Translate(),
            "RWAI_Reset".Translate(),
            "RWAI_ResetConfirm".Translate(),
            () =>
            {
                Enable();
                runtime.Reinstall(settings.ActiveModelSize);
            },
            destructive: true);
    }

    private void Enable()
    {
        settings.Enabled = true;
        settings.Write();
    }
}
