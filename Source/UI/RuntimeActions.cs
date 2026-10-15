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
// greyed while a stop is in flight, and the rest behind the overflow menu.
public sealed record RuntimeActions(RuntimeAction? Primary, bool PrimaryActive, RuntimeAction? Secondary, IReadOnlyList<RuntimeAction> Overflow)
{
    public int ButtonCount => (Primary is null ? 0 : 1) + (Secondary is null ? 0 : 1);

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
    public static string Label(RuntimeAction action) => action switch
    {
        RuntimeAction.Install => "RWAI_Install".Translate(),
        RuntimeAction.Start => "RWAI_Start".Translate(),
        RuntimeAction.Stop => "RWAI_Stop".Translate(),
        RuntimeAction.Restart => "RWAI_Restart".Translate(),
        RuntimeAction.Update => "RWAI_Update".Translate(),
        RuntimeAction.Reset => "RWAI_ResetButton".Translate(),
        RuntimeAction.OpenLogFolder => "RWAI_OpenLogFolder".Translate(),
        _ => throw new ArgumentOutOfRangeException(nameof(action), action, null),
    };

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

    // A new provider or model takes effect the same way; the server is launched for it, so a running one restarts.
    public void ChangeProvider(ModelProvider provider, string model)
    {
        var changed = settings.Provider != provider || !string.Equals(settings.ProviderModel, model, StringComparison.Ordinal);
        settings.Provider = provider;
        settings.ProviderModel = model;
        settings.Write();
        runtime.ForgetInstalled();
        if (!changed) return;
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
