using UnityEngine;
using Verse;

namespace AICore;

// Where the bar's parts go, with no drawing: the state icon and text on the left, the buttons (each sized to its
// label, ButtonRowLayout) and the overflow menu button packed against the right edge, the text taking whatever is
// left between them.
public sealed record StatusBarLayout(Rect Icon, Rect Text, IReadOnlyList<Rect> Buttons, IReadOnlyList<string> Labels, Rect Overflow)
{
    public const float IconSize = 11f;
    public const float Padding = 10f;
    public const float ButtonMinWidth = 110f;
    public const float ButtonHeight = 28f;
    public const float OverflowWidth = 32f;
    public const float Gap = 8f;

    public static StatusBarLayout Compute(Rect bar, IReadOnlyList<string> buttonLabels, Func<string, float> measure, bool hasOverflow)
    {
        ArgumentNullException.ThrowIfNull(buttonLabels);
        Rect icon = new(bar.x + Padding, bar.y + ((bar.height - IconSize) / 2), IconSize, IconSize);
        var buttonY = bar.y + ((bar.height - ButtonHeight) / 2);
        var right = bar.xMax - Padding;

        var overflowWidth = hasOverflow ? OverflowWidth : 0f;
        Rect overflow = new(right - overflowWidth, buttonY, overflowWidth, ButtonHeight);
        if (hasOverflow) right = overflow.x - Gap;

        var textX = icon.xMax + Padding;
        // the buttons may take the bar down to the text's left edge; they shrink before the text does
        var rowX = textX + Gap;
        var row = ButtonRowLayout.Compute(buttonLabels, measure, new Rect(rowX, buttonY, Math.Max(0f, right - rowX), ButtonHeight), Gap, ButtonMinWidth);
        if (row.Buttons.Count > 0) right = row.Buttons[0].x - Gap;

        Rect text = new(textX, bar.y, Math.Max(0f, right - textX), bar.height);
        return new StatusBarLayout(icon, text, row.Buttons, row.Labels, overflow);
    }
}

// The slim bar at the top of the settings page: the runtime's state and tier, and the actions that
// follow from the state (RuntimeActions) in the provider's words, with the rarely used ones behind an
// overflow menu.
public sealed class StatusBar(AICoreSettings settings, RuntimeSupervisor runtime, RuntimeCommands commands)
{
    private const float TierGap = 12f;
    private static readonly Color Background = new(0f, 0f, 0f, 0.4f);
    private readonly IReadOnlyDictionary<ModelSize, (string name, int vramMb)> tiers = ModelTiers.Available(AICoreMod.VramMb);

    public void Draw(Rect bar)
    {
        var snapshot = runtime.Snapshot;
        var actions = RuntimeActions.For(snapshot.State, runtime.IsInstalled(settings.ActiveModelSize));
        List<(RuntimeAction Action, bool Active)> shown = [];
        if (actions.Primary is { } primary) shown.Add((primary, actions.PrimaryActive));
        if (actions.Secondary is { } secondary) shown.Add((secondary, true));
        var font = Text.Font;
        Text.Font = GameFont.Small;
        var layout = StatusBarLayout.Compute(bar, [.. shown.Select(s => commands.Label(s.Action))], label => Text.CalcSize(label).x, actions.Overflow.Count > 0);
        Text.Font = font;

        Widgets.DrawBoxSolid(bar, Background);
        if (StatusChip.Icon(snapshot.Status) is { } icon) GUI.DrawTexture(layout.Icon, icon);
        DrawText(layout.Text, snapshot.TotalBytes is { } total ? snapshot.Text + " " + "RWAI_DownloadOf".Translate(DownloadSize.Exact(total)) : snapshot.Text, TierName());

        for (var i = 0; i < shown.Count; i++)
            DrawButton(layout.Buttons[i], layout.Labels[i], shown[i].Action, shown[i].Active);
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

    private void DrawButton(Rect rect, string label, RuntimeAction action, bool active)
    {
        if (commands.Tooltip(action) is { } tip) TooltipHandler.TipRegion(rect, tip);
        if (Widgets.ButtonText(rect, label, active: active)) commands.Run(action);
    }

    private void DrawOverflow(Rect rect, IReadOnlyList<RuntimeAction> actions)
    {
        TooltipHandler.TipRegionByKey(rect, "RWAI_MoreActions");
        if (!Widgets.ButtonText(rect, "...")) return;
        List<FloatMenuOption> options = [];
        foreach (var action in actions)
            options.Add(new FloatMenuOption(commands.Label(action), () => commands.Run(action)));
        Find.WindowStack.Add(new FloatMenu(options));
    }

    private string TierName() =>
        tiers.TryGetValue(settings.ActiveModelSize, out var tier)
            ? ("RWAI_Model" + tier.name).Translate()
            : settings.ActiveModelSize.ToString();
}
