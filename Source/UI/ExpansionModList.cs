using RimWorld;
using UnityEngine;
using Verse;

namespace AICore;

// The scrollable column of RimWorldAI mod cards on the settings page; clicking one opens its settings.
public sealed class ExpansionModList
{
    private const float CardSize = 90f;
    private const float CardGap = 10f;
    private const float ScrollbarWidth = 16f;

    private readonly IReadOnlyList<Mod> mods;
    // A null entry means the preview was looked for and is not usable; the lookup is not repeated.
    private readonly Dictionary<string, Texture2D?> previews = new(StringComparer.Ordinal);
    private Vector2 scrollPosition = Vector2.zero;

    public ExpansionModList(IEnumerable<string> modNames)
    {
        ArgumentNullException.ThrowIfNull(modNames);
        mods =
        [
            .. LoadedModManager.ModHandles.Where(mod =>
                mod.Content?.ModMetaData is { Active: true } meta && modNames.Contains(meta.Name, StringComparer.Ordinal)),
        ];
    }

    public void Draw(Rect rect)
    {
        if (mods.Count == 0)
        {
            Widgets.Label(rect, "No expansion mods detected.");
            return;
        }

        Widgets.DrawBoxSolid(rect, new Color(0.05f, 0.05f, 0.05f, 0.75f));
        Rect view = new(0f, 0f, rect.width - ScrollbarWidth, mods.Count * (CardSize + CardGap));
        Widgets.BeginScrollView(rect, ref scrollPosition, view, true);

        var y = 0f;
        foreach (var mod in mods)
        {
            Rect card = new(0f, y, view.width, CardSize);
            var name = mod.Content.ModMetaData.Name;
            var preview = Preview(mod, card);
            if (preview != null && Widgets.ButtonImage(card, preview, tooltip: name))
            {
                LogTool.Debug($"Opening settings for mod: {name}");
                Find.WindowStack.Add(new Dialog_ModSettings(mod));
            }
            y += CardSize + CardGap;
        }

        Widgets.EndScrollView();
    }

    private Texture2D? Preview(Mod mod, Rect card)
    {
        var name = mod.Content.ModMetaData.Name;
        if (previews.TryGetValue(name, out var cached)) return cached;

        var preview = LoadPreview(mod, card.width, card.height);
        previews[name] = preview;
        return preview;
    }

    // About/PreviewBanner.jpg, downsampled to the card width and cropped to the card from its left edge.
    private static Texture2D? LoadPreview(Mod mod, float width, float height)
    {
        var name = mod.Content.ModMetaData.Name;
        var path = Path.Combine(Directory.GetParent(mod.Content.ModMetaData.PreviewImagePath)!.FullName, "PreviewBanner.jpg");
        if (!File.Exists(path))
        {
            LogTool.Debug($"No preview banner for mod: {name}");
            return null;
        }

        using Texture2D full = new(0, 0);
        _ = full.LoadImage(File.ReadAllBytes(path));
        if (!full.isReadable)
        {
            LogTool.Debug($"Preview banner is not readable for mod: {name}");
            return null;
        }

        var divisor = full.width / width;
        if (divisor < 1)
        {
            LogTool.Debug($"Preview banner is narrower than the card for mod: {name}");
            return null;
        }

        using var downsampled = LanczosResize.DownsampleImage(full, divisor);
        if (downsampled == null)
        {
            LogTool.Debug($"Downsampling the preview banner failed for mod: {name}");
            return null;
        }

        var cropX = Mathf.FloorToInt(Mathf.Min(downsampled.width, width));
        var cropY = Mathf.FloorToInt(Mathf.Min(downsampled.height, height));
        return LanczosResize.CropImage(downsampled, cropX, cropY, "left", offset: 0);
    }
}
