using UnityEngine;
using Verse;

namespace AICore;

// The grid of cards under the status bar, and the in-page navigation into a card's page. Banners are loaded
// the first time a card is drawn and kept for the shelf's lifetime.
public sealed class CardShelf
{
    private static readonly Color BannerFallback = new(0.1f, 0.1f, 0.1f, 1f);
    private readonly IReadOnlyList<SettingsCard> cards;
    private readonly Texture2D?[] banners;
    private readonly bool[] bannersLoaded;
    private readonly bool[] statusFailed;
    private SettingsCard? open;
    private Vector2 scrollPosition;

    public CardShelf(IReadOnlyList<SettingsCard> cards)
    {
        ArgumentNullException.ThrowIfNull(cards);
        this.cards = cards;
        banners = new Texture2D?[cards.Count];
        bannersLoaded = new bool[cards.Count];
        statusFailed = new bool[cards.Count];
    }

    public void Draw(Rect content)
    {
        if (open is { Page: { } page }) DrawPage(content, open, page);
        else DrawShelf(content);
    }

    // Opens the first card with a page that the predicate picks, as a click on it would; no such card leaves the shelf as it is.
    public void Open(Func<SettingsCard, bool> which)
    {
        ArgumentNullException.ThrowIfNull(which);
        var card = cards.FirstOrDefault(c => c.Page is not null && which(c));
        if (card is null || ReferenceEquals(open, card)) return;
        Close();
        open = card;
    }

    // The player went back, or the hosting window is closing: the open page persists its settings and the
    // shelf shows again next time.
    public void Close()
    {
        var page = open?.Page;
        open = null;
        if (page == null) return;
        try
        {
            page.Write();
        }
        finally
        {
            page.Closed();
        }
    }

    private void DrawShelf(Rect content)
    {
        var withHint = cards.Count <= 1;
        var layout = ShelfLayout.Compute(content, cards.Count, withHint);

        Widgets.BeginScrollView(content, ref scrollPosition, layout.View);
        for (var i = 0; i < cards.Count; i++) DrawCard(layout.Cards[i], i);
        if (withHint) DrawHint(layout.Hint);
        Widgets.EndScrollView();
    }

    private void DrawCard(Rect rect, int index)
    {
        var card = cards[index];
        var status = StatusLine(index);
        var parts = ShelfLayout.Parts(rect);
        if (card.Page != null) Widgets.DrawOptionBackground(rect, selected: false);
        else Widgets.DrawOptionUnselected(rect);

        if (Banner(index) is { } banner)
            GUI.DrawTextureWithTexCoords(parts.Banner, banner, ShelfLayout.BannerCrop(parts.Banner, banner.width, banner.height));
        else Widgets.DrawBoxSolid(parts.Banner, BannerFallback);

        var anchor = Text.Anchor;
        var font = Text.Font;
        Text.Font = GameFont.Small;
        Text.Anchor = TextAnchor.MiddleLeft;
        Widgets.Label(parts.Name, card.Title);
        GUI.color = ColoredText.SubtleGrayColor;
        Widgets.Label(parts.Status, status);
        GUI.color = Color.white;
        Text.Anchor = anchor;
        Text.Font = font;

        if (card.NeedsAttention?.Invoke() == true && StatusChip.Icon(ServerStatus.Error) is { } dot)
            GUI.DrawTexture(parts.Dot, dot);
        if (card.Tooltip is { } tooltip) TooltipHandler.TipRegion(rect, tooltip);
        if (card.Page != null && Widgets.ButtonInvisible(rect)) open = card;
    }

    private static void DrawHint(Rect rect)
    {
        var anchor = Text.Anchor;
        Text.Anchor = TextAnchor.MiddleLeft;
        GUI.color = ColoredText.SubtleGrayColor;
        Widgets.Label(rect, "RWAI_MoreModsHint".Translate());
        GUI.color = Color.white;
        Text.Anchor = anchor;
    }

    private void DrawPage(Rect content, SettingsCard card, SettingsCardPage page)
    {
        var layout = ShelfLayout.Page(content);
        if (Widgets.ButtonText(layout.Back, "RWAI_Back".Translate()))
        {
            Close();
            return;
        }

        var anchor = Text.Anchor;
        var font = Text.Font;
        Text.Font = GameFont.Medium;
        Text.Anchor = TextAnchor.MiddleLeft;
        Widgets.Label(layout.Title, card.Title);
        Text.Anchor = anchor;
        Text.Font = font;
        Widgets.DrawLineHorizontal(content.x, layout.Page.y - (ShelfLayout.Gap / 2), content.width, ColoredText.SubtleGrayColor);

        page.Draw(layout.Page);
    }

    // A status line that throws is blank from then on, so a broken provider costs one log line per session.
    private string StatusLine(int index)
    {
        if (statusFailed[index]) return "";
        try
        {
            return cards[index].StatusLine();
        }
        catch (Exception ex)
        {
            statusFailed[index] = true;
            LogTool.Error($"The settings status line for {cards[index].Title} failed: {ex}");
            return "";
        }
    }

    // A banner that throws or returns null is remembered as plain, so a broken provider costs one log line.
    private Texture2D? Banner(int index)
    {
        if (bannersLoaded[index]) return banners[index];
        bannersLoaded[index] = true;
        var card = cards[index];
        try
        {
            banners[index] = card.Banner?.Invoke();
        }
        catch (Exception ex)
        {
            LogTool.Error($"Loading the settings banner for {card.Title} failed: {ex}");
        }
        return banners[index];
    }
}
