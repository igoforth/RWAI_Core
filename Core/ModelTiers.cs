namespace AICore;

// The model tier the runtime installs and the server loads; CUSTOM is whatever .gguf the player drops into models/.
public enum ModelSize
{
    MINI,
    SMALL,
    MEDIUM,
    LARGE,
    CUSTOM,
}

// Which model tiers the player may pick, from the GPU memory found at startup. Every tier is mirrored on
// ModelScope, so the UI language never limits the choice.
public static class ModelTiers
{
    public static IReadOnlyDictionary<ModelSize, (string name, int vramMb)> Available(int vramMb)
    {
        Dictionary<ModelSize, (string name, int vramMb)> tiers = new()
        {
            [ModelSize.CUSTOM] = ("Custom", 0),
            [ModelSize.MINI] = ("Mini", 2000),
        };
        if (vramMb > 4000) tiers[ModelSize.SMALL] = ("Small", 4000);
        if (vramMb > 8000) tiers[ModelSize.MEDIUM] = ("Medium", 8000);
        if (vramMb > 20000) tiers[ModelSize.LARGE] = ("Large", 20000);
        return tiers;
    }

    public static string NameOf(IReadOnlyDictionary<ModelSize, (string name, int vramMb)> tiers, ModelSize size)
    {
        ArgumentNullException.ThrowIfNull(tiers);
        return tiers.TryGetValue(size, out var tier) ? tier.name : size.ToString();
    }
}
