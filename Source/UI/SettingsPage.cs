using UnityEngine;
using Verse;

namespace AICore;

// The mod's settings page: the status bar across the top and the card shelf under it. Drawn inside
// whichever window hosts mod settings (Dialog_Options or Dialog_ModSettings), so it is a page object rather
// than a Window. The shelf's cards come from the providers the first time the page is drawn.
public sealed class SettingsPage(AICoreSettings settings, RuntimeSupervisor runtime, RuntimeCommands commands, Func<IEnumerable<ISettingsCardProvider>> providers)
{
    private readonly StatusBar bar = new(settings, runtime, commands);
    private CardShelf? shelf;

    public void Draw(Rect inRect)
    {
        var (barRect, content) = ShelfLayout.Split(inRect);
        bar.Draw(barRect);
        (shelf ??= new CardShelf(SettingsCards.Collect(providers()))).Draw(content);
    }

    // The hosting window is closing: the open card's page persists its settings and the shelf shows next time.
    public void Close() => shelf?.Close();
}
