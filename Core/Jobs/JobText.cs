using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using AICore.Phrasing;
using AICore.Profiles;
using AICore.Providers;

namespace AICore.Jobs;

// What the builders share: a fact as a prompt shows it, labelled lines without the facts a job lacks, the lists a
// prompt joins, the reply as a JSON object and a bounded text read out of it.
internal static partial class JobText
{
    // Stands in for a fact the job lacks, so its labelled line can be dropped whatever the language's label.
    private const string Missing = "\0";

    private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(2);

    // A fact as the prompt shows it: trimmed, and null when there is none.
    public static string? Fact(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    // The labels trimmed, the empty ones left out.
    public static IReadOnlyList<string> Labels(IEnumerable<string>? values) =>
        values is null ? [] : [.. values.Select(v => v.Trim()).Where(v => v.Length > 0)];

    // The key's lines, each kept only when its fact is given.
    public static string Labelled(PromptKey key, params string?[] facts)
    {
        var text = Prompts.Text(key, [.. facts.Select(f => (object)(f ?? Missing))]);
        return string.Join('\n', text.Split('\n').Where(line => !line.Contains(Missing, StringComparison.Ordinal)));
    }

    // The items joined by the language's comma, or null when there are none.
    public static string? Series(IEnumerable<string> items)
    {
        var joined = Prompts.ListComma(items);
        return joined.Length > 0 ? joined : null;
    }

    // A gender as the profile prompts state it: the label, or a dash.
    public static string Gender(string? gender) => Fact(gender) ?? "-";

    // Traits as the profile prompts state them: the labels in series, or a dash.
    public static string Traits(IReadOnlyList<string> traits) => Series(Labels(traits)) ?? "-";

    // The text with its placeholders rendered: the current name where the map knows the key, else the stored one.
    public static string Render(string text, IReadOnlyDictionary<string, string>? names) =>
        names is null ? NameTokens.RenderStored(text) : NameTokens.Render(text, key => names.TryGetValue(key, out var name) ? name : null);

    // The reply as the JSON object every job answers with.
    public static JsonObject Reply(string reply, string name)
    {
        JsonNode? node;
        try
        {
            node = JsonNode.Parse(reply);
        }
        catch (JsonException ex)
        {
            throw new StructuredReplyException($"reply to {name} is not JSON: {ex.Message}", ex);
        }
        return node as JsonObject ?? throw new StructuredReplyException($"reply to {name} is not an object");
    }

    // The reply's string under the key, or null when there is none or it is blank.
    public static string? Value(JsonObject data, string key) =>
        data[key] is JsonValue value && value.TryGetValue<string>(out var text) && !string.IsNullOrWhiteSpace(text) ? text : null;

    // The reply's text under the key within its cap, cut back to its whole sentences when minKept is given.
    public static string Text(JsonObject data, string key, int cap, int? minKept, string name)
    {
        var value = Value(data, key) ?? throw new StructuredReplyException($"reply to {name} has no {key}");
        var text = Cut(value.Trim(), cap);
        return minKept is { } kept ? WholeSentences.Keep(text, kept) : text;
    }

    public static string Cut(string text, int cap) => text.Length <= cap ? text : text[..cap];

    // The text as one line of single spaces.
    public static string OneLine(string text) => string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    // The text with every occurrence of the game's title as a word of its own naming the new one instead; a longer word
    // that starts with it stays.
    public static string Renamed(string text, string oldTitle, string newTitle)
    {
        if (oldTitle.Length == 0) return text;
        return Regex.Replace(text, @"(?<!\w)" + Regex.Escape(oldTitle) + @"(?!\w)", _ => newTitle, RegexOptions.CultureInvariant, RegexTimeout);
    }

    // Whether the text is one word of the persona's word shape: a letter in any script, then letters, apostrophes or
    // hyphens, within FixedShapes.MaxWordChars.
    public static bool IsWord(string text) => WordShape().IsMatch(text);

    [GeneratedRegex(@"^[^\x00-\x40\x5b-\x60\x7b-\x7f　-〿！-＠][^\x00-\x26\x28-\x2c\x2e-\x40\x5b-\x60\x7b-\x7f　-〿！-＠]{0,23}$", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, 1000)]
    private static partial Regex WordShape();
}
