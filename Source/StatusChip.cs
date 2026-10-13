using UnityEngine;
using Verse;

namespace AICore;

// The small "RWAI: Online" badge drawn on the main menu and in the play-screen controls column.
public static class StatusChip
{
    private const float Height = 30f;
    private const float IconSize = 11f;
    private const float IconPadding = 10f;

    // Wider while Busy so the percentage fits.
    public static Vector2 Size => new(
        UpdateServerStatus.serverStatusEnum == ServerManager.ServerStatus.Busy ? 180f : 160f,
        Height);

    public static void Draw(Rect rect, float backgroundAlpha)
    {
        Widgets.DrawBoxSolid(rect, new Color(0f, 0f, 0f, backgroundAlpha));

        TextAnchor anchor = Text.Anchor;
        GameFont font = Text.Font;
        Text.Font = GameFont.Small;
        Text.Anchor = TextAnchor.MiddleCenter;

        Rect iconRect = new(rect.x + IconPadding, rect.y + ((rect.height - IconSize) / 2), IconSize, IconSize);
        Rect textRect = new(
            iconRect.xMax + IconPadding,
            rect.y + 1, // lower just a tiny bit
            rect.width - iconRect.width - (3 * IconPadding),
            rect.height);

        Texture2D statusTexture = StatusTextures.ButtonServerStatus[(int)UpdateServerStatus.serverStatusEnum];
        if (statusTexture != null)
            GUI.DrawTexture(iconRect, statusTexture);

        Widgets.Label(textRect, UpdateServerStatus.serverStatus);

        Text.Anchor = anchor;
        Text.Font = font;
    }
}
