using RimWorld;
using UnityEngine;
using Verse;

namespace AICore;

// The "AI Size" row: a labelled button that opens a menu of the tiers this machine can run.
public static class ModelSizePicker
{
    public static void Draw(
        Listing_Standard listing,
        IReadOnlyDictionary<AICoreSettings.ModelSize, (string name, int vramMb)> tiers,
        AICoreSettings.ModelSize current,
        Action<AICoreSettings.ModelSize> onPick)
    {
        ArgumentNullException.ThrowIfNull(listing);
        ArgumentNullException.ThrowIfNull(tiers);
        ArgumentNullException.ThrowIfNull(onPick);

        if (!listing.ButtonTextLabeledPct("RWAI_ModelSize".Translate(), ModelTiers.NameOf(tiers, current), 0.8f, TextAnchor.MiddleLeft))
            return;

        List<FloatMenuOption> options = [];
        foreach (var size in AICoreSettings.ModelSizeOrder)
        {
            if (!tiers.TryGetValue(size, out var tier)) continue;
            options.Add(new FloatMenuOption(("RWAI_Model" + tier.name).Translate(), () => onPick(size)));
        }
        Find.WindowStack.Add(new FloatMenu(options));
    }
}
