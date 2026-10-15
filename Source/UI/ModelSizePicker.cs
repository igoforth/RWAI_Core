using RimWorld;
using UnityEngine;
using Verse;

namespace AICore;

// The "AI Size" row: a labelled button that opens a menu of the tiers this machine can run.
public static class ModelSizePicker
{
    public static void Draw(
        Listing_Standard listing,
        IReadOnlyDictionary<ModelSize, (string name, int vramMb)> tiers,
        ModelSize current,
        Action<ModelSize> onPick)
    {
        ArgumentNullException.ThrowIfNull(listing);
        ArgumentNullException.ThrowIfNull(tiers);
        ArgumentNullException.ThrowIfNull(onPick);

        var full = listing.ColumnWidth;
        listing.ColumnWidth = full - SettingsRowLayout.InfoColumn;
        var pressed = listing.ButtonTextLabeledPct("RWAI_ModelSize".Translate(), ModelTiers.NameOf(tiers, current), 0.8f, TextAnchor.MiddleLeft);
        listing.ColumnWidth = full;
        if (!pressed)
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
