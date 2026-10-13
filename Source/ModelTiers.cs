namespace AICore;

// Which model tiers the player may pick, from the GPU memory found at startup. Every tier is mirrored on
// ModelScope, so the UI language never limits the choice.
public static class ModelTiers
{
    public static IReadOnlyDictionary<AICoreSettings.ModelSize, (string name, int vramMb)> Available(int vramMb)
    {
        Dictionary<AICoreSettings.ModelSize, (string name, int vramMb)> tiers = new()
        {
            [AICoreSettings.ModelSize.CUSTOM] = ("Custom", 0),
            [AICoreSettings.ModelSize.MINI] = ("Mini", 2000),
        };
        if (vramMb > 4000) tiers[AICoreSettings.ModelSize.SMALL] = ("Small", 4000);
        if (vramMb > 8000) tiers[AICoreSettings.ModelSize.MEDIUM] = ("Medium", 8000);
        if (vramMb > 20000) tiers[AICoreSettings.ModelSize.LARGE] = ("Large", 20000);
        return tiers;
    }

    public static IReadOnlyDictionary<AICoreSettings.ModelSize, (string name, int vramMb)> AvailableNow() =>
        Available(BootstrapTool.VRAM);

    public static string NameOf(IReadOnlyDictionary<AICoreSettings.ModelSize, (string name, int vramMb)> tiers, AICoreSettings.ModelSize size)
    {
        ArgumentNullException.ThrowIfNull(tiers);
        return tiers.TryGetValue(size, out var tier) ? tier.name : size.ToString();
    }
}
