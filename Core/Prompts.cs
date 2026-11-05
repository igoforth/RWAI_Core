using System.Globalization;
using AICore.Profiles;

namespace AICore;

// The words a prompt puts around the facts it shows, in the game's language. Each PromptKey (PromptCatalogue.cs)
// names a keyed string and carries its English text; Text fills the translation the host looks up when it takes
// exactly the English placeholders, else the English. Lookup is installed once by the host (the mod reads its
// Languages folder); without one every prompt is English. Safe to call from any thread: the state is one delegate
// reference, and the lookup it holds is the host's to keep thread-safe.
public static partial class Prompts
{
    private static Func<string, string?> lookup = static _ => null;

    // How a key's text in the active language is found: null for a key the language lacks.
    public static Func<string, string?> Lookup
    {
        get => lookup;
        set => lookup = value ?? throw new ArgumentNullException(nameof(value));
    }

    // The key's frame in the active language, trusted only with the English placeholders.
    public static string Frame(PromptKey key) => TextFrame.Checked(key.English, lookup(key.Key));

    // The key's text with its placeholders filled, numbers and such formatted invariantly.
    public static string Text(PromptKey key, params object[] args) => string.Format(CultureInfo.InvariantCulture, Frame(key), args);

    // Items as the language lists them: "a", "a and b", "a, b and c"; empty items are left out.
    public static string ListAnd(IEnumerable<string?> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        var found = items.Where(item => !string.IsNullOrEmpty(item)).ToList();
        if (found.Count == 0) return "";
        var joined = found[0]!;
        for (var i = 1; i < found.Count - 1; i++)
            joined = Text(Lists.ListComma, joined, found[i]!);
        return found.Count == 1 ? joined : Text(Lists.ListAnd, joined, found[^1]!);
    }

    // Items joined by the language's comma alone: "a, b, c"; empty items are left out.
    public static string ListComma(IEnumerable<string?> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        var found = items.Where(item => !string.IsNullOrEmpty(item)).ToList();
        if (found.Count == 0) return "";
        var joined = found[0]!;
        for (var i = 1; i < found.Count; i++)
            joined = Text(Lists.ListComma, joined, found[i]!);
        return joined;
    }

    // Sentences joined by a space, none after a full-width mark.
    public static string Sentences(IEnumerable<string> sentences) => TextFrame.Sentences(sentences);
}
