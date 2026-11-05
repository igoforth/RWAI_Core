using System.Globalization;
using System.Text.RegularExpressions;

namespace AICore.Profiles;

// How a character sheet writes a phrase ("wants a herd of loyal beasts"): without a closing full stop, its first
// letter lowered when it opens an ordinary word, in the way the language lowers it. German keeps its capitals (its
// nouns carry them); Turkish lowers I to ı and İ to i; a script without case has nothing to lower.
public static partial class PhraseCase
{
    private static readonly TextInfo Turkish = CultureInfo.GetCultureInfo("tr-TR").TextInfo;
    private static readonly TextInfo Invariant = CultureInfo.InvariantCulture.TextInfo;

    // The text lowercased as the language does it.
    public static string Lower(string text, SupportedLanguage language = SupportedLanguage.English)
    {
        ArgumentNullException.ThrowIfNull(text);
        return (language == SupportedLanguage.Turkish ? Turkish : Invariant).ToLower(text);
    }

    // The phrase as a character sheet lists it: without a closing full stop, and its first letter lowered when that
    // letter opens an ordinary word, one that is not a known name and whose next letter is not a capital (so "Morg's
    // sling" and "AI cores" keep theirs).
    public static string Phrase(string phrase, IReadOnlySet<string> names, SupportedLanguage language = SupportedLanguage.English)
    {
        ArgumentNullException.ThrowIfNull(phrase);
        ArgumentNullException.ThrowIfNull(names);
        var closed = ClosingStop().Replace(phrase, "").TrimEnd();
        phrase = closed.Length > 0 ? closed : phrase;
        if (phrase.Length == 0 || !char.IsUpper(phrase[0]) || language == SupportedLanguage.German) return phrase;
        var match = Word().Match(phrase);
        if (!match.Success || match.Index != 0) return phrase;
        var word = match.Value;
        if (names.Contains(Bare(word)) || (word.Length > 1 && char.IsUpper(word[1]))) return phrase;
        return Lower(phrase[..1], language) + phrase[1..];
    }

    // The words that name someone or something: the pawn's own name and every capitalised word the origin uses
    // inside a sentence rather than at its start (an invented teacher, a home world), possessives bared.
    public static IReadOnlySet<string> KnownNames(string name, string origin)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(origin);
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (Match word in Word().Matches(name))
        {
            if (char.IsUpper(word.Value[0])) _ = names.Add(Bare(word.Value));
        }
        foreach (var sentence in SentenceBreak().Split(origin))
        {
            foreach (var word in Word().Matches(sentence).Skip(1))
            {
                if (char.IsUpper(word.Value[0])) _ = names.Add(Bare(word.Value));
            }
        }
        return names;
    }

    private static string Bare(string word) => Possessive().Replace(word, "");

    [GeneratedRegex(@"[^\W\d_][\w'’-]*", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, 1000)]
    private static partial Regex Word();

    [GeneratedRegex(@"['’]s$", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, 1000)]
    private static partial Regex Possessive();

    [GeneratedRegex(@"(?<=[.!?])\s+", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, 1000)]
    private static partial Regex SentenceBreak();

    // A phrase's closing full stop, Latin or full width, which a character sheet's phrase does not carry.
    [GeneratedRegex(@"(?<![.。．…])[.。．]$", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, 1000)]
    private static partial Regex ClosingStop();
}
