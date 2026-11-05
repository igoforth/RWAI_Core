using System.Text.RegularExpressions;

namespace AICore.Phrasing;

// The punctuation of the languages written with full-width marks. A model writing Chinese or Japanese now and then
// sets an ASCII comma, colon or bracket among the language's own characters ("他说:你好,朋友"), mostly where its source
// showed one; FullWidth makes such a mark the language's own and leaves alone a mark between Latin letters or digits
// ("3:00", "AI, cores"), so a name or a number written in Latin keeps its punctuation. Korean is written with ASCII
// punctuation and is left alone, as is every other language.
public static partial class Punctuation
{
    // Han, kana, the CJK marks and the full-width forms: what counts as the language's own text around a mark.
    private const string Cjk = "　-ヿ㐀-䶿一-鿿豈-﫿＀-￯";

    private static readonly Dictionary<char, string> Marks = new()
    {
        [','] = "，",
        [';'] = "；",
        [':'] = "：",
        ['?'] = "？",
        ['!'] = "！",
    };

    public static bool Written(SupportedLanguage language) =>
        language is SupportedLanguage.ChineseSimplified or SupportedLanguage.ChineseTraditional or SupportedLanguage.Japanese;

    // The text with ASCII , ; : ? ! ( ) next to Chinese or Japanese characters made full width, in those languages;
    // any other language's text comes back as it is. Japanese takes its own comma (、).
    public static string FullWidth(string text, SupportedLanguage language)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (!Written(language)) return text;
        var japanese = language == SupportedLanguage.Japanese;
        string Mark(Match m)
        {
            var c = m.Groups["mark"].Value[0];
            return japanese && c == ',' ? "、" : Marks[c];
        }
        text = Brackets().Replace(text, m => "（" + (m.Groups["after"].Success ? m.Groups["after"].Value : m.Groups["inside"].Value).Trim() + "）");
        text = AfterCjk().Replace(text, Mark);
        text = BeforeCjk().Replace(text, Mark);
        return SpaceAfter().Replace(SpaceBefore().Replace(text, ""), "");
    }

    // A mark right after the language's own text (spaces between dropped), or right before it after a space.
    [GeneratedRegex("(?<=[" + Cjk + "])[ \\t]*(?<mark>[,;:?!])[ \\t]*", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, 1000)]
    private static partial Regex AfterCjk();

    [GeneratedRegex("[ \\t]*(?<mark>[,;:?!])[ \\t]*(?=[" + Cjk + "])", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, 1000)]
    private static partial Regex BeforeCjk();

    // A bracketed aside with the language's own text inside it or right before it.
    [GeneratedRegex("(?:(?<=[" + Cjk + "])[ \\t]*\\((?<after>[^()]*)\\)|\\((?<inside>[^()]*[" + Cjk + "][^()]*)\\))", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, 1000)]
    private static partial Regex Brackets();

    // Spaces the language does not set: before a full-width mark or a closing bracket, after any full-width mark.
    [GeneratedRegex("[ \\t]+(?=[，。、；：？！）」』])", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, 1000)]
    private static partial Regex SpaceBefore();

    [GeneratedRegex("(?<=[，。、；：？！（「『])[ \\t]+", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, 1000)]
    private static partial Regex SpaceAfter();
}
