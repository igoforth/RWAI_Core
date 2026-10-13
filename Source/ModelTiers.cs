namespace AICore;

// Which model tiers the player may pick, from the GPU memory found at startup. Chinese UI languages are
// served from ModelScope, which only mirrors the mini model.
public static class ModelTiers
{
    public static IReadOnlyDictionary<AICoreSettings.ModelSize, (string name, int vramMb)> Available(int vramMb, bool useChineseDomains)
    {
        Dictionary<AICoreSettings.ModelSize, (string name, int vramMb)> tiers = new()
        {
            [AICoreSettings.ModelSize.CUSTOM] = ("Custom", 0),
            [AICoreSettings.ModelSize.MINI] = ("Mini", 2000),
        };
        if (!useChineseDomains)
        {
            if (vramMb > 4000) tiers[AICoreSettings.ModelSize.SMALL] = ("Small", 4000);
            if (vramMb > 8000) tiers[AICoreSettings.ModelSize.MEDIUM] = ("Medium", 8000);
        }
        return tiers;
    }

    public static IReadOnlyDictionary<AICoreSettings.ModelSize, (string name, int vramMb)> AvailableNow() =>
        Available(BootstrapTool.VRAM, RuntimeCatalog.UsesChineseDomains(UpdateLanguage.activeLanguage));

    public static string NameOf(IReadOnlyDictionary<AICoreSettings.ModelSize, (string name, int vramMb)> tiers, AICoreSettings.ModelSize size)
    {
        ArgumentNullException.ThrowIfNull(tiers);
        return tiers.TryGetValue(size, out var tier) ? tier.name : size.ToString();
    }
}
