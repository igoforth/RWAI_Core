using UnityEngine;
using Verse;

namespace AICore;

// Where the chip and its parts go, with no drawing.
public static class StatusChipLayout
{
    public const float Height = 30f;
    public const float IconSize = 11f;
    public const float IconPadding = 10f;
    public const float MainMenuMargin = 10f;
    public const float PlayScreenMargin = 2f;

    // As wide as the icon, the text and the padding around them, so a short status makes a short chip.
    public static Vector2 Size(float textWidth) => new(Mathf.Ceil(textWidth) + IconSize + (3 * IconPadding), Height);

    public static Rect IconRect(Rect chip) =>
        new(chip.x + IconPadding, chip.y + ((chip.height - IconSize) / 2), IconSize, IconSize);

    public static Rect TextRect(Rect chip)
    {
        var icon = IconRect(chip);
        // One pixel down reads as centred next to the icon.
        return new(icon.xMax + IconPadding, chip.y + 1, chip.width - icon.width - (3 * IconPadding), chip.height);
    }

    // Bottom-right corner of the screen.
    public static Rect MainMenuRect(Vector2 screen, Vector2 size) =>
        new(screen.x - size.x - MainMenuMargin, screen.y - size.y - MainMenuMargin, size.x, size.y);

    // Right edge of the play screen, at the top the controls column hands us.
    public static Rect PlayScreenRect(float screenWidth, float top, Vector2 size) =>
        new(screenWidth - size.x - PlayScreenMargin, top, size.x, size.y);

    // The play screen's controls column is ColumnWidth wide plus the weather row's overhang, from the right edge, and
    // starts BottomBar above the bottom; the chip's fallback place, for when it cannot go into the column, is left of
    // the column at its foot.
    public const float ColumnWidth = 230f;
    public const float BottomBar = 35f;

    public static Rect FallbackRect(Vector2 screen, Vector2 size) =>
        new(screen.x - ColumnWidth - size.x - PlayScreenMargin, screen.y - BottomBar - size.y, size.x, size.y);
}

// The small AI status badge drawn on the main menu and in the play-screen controls column.
[StaticConstructorOnStartup]
public static class StatusChip
{
    // Indexed by ServerStatus.
    private static readonly string[] iconPaths = ["ButtonOnline", "ButtonBusy", "ButtonError", "ButtonOffline"];
    private static readonly Texture2D?[] icons = new Texture2D?[iconPaths.Length];

    // A language change reloads every mod's content and destroys the textures loaded before it, so a cached icon the
    // engine has destroyed (Unity's == null) is looked up again.
    public static Texture2D? Icon(ServerStatus status)
    {
        var index = (int)status;
        if (icons[index] == null) icons[index] = ContentFinder<Texture2D>.Get(iconPaths[index], reportFailure: false);
        return icons[index];
    }

    private static ServerStatusSnapshot Current =>
        AICoreMod.Runtime?.Snapshot ?? ServerStatusSnapshot.From(RuntimeState.Disabled, 0, status => ("RWAI_" + status).Translate());

    // Widths in the chip's font: the last text measured, and the widest of the resting status words in the language
    // and for the provider they were measured in. The chip keeps that widest width so it does not change size as the
    // state changes, and grows past it only for a longer text (a download, a sign-in, Claude Code's install).
    private static string? measuredText;
    private static float measuredWidth;
    private static LoadedLanguage? steadyLanguage;
    private static ModelProvider steadyProvider;
    private static float steadyWidth;

    private static Vector2 Size(ServerStatusSnapshot status)
    {
        var font = Text.Font;
        Text.Font = GameFont.Small;
        var text = status.Text;
        if (!string.Equals(text, measuredText, StringComparison.Ordinal))
        {
            measuredWidth = Text.CalcSize(text).x;
            measuredText = text;
        }
        var language = LanguageDatabase.activeLanguage;
        var provider = AICoreMod.Settings?.Provider ?? ModelProvider.Local;
        if (!ReferenceEquals(language, steadyLanguage) || provider != steadyProvider)
        {
            steadyWidth = 0f;
            foreach (var resting in Enum.GetValues<ServerStatus>())
                steadyWidth = Mathf.Max(steadyWidth, Text.CalcSize(RuntimeActions.StatusKey(resting, provider).Translate()).x);
            steadyLanguage = language;
            steadyProvider = provider;
        }
        Text.Font = font;
        return StatusChipLayout.Size(Mathf.Max(measuredWidth, steadyWidth));
    }

    public static void DrawMainMenu()
    {
        var status = Current;
        var size = Size(status);
        Draw(StatusChipLayout.MainMenuRect(new Vector2(UI.screenWidth, UI.screenHeight), size), status, backgroundAlpha: 0.8f);
    }

    // The controls column grows upward; y is its running top edge and moves up by the chip's height.
    public static void DrawPlayScreen(ref float y)
    {
        var status = Current;
        var size = Size(status);
        y -= size.y;
        Draw(StatusChipLayout.PlayScreenRect(UI.screenWidth, y, size), status, backgroundAlpha: 0.4f);
    }

    // Beside the controls column, for a game whose column the transpiler could not reach.
    public static void DrawFallback()
    {
        var status = Current;
        var size = Size(status);
        Draw(StatusChipLayout.FallbackRect(new Vector2(UI.screenWidth, UI.screenHeight), size), status, backgroundAlpha: 0.4f);
    }

    private static void Draw(Rect rect, ServerStatusSnapshot status, float backgroundAlpha)
    {
        Widgets.DrawBoxSolid(rect, new Color(0f, 0f, 0f, backgroundAlpha));

        var anchor = Text.Anchor;
        var font = Text.Font;
        Text.Font = GameFont.Small;
        Text.Anchor = TextAnchor.MiddleCenter;

        if (Icon(status.Status) is { } icon)
            GUI.DrawTexture(StatusChipLayout.IconRect(rect), icon);

        Widgets.Label(StatusChipLayout.TextRect(rect), status.Text);

        Text.Anchor = anchor;
        Text.Font = font;
    }
}
