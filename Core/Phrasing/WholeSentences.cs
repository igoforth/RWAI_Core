namespace AICore.Phrasing;

// A model text held to a length cap ends where the cap fell, often mid-sentence. Keep cuts it back to its last
// sentence end when enough of it survives the cut, else leaves it as it stands (a short text is worth more whole
// than gone).
public static class WholeSentences
{
    public const int DefaultMinKept = 120;

    private static readonly char[] SentenceEnds = ['.', '!', '?'];

    public static string Keep(string text, int minKept = DefaultMinKept)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.Length == 0 || SentenceEnds.Contains(text[^1])) return text;
        var cut = text.LastIndexOfAny(SentenceEnds);
        return cut >= minKept ? text[..(cut + 1)] : text;
    }
}
