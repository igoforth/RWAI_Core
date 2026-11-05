namespace AICore.Conversations;

// The gist of a talk: a short phrase naming the things spoken of. The system text asks for Target characters; the
// grammar and the closed schema bound it at Max, which leaves room for a phrase that runs a little long to end whole.
public static class Gist
{
    public const int Min = 3;
    public const int Target = 60;
    public const int Max = 90;

    private static readonly string[] ClauseMarks = [";", ",", ":", " — ", " – ", "、", "，", "；", "："];
    private static readonly char[] Dangling = [',', ';', ':', '—', '–', '-', '、', '，', '；', '：'];

    // The gist on one line, ending whole: one that reached Max (the grammar or the schema stopped it, so its last
    // clause or word may be cut) goes back to its last clause mark, dropping the trailing clause, else to its last
    // word; a script without spaces keeps the characters that fit. A mark left dangling at the end is dropped.
    public static string Fit(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var gist = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (gist.Length >= Max)
        {
            var cut = gist[..Max];
            var clause = ClauseMarks.Max(mark => cut.LastIndexOf(mark, StringComparison.Ordinal));
            var word = cut.LastIndexOf(' ');
            gist = clause >= Min ? cut[..clause] : word >= Min ? cut[..word] : cut;
        }
        return gist.Trim().TrimEnd(Dangling).Trim();
    }
}
