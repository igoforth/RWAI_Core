using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace AICore.Tests;

// A matcher for the GBNF subset the reply shapes emit, so a test can ask the grammar itself whether a reply fits
// without running llama.cpp. Covered: name ::= body rules, sequences, | alternation, ( ... ) groups, "..." literals
// with GBNF escapes, [...] character classes, rule references and {m,n}, {m}, {m,}, *, +, ? repetition. Matching
// walks the rules from root and keeps, for each rule at each position, the set of positions it can end at, so a
// counted grammar whose rules refer to each other many times over stays cheap. The grammars are not left-recursive.
internal sealed class GbnfGrammar
{
    private static readonly Regex Token = new(
        """(?<space>\s+)|(?<literal>"(?:[^"\\]|\\.)*")|(?<cls>\[(?:[^\]\\]|\\.)*\])|(?<name>[A-Za-z0-9_-]+)|(?<repeat>\{\d+(?:,\d*)?\})|(?<op>[|*+?()])""",
        RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, TimeSpan.FromSeconds(5));

    // A rule name as llama.cpp's grammar parser reads one.
    private static readonly Regex RuleName = new("^[A-Za-z0-9-]+$", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5));

    private readonly Dictionary<string, List<List<object>>> rules = new(StringComparer.Ordinal);

    public GbnfGrammar(string text)
    {
        foreach (var line in text.Split('\n'))
        {
            if (line.Trim().Length == 0) continue;
            var at = line.IndexOf("::=", StringComparison.Ordinal);
            if (at < 0) throw new ArgumentException($"not a rule: {line}", nameof(text));
            var name = line[..at].Trim();
            if (!RuleName.IsMatch(name)) throw new ArgumentException($"llama.cpp takes letters, digits and hyphens in a rule name, not: {name}", nameof(text));
            var tokens = new List<(string Kind, string Text)>();
            foreach (Match m in Token.Matches(line[(at + 3)..]))
            {
                foreach (var kind in new[] { "space", "literal", "cls", "name", "repeat", "op" })
                {
                    if (!m.Groups[kind].Success) continue;
                    if (kind == "name" && !RuleName.IsMatch(m.Value)) throw new ArgumentException($"llama.cpp takes letters, digits and hyphens in a rule name, not: {m.Value}", nameof(text));
                    if (kind != "space") tokens.Add((kind, m.Value));
                    break;
                }
            }
            var position = 0;
            rules[name] = Parse(tokens, ref position, 0);
        }
    }

    public IReadOnlyCollection<string> RuleNames => rules.Keys;

    public bool Accepts(string text)
    {
        var memo = new Dictionary<(string, int), HashSet<int>>();
        return Rule("root", text, 0, memo).Contains(text.Length);
    }

    private sealed record Repeat(object Item, int Low, int? High);

    private sealed record Ref(string Name);

    private static string Unescape(string text)
    {
        var out_ = new StringBuilder();
        for (var i = 0; i < text.Length;)
        {
            var ch = text[i];
            if (ch != '\\')
            {
                out_.Append(ch);
                i++;
                continue;
            }
            var code = text[i + 1];
            if (code is 'x' or 'u' or 'U')
            {
                var width = code == 'x' ? 2 : code == 'u' ? 4 : 8;
                out_.Append(char.ConvertFromUtf32(int.Parse(text.AsSpan(i + 2, width), NumberStyles.HexNumber, CultureInfo.InvariantCulture)));
                i += 2 + width;
            }
            else
            {
                out_.Append(code switch { 'n' => '\n', 'r' => '\r', 't' => '\t', _ => code });
                i += 2;
            }
        }
        return out_.ToString();
    }

    private static (int Low, int? High) Bounds(string token) => token switch
    {
        "*" => (0, null),
        "+" => (1, null),
        "?" => (0, 1),
        _ => Counted(token),
    };

    private static (int Low, int? High) Counted(string token)
    {
        var inner = token[1..^1];
        var comma = inner.IndexOf(',', StringComparison.Ordinal);
        if (comma < 0)
        {
            var exact = int.Parse(inner, CultureInfo.InvariantCulture);
            return (exact, exact);
        }
        var low = int.Parse(inner[..comma], CultureInfo.InvariantCulture);
        var high = inner[(comma + 1)..];
        return (low, high.Length == 0 ? null : int.Parse(high, CultureInfo.InvariantCulture));
    }

    // An alternation: a list of sequences, each a list of items (a literal string, a compiled class, a Ref, a group as
    // a nested alternation, or a Repeat of one of those).
    private static List<List<object>> Parse(List<(string Kind, string Text)> tokens, ref int at, int depth)
    {
        var alternatives = new List<List<object>> { new() };
        while (at < tokens.Count)
        {
            var (kind, token) = tokens[at];
            at++;
            if (kind == "op" && token == "|") alternatives.Add([]);
            else if (kind == "op" && token == "(") alternatives[^1].Add(Parse(tokens, ref at, depth + 1));
            else if (kind == "op" && token == ")")
            {
                if (depth == 0) throw new InvalidOperationException("unbalanced )");
                return alternatives;
            }
            else if (kind is "op" or "repeat")
            {
                var (low, high) = Bounds(token);
                var last = alternatives[^1];
                last[^1] = new Repeat(last[^1], low, high);
            }
            else if (kind == "literal") alternatives[^1].Add(Unescape(token[1..^1]));
            else if (kind == "cls") alternatives[^1].Add(new Regex(token, RegexOptions.CultureInvariant | RegexOptions.Singleline, TimeSpan.FromSeconds(1)));
            else alternatives[^1].Add(new Ref(token));
        }
        if (depth > 0) throw new InvalidOperationException("unbalanced (");
        return alternatives;
    }

    private HashSet<int> Rule(string name, string text, int at, Dictionary<(string, int), HashSet<int>> memo)
    {
        var key = (name, at);
        if (memo.TryGetValue(key, out var known)) return known;
        memo[key] = [];
        if (!rules.TryGetValue(name, out var body)) throw new InvalidOperationException($"no rule {name}");
        var ends = Alternatives(body, text, at, memo);
        memo[key] = ends;
        return ends;
    }

    private HashSet<int> Alternatives(List<List<object>> alternatives, string text, int at, Dictionary<(string, int), HashSet<int>> memo)
    {
        var ends = new HashSet<int>();
        foreach (var sequence in alternatives)
        {
            var here = new HashSet<int> { at };
            foreach (var item in sequence)
            {
                here = [.. here.SelectMany(start => Item(item, text, start, memo))];
                if (here.Count == 0) break;
            }
            ends.UnionWith(here);
        }
        return ends;
    }

    private HashSet<int> Item(object item, string text, int at, Dictionary<(string, int), HashSet<int>> memo)
    {
        switch (item)
        {
            case string literal:
                return string.CompareOrdinal(text, at, literal, 0, literal.Length) == 0 && at + literal.Length <= text.Length ? [at + literal.Length] : [];
            case Regex cls:
                return at < text.Length && cls.IsMatch(text[at].ToString()) && cls.Match(text[at].ToString()).Length == 1 ? [at + 1] : [];
            case Ref reference:
                return Rule(reference.Name, text, at, memo);
            case List<List<object>> group:
                return Alternatives(group, text, at, memo);
            case Repeat repeat:
            {
                var ends = repeat.Low == 0 ? new HashSet<int> { at } : [];
                var frontier = new HashSet<int> { at };
                var seen = new HashSet<int> { at };
                var count = 0;
                while (frontier.Count > 0 && (repeat.High is null || count < repeat.High))
                {
                    count++;
                    frontier = [.. frontier.SelectMany(start => Item(repeat.Item, text, start, memo))];
                    if (repeat.High is null)
                    {
                        frontier.ExceptWith(seen);
                        seen.UnionWith(frontier);
                    }
                    if (count >= repeat.Low) ends.UnionWith(frontier);
                }
                return ends;
            }
            default:
                throw new InvalidOperationException($"unknown item {item}");
        }
    }
}
