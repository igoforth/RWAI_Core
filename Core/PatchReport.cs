namespace AICore;

// One patch class that could not be applied: the class, the game method it targets, the keyed label of the feature it
// belongs to, and the exception's message.
public sealed record PatchFailure(string PatchClass, string Target, string FeatureKey, string Error);

// What a mod's patching left out, one entry per patch class that failed (ModPatches.Apply). A failed class costs its
// feature, never the mod: the rest is applied and the mod carries on. Features names the failed features' keys once
// each in the order they failed, which the mod's settings card words as an attention line.
public sealed class PatchReport
{
    private readonly List<PatchFailure> failures = [];

    public static PatchReport Empty { get; } = new();

    public IReadOnlyList<PatchFailure> Failures => failures;

    public int Applied { get; private set; }

    public bool Failed => failures.Count > 0;

    public IReadOnlyList<string> Features => [.. failures.Select(f => f.FeatureKey).Distinct(StringComparer.Ordinal)];

    public bool FeatureFailed(string featureKey) => failures.Exists(f => string.Equals(f.FeatureKey, featureKey, StringComparison.Ordinal));

    public void Add(PatchFailure failure)
    {
        ArgumentNullException.ThrowIfNull(failure);
        failures.Add(failure);
    }

    public void Succeeded() => Applied++;

    // The failed features' labels as one list, each translated by label; null when nothing failed.
    public string? FeatureList(Func<string, string> label, string separator = ", ")
    {
        ArgumentNullException.ThrowIfNull(label);
        return Failed ? string.Join(separator, Features.Select(label)) : null;
    }
}
