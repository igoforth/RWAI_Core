using UnityEngine;
using Verse;

namespace AICore;

// Where the bar's parts go, with no drawing: the state icon and text on the left, the buttons and the
// overflow menu button packed against the right edge, the text taking whatever is left between them.
public sealed record StatusBarLayout(Rect Icon, Rect Text, IReadOnlyList<Rect> Buttons, Rect Overflow)
{
    public const float IconSize = 11f;
    public const float Padding = 10f;
    public const float ButtonWidth = 110f;
    public const float ButtonHeight = 28f;
    public const float OverflowWidth = 32f;
    public const float Gap = 8f;

    public static StatusBarLayout Compute(Rect bar, int buttonCount, bool hasOverflow)
    {
        Rect icon = new(bar.x + Padding, bar.y + ((bar.height - IconSize) / 2), IconSize, IconSize);
        var buttonY = bar.y + ((bar.height - ButtonHeight) / 2);
        var right = bar.xMax - Padding;

        var overflowWidth = hasOverflow ? OverflowWidth : 0f;
        Rect overflow = new(right - overflowWidth, buttonY, overflowWidth, ButtonHeight);
        if (hasOverflow) right = overflow.x - Gap;

        var buttons = new Rect[buttonCount];
        for (var i = buttonCount - 1; i >= 0; i--)
        {
            buttons[i] = new Rect(right - ButtonWidth, buttonY, ButtonWidth, ButtonHeight);
            right = buttons[i].x - Gap;
        }

        var textX = icon.xMax + Padding;
        Rect text = new(textX, bar.y, Math.Max(0f, right - textX), bar.height);
        return new StatusBarLayout(icon, text, buttons, overflow);
    }
}

// The slim bar at the top of the settings page: the runtime's state and tier, and the actions that
// follow from the state (RuntimeActions), with the rarely used ones behind an overflow menu.
public sealed class StatusBar(AICoreSettings settings, RuntimeSupervisor runtime, RuntimeCommands commands)
{
    private const float TierGap = 12f;
    private static readonly Color Background = new(0f, 0f, 0f, 0.4f);
    private readonly IReadOnlyDictionary<AICoreSettings.ModelSize, (string name, int vramMb)> tiers = ModelTiers.AvailableNow();

    public void Draw(Rect bar)
    {
        var snapshot = runtime.Snapshot;
        var actions = RuntimeActions.For(snapshot.State, runtime.IsInstalled(settings.ActiveModelSize));
        var layout = StatusBarLayout.Compute(bar, actions.ButtonCount, actions.Overflow.Count > 0);

        Widgets.DrawBoxSolid(bar, Background);
        if (StatusChip.Icon(snapshot.Status) is { } icon) GUI.DrawTexture(layout.Icon, icon);
        DrawText(layout.Text, snapshot.Text, TierName());

        var next = 0;
        if (actions.Primary is { } primary) DrawButton(layout.Buttons[next++], primary, actions.PrimaryActive);
        if (actions.Secondary is { } secondary) DrawButton(layout.Buttons[next], secondary, active: true);
        if (actions.Overflow.Count > 0) DrawOverflow(layout.Overflow, actions.Overflow);
    }

    private static void DrawText(Rect rect, string status, string tier)
    {
        var anchor = Text.Anchor;
        var font = Text.Font;
        Text.Font = GameFont.Small;
        Text.Anchor = TextAnchor.MiddleLeft;

        Widgets.Label(rect, status);
        var tierX = rect.x + Text.CalcSize(status).x + TierGap;
        if (tierX < rect.xMax)
        {
            GUI.color = ColoredText.SubtleGrayColor;
            Widgets.Label(new Rect(tierX, rect.y, rect.xMax - tierX, rect.height), tier);
            GUI.color = Color.white;
        }

        Text.Anchor = anchor;
        Text.Font = font;
    }

    private void DrawButton(Rect rect, RuntimeAction action, bool active)
    {
        if (Widgets.ButtonText(rect, RuntimeCommands.Label(action), active: active)) commands.Run(action);
    }

    private void DrawOverflow(Rect rect, IReadOnlyList<RuntimeAction> actions)
    {
        TooltipHandler.TipRegionByKey(rect, "RWAI_MoreActions");
        if (!Widgets.ButtonText(rect, "...")) return;
        List<FloatMenuOption> options = [];
        foreach (var action in actions)
            options.Add(new FloatMenuOption(RuntimeCommands.Label(action), () => commands.Run(action)));
        Find.WindowStack.Add(new FloatMenu(options));
    }

    private string TierName() =>
        tiers.TryGetValue(settings.ActiveModelSize, out var tier)
            ? ("RWAI_Model" + tier.name).Translate()
            : settings.ActiveModelSize.ToString();
}
