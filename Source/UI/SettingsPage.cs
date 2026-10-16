using UnityEngine;
using Verse;

namespace AICore;

// The mod's settings page: the status bar across the top, the accounts strip under it (one row per hosted
// provider, reachable in every runtime state) and the card shelf below. Drawn inside whichever window hosts
// mod settings (Dialog_Options or Dialog_ModSettings), so it is a page object rather than a Window. The
// shelf's cards come from the providers the first time the page is drawn.
public sealed class SettingsPage(AICoreSettings settings, RuntimeSupervisor runtime, RuntimeCommands commands, Func<IEnumerable<ISettingsCardProvider>> providers)
{
    private readonly StatusBar bar = new(settings, runtime, commands);
    private readonly AccountsRow accounts = new(settings, runtime, commands,
        AICoreMod.ChatGptAccount ?? new ChatGptAccount(() => AICoreMod.Server?.Transport),
        AICoreMod.ClaudeCodeAccount ?? new ClaudeCodeAccount(() => AICoreMod.Server?.Transport),
        AICoreMod.CustomServerSetup ?? new CustomServerSetup(() => AICoreMod.Server?.Transport));
    private CardShelf? shelf;
    private bool openRuntimeCard;

    // The next draw opens the Runtime card's page, for a flow that needs its fields in front of the player.
    public void OpenRuntimeCard() => openRuntimeCard = true;

    public void Draw(Rect inRect)
    {
        var (barRect, accountsRect, content) = ShelfLayout.Split(inRect, AccountsRow.Rows);
        bar.Draw(barRect);
        accounts.Draw(accountsRect);
        var cards = shelf ??= new CardShelf(SettingsCards.Collect(providers()));
        if (openRuntimeCard)
        {
            openRuntimeCard = false;
            cards.Open(card => card.Order == SettingsCards.RuntimeOrder);
        }
        cards.Draw(content);
    }

    // The hosting window is closing: the open card's page persists its settings and the shelf shows next time.
    public void Close() => shelf?.Close();
}
