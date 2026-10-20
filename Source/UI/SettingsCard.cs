using UnityEngine;
using Verse;

namespace AICore;

// What a RimWorldAI mod shows on the settings shelf and what opens when its card is picked. A Mod that
// implements this is found by scanning LoadedModManager.ModHandles when the page is first drawn, so there
// is nothing to register and no load-order requirement.
public interface ISettingsCardProvider
{
    SettingsCard SettingsCard { get; }
}

// One card. Title is already translated. Banner is called once and cached by the shelf (SettingsCardBanner.Load
// reads a mod's About/PreviewBanner.jpg); null, or a null result, draws a plain card. StatusLine is called every
// frame while the shelf is visible, so keep it cheap. A card without a Page is informational: no click, no hover
// highlight. Cards sort by Order, then by Title (ordinal); the Runtime card is 0. NeedsAttention puts a dot on
// the card. Tooltip is shown while the card is hovered.
public sealed record SettingsCard(
    string Title,
    Func<Texture2D?>? Banner,
    Func<string> StatusLine,
    SettingsCardPage? Page,
    int Order = SettingsCards.DefaultOrder,
    Func<bool>? NeedsAttention = null,
    string? Tooltip = null);

// The page a card opens inside the shelf's rect. Draw owns its own listing and scroll state; the host draws
// the back row and the title above it. Write runs when the hosting window closes and when the player goes
// back, Closed right after Write in both cases.
public abstract class SettingsCardPage
{
    public abstract void Draw(Rect inRect);

    public virtual void Write()
    {
    }

    public virtual void Closed()
    {
    }
}

public static class SettingsCards
{
    public const int RuntimeOrder = 0;
    public const int DefaultOrder = 100;

    // Each provider's card, read once, in shelf order. A provider that throws or returns nothing is left out
    // with a log line, so one broken mod cannot take the page down.
    public static IReadOnlyList<SettingsCard> Collect(IEnumerable<ISettingsCardProvider> providers)
    {
        ArgumentNullException.ThrowIfNull(providers);
        List<SettingsCard> cards = [];
        foreach (var provider in providers)
        {
            try
            {
                if (provider.SettingsCard is { } card) cards.Add(card);
            }
            catch (Exception ex)
            {
                LogTool.Error($"The settings card from {provider.GetType().FullName} failed: {ex}");
            }
        }
        return [.. cards.OrderBy(card => card.Order).ThenBy(card => card.Title, StringComparer.Ordinal)];
    }
}

// A mod's About/PreviewBanner.jpg, downsampled once to a width the shelf never exceeds, or About/Preview.png
// when the mod ships no banner. Either is cropped to the card from its left edge (ShelfLayout.BannerCrop), so
// any aspect ratio works.
public static class SettingsCardBanner
{
    public const int TextureWidth = 1024;

    public static Texture2D? Load(ModContentPack content)
    {
        ArgumentNullException.ThrowIfNull(content);
        var path = Path.Combine(content.RootDir, "About", "PreviewBanner.jpg");
        if (!File.Exists(path)) return content.ModMetaData.PreviewImage;

        using Texture2D full = new(1, 1);
        if (!full.LoadImage(File.ReadAllBytes(path)))
        {
            LogTool.Warning($"Could not read the banner for {content.Name} at {path}");
            return content.ModMetaData.PreviewImage;
        }
        return LanczosResize.DownsampleImage(full, Math.Max(1.0, (double)full.width / TextureWidth)) ?? content.ModMetaData.PreviewImage;
    }
}
