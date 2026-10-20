using Verse;

namespace AICore;

// Persisted data only. Starting and stopping the runtime is the job of the page or dialog that changes it.
public class AICoreSettings : ModSettings
{
    private bool enabled;
    private bool autoUpdateCheck;
    private ModelSize activeModelSize;
    private bool includeSnapshotInSaves = true;
    private bool recordEvents = true;
    private ModelProvider provider;
    private Dictionary<ModelProvider, string> providerModels = [];
    private int acceptedProviderNotice;
    private bool includePrereleases;
    private bool showBackstories = true;

    public bool Enabled
    {
        get => enabled;
        set => enabled = value;
    }

    public bool AutoUpdateCheck
    {
        get => autoUpdateCheck;
        set => autoUpdateCheck = value;
    }

    // Whether the installer and the update check may take a test version (a GitHub prerelease) of the server.
    public bool IncludePrereleases
    {
        get => includePrereleases;
        set => includePrereleases = value;
    }

    public ModelSize ActiveModelSize
    {
        get => activeModelSize;
        set => activeModelSize = value;
    }

    // Whether a save carries the portable ledger snapshot (state and recent events, bounded) for play on another machine.
    public bool IncludeSnapshotInSaves
    {
        get => includeSnapshotInSaves;
        set => includeSnapshotInSaves = value;
    }

    // Whether the perception hooks write what happens in the colony (letters, deaths, breaks, raids, tales, notable
    // interactions and strong memories) to the ledger, which is what pawn memories are consolidated from.
    public bool RecordEvents
    {
        get => recordEvents;
        set => recordEvents = value;
    }

    // Whether a pawn's Bio tab shows its origin in place of the game's backstory text, where it has one; each pawn can
    // still keep the game's text through its own switch there.
    public bool ShowBackstories
    {
        get => showBackstories;
        set => showBackstories = value;
    }

    // Who answers the jobs; a hosted provider is billed to a plan the player already has. A change applies through
    // RuntimeCommands.ChangeProvider, which restarts the server on it.
    public ModelProvider Provider
    {
        get => provider;
        set => provider = value;
    }

    // The model slug the player picked for a hosted provider; empty leaves the choice to the server. Each provider
    // keeps its own pick, so a switch never sends one provider's model to another.
    public string ModelFor(ModelProvider provider) => providerModels.TryGetValue(provider, out var model) ? model : "";

    public void SetModel(ModelProvider provider, string model)
    {
        ArgumentNullException.ThrowIfNull(model);
        var slug = model.Trim();
        if (provider == ModelProvider.Local || slug.Length == 0) _ = providerModels.Remove(provider);
        else providerModels[provider] = slug;
    }

    // The version of the provider notice the player accepted; a newer notice shows again before a hosted provider is used.
    public int AcceptedProviderNotice
    {
        get => acceptedProviderNotice;
        set => acceptedProviderNotice = value;
    }

    public ProviderChoice ProviderChoice => new(provider, ModelFor(provider) is { Length: > 0 } model ? model : null);

    // The welcome dialog's answer; the provider runs on its own pick, as after ChangeProvider.
    public void ApplyFirstRun(FirstRunResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        enabled = result.Enabled;
        autoUpdateCheck = result.AutoUpdate;
        activeModelSize = result.ModelSize;
        provider = result.Provider;
        Write();
    }

    public override void ExposeData()
    {
        base.ExposeData();

        Scribe_Values.Look(ref enabled, "enabled", false);
        Scribe_Values.Look(ref autoUpdateCheck, "autoUpdateCheck", false);
        Scribe_Values.Look(ref activeModelSize, "activeModelSize", ModelSize.MINI);
        Scribe_Values.Look(ref includeSnapshotInSaves, "includeSnapshotInSaves", true);
        Scribe_Values.Look(ref recordEvents, "recordEvents", true);
        Scribe_Values.Look(ref provider, "provider", ModelProvider.Local);
        Scribe_Collections.Look(ref providerModels, "providerModels", LookMode.Value, LookMode.Value);
        Scribe_Values.Look(ref acceptedProviderNotice, "acceptedProviderNotice", 0);
        Scribe_Values.Look(ref includePrereleases, "includePrereleases", false);
        Scribe_Values.Look(ref showBackstories, "showBackstories", true);
        providerModels ??= [];
    }

    public static readonly IReadOnlyList<ModelSize> ModelSizeOrder =
    [
        ModelSize.LARGE,
        ModelSize.MEDIUM,
        ModelSize.SMALL,
        ModelSize.MINI,
        ModelSize.CUSTOM,
    ];
}
