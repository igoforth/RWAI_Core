using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace AICore.Providers;

// One character of a reply, as a regular-expression class in the syntax JSON Schema and GBNF share.
public sealed record CharClass(string Pattern)
{
    // Anything but a quote, a backslash or a control character: the content of a JSON string that needs no escaping.
    public static CharClass Text { get; } = new(@"[^""\\\x00-\x1f]");

    // The first character of a text that opens with a word: no control character, space or ASCII punctuation.
    public static CharClass First { get; } = new(@"[^\x00-\x2f\x3a-\x40\x5b-\x60\x7b-\x7f]");

    // A conversation line's character: Text without the asterisk that marks an unspoken thought.
    public static CharClass Line { get; } = new(@"[^""*\\\x00-\x1f]");

    // The first character of a single word (a persona's temperament, speech, outlook): a letter in any script.
    public static CharClass WordFirst { get; } = new(@"[^\x00-\x40\x5b-\x60\x7b-\x7f\u3000-\u303f\uff01-\uff20]");

    // The rest of a single word: letters, an apostrophe or a hyphen, nothing that would make it two.
    public static CharClass Word { get; } = new(@"[^\x00-\x26\x28-\x2c\x2e-\x40\x5b-\x60\x7b-\x7f\u3000-\u303f\uff01-\uff20]");
}

// The form of a reply, described once: ToSchema emits the closed draft-07 JSON schema a hosted provider constrains
// decoding with (every object names its properties, requires all of them and allows no others; every length and
// range bounded), ToGrammar the GBNF a local sampler follows, and the two accept the same replies. Build a shape
// from the factories: Obj(fields in order), Str(min, max, chars, first), Enum, Const, Range, Arr, Nullable, and Custom
// for the one case written out by hand on both sides.
public abstract partial record ReplyShape
{
    public static ReplyShape Obj(params (string Key, ReplyShape Shape)[] fields) => new ObjectShape([.. fields]);

    public static ReplyShape Obj(IReadOnlyList<(string Key, ReplyShape Shape)> fields) => new ObjectShape(fields);

    // A string of min to max characters of the class, the first of the class first when one is given (then it counts
    // toward the length).
    public static ReplyShape Str(int min, int max, CharClass? chars = null, CharClass? first = null) => new StringShape(min, max, chars ?? CharClass.Text, first);

    public static ReplyShape Enum(params string[] values) => new EnumShape([.. values]);

    public static ReplyShape Enum(IReadOnlyList<string> values) => new EnumShape(values);

    public static ReplyShape Const(string value) => new ConstShape(JsonValue.Create(value));

    public static ReplyShape Const(int value) => new ConstShape(JsonValue.Create(value));

    // An integer in min..max, both included.
    public static ReplyShape Range(int min, int max) => new IntShape(min, max);

    public static ReplyShape Arr(ReplyShape item, int min, int max) => new ArrayShape(item, min, max);

    public static ReplyShape Nullable(ReplyShape inner) => new NullableShape(inner);

    // The literal null: a field the reply writes nothing into.
    public static ReplyShape Null { get; } = new NullShape();

    // One of the listed integers, in the listed order.
    public static ReplyShape Choice(IReadOnlyList<int> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        return values.Count > 0 ? new ChoiceShape(values) : throw new ArgumentException("a choice lists at least one value", nameof(values));
    }

    // A text that opens with the name and a space and runs on for 1 to cap - name - 1 characters of the Text class,
    // so the whole stays within cap: the third-person opening the profile jobs force.
    public static ReplyShape Named(string name, int cap)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        return new NamedShape(name, cap);
    }

    // A value whose schema and grammar are written by hand: the schema node as is, the grammar rules verbatim, and
    // the name of the rule among them that the value fits. The rules must not name root or collide with the
    // generated names (a field's key, a class c<n>).
    public static ReplyShape Custom(JsonNode schema, string grammarRules, string rootRule) => new CustomShape(schema, grammarRules, rootRule);

    // The draft-07 schema of the whole reply.
    public JsonObject ToSchema()
    {
        var node = SchemaNode();
        if (node is not JsonObject body) throw new InvalidOperationException("a reply is a JSON object");
        var root = new JsonObject { ["$schema"] = "http://json-schema.org/draft-07/schema#" };
        foreach (var (key, value) in body.ToList())
        {
            _ = body.Remove(key);
            root[key] = value;
        }
        return root;
    }

    // The GBNF grammar of the whole reply, root rule first.
    public string ToGrammar()
    {
        var writer = new GrammarWriter();
        var term = GrammarTerm(writer, "root");
        return writer.Text(term);
    }

    internal abstract JsonNode SchemaNode();

    // A term for the value, usable inside a rule body: a literal, a rule name or a group; rules it needs go to the writer.
    internal abstract string GrammarTerm(GrammarWriter writer, string hint);

    internal static string Json(JsonNode? value) => value is null ? "null" : value.ToJsonString(JsonOptions);

    private static readonly JsonSerializerOptions JsonOptions = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private sealed record ObjectShape(IReadOnlyList<(string Key, ReplyShape Shape)> Fields) : ReplyShape
    {
        internal override JsonNode SchemaNode()
        {
            var properties = new JsonObject();
            var required = new JsonArray();
            foreach (var (key, shape) in Fields)
            {
                properties[key] = shape.SchemaNode();
                required.Add(key);
            }
            return new JsonObject { ["type"] = "object", ["properties"] = properties, ["required"] = required, ["additionalProperties"] = false };
        }

        internal override string GrammarTerm(GrammarWriter writer, string hint)
        {
            // the reply's own rule takes the root name before any field can
            var name = writer.Name(hint);
            var body = new GrammarBody();
            body.Literal("{");
            for (var i = 0; i < Fields.Count; i++)
            {
                var (key, shape) = Fields[i];
                body.Literal((i == 0 ? "" : ",") + Json(JsonValue.Create(key)) + ":");
                body.Term(shape.GrammarTerm(writer, key));
            }
            body.Literal("}");
            writer.Add(name, body.ToString());
            return name;
        }
    }

    private sealed record StringShape(int Min, int Max, CharClass Chars, CharClass? First) : ReplyShape
    {
        internal override JsonNode SchemaNode()
        {
            var (min, max) = Rest();
            return new JsonObject { ["type"] = "string", ["pattern"] = "^" + (First?.Pattern ?? "") + Chars.Pattern + Repeat(min, max) + "$" };
        }

        internal override string GrammarTerm(GrammarWriter writer, string hint)
        {
            var (min, max) = Rest();
            var body = new StringBuilder("\"\\\"\" ");
            if (First is { } first) body.Append(writer.Class(first)).Append(' ');
            if (max > 0) body.Append(writer.Class(Chars)).Append(Repeat(min, max)).Append(' ');
            body.Append("\"\\\"\"");
            return writer.Rule(hint, body.ToString());
        }

        // The repetition after the first character, when there is one.
        private (int Min, int Max) Rest() => First is null ? (Min, Max) : (Math.Max(0, Min - 1), Math.Max(0, Max - 1));

        private static string Repeat(int min, int max) => string.Create(CultureInfo.InvariantCulture, $"{{{min},{max}}}");
    }

    private sealed record EnumShape(IReadOnlyList<string> Values) : ReplyShape
    {
        internal override JsonNode SchemaNode() => new JsonObject { ["type"] = "string", ["enum"] = new JsonArray([.. Values.Select(v => (JsonNode)JsonValue.Create(v))]) };

        internal override string GrammarTerm(GrammarWriter writer, string hint) =>
            writer.Rule(hint, string.Join(" | ", Values.Select(v => GrammarWriter.Literal(Json(JsonValue.Create(v))))));
    }

    private sealed record ConstShape(JsonValue Value) : ReplyShape
    {
        internal override JsonNode SchemaNode() => new JsonObject { ["type"] = Value.GetValueKind() == JsonValueKind.String ? "string" : "integer", ["const"] = Value.DeepClone() };

        internal override string GrammarTerm(GrammarWriter writer, string hint) => GrammarWriter.Literal(Json(Value));
    }

    private sealed record IntShape(int Min, int Max) : ReplyShape
    {
        internal override JsonNode SchemaNode() => new JsonObject { ["type"] = "integer", ["minimum"] = Min, ["maximum"] = Max };

        internal override string GrammarTerm(GrammarWriter writer, string hint)
        {
            if (Max < Min || Max - Min > 1000) throw new InvalidOperationException($"an integer range runs from a lower to a higher bound within 1000 values, not {Min}..{Max}");
            return writer.Rule(hint, string.Join(" | ", Enumerable.Range(Min, Max - Min + 1).Select(v => GrammarWriter.Literal(v.ToString(CultureInfo.InvariantCulture)))));
        }
    }

    private sealed record ArrayShape(ReplyShape Item, int Min, int Max) : ReplyShape
    {
        internal override JsonNode SchemaNode() => new JsonObject { ["type"] = "array", ["minItems"] = Min, ["maxItems"] = Max, ["items"] = Item.SchemaNode() };

        internal override string GrammarTerm(GrammarWriter writer, string hint)
        {
            if (Max < 1 || Max < Min) throw new InvalidOperationException($"an array holds up to at least one item within its bounds, not {Min}..{Max}");
            var item = Item.GrammarTerm(writer, hint + "-item");
            var body = new StringBuilder(GrammarWriter.Literal("[")).Append(' ');
            var items = new StringBuilder(item);
            if (Max > 1)
                items.Append(" ( ").Append(GrammarWriter.Literal(",")).Append(' ').Append(item).Append(" )").Append(CultureInfo.InvariantCulture, $"{{{Math.Max(0, Min - 1)},{Max - 1}}}");
            if (Min == 0) body.Append("( ").Append(items).Append(" )? ");
            else body.Append(items).Append(' ');
            body.Append(GrammarWriter.Literal("]"));
            return writer.Rule(hint, body.ToString());
        }
    }

    private sealed record NullShape : ReplyShape
    {
        internal override JsonNode SchemaNode() => new JsonObject { ["type"] = "null" };

        internal override string GrammarTerm(GrammarWriter writer, string hint) => GrammarWriter.Literal("null");
    }

    private sealed record ChoiceShape(IReadOnlyList<int> Values) : ReplyShape
    {
        internal override JsonNode SchemaNode() => new JsonObject { ["type"] = "integer", ["enum"] = new JsonArray([.. Values.Select(v => (JsonNode)JsonValue.Create(v))]) };

        internal override string GrammarTerm(GrammarWriter writer, string hint) =>
            writer.Rule(hint, string.Join(" | ", Values.Select(v => GrammarWriter.Literal(v.ToString(CultureInfo.InvariantCulture)))));
    }

    private sealed partial record NamedShape(string Name, int Cap) : ReplyShape
    {
        // The characters a regular expression gives a meaning, in the syntax JSON Schema and .NET share.
        [GeneratedRegex(@"[\\^$.|?*+()\[\]{}]", RegexOptions.CultureInvariant, 1000)]
        private static partial Regex RegexSpecials();

        // What follows the name and its space.
        private int Rest => Math.Max(1, Cap - Name.Length - 1);

        internal override JsonNode SchemaNode() =>
            new JsonObject { ["type"] = "string", ["pattern"] = "^" + RegexSpecials().Replace(Name, m => "\\" + m.Value) + " " + CharClass.Text.Pattern + string.Create(CultureInfo.InvariantCulture, $"{{1,{Rest}}}") + "$" };

        internal override string GrammarTerm(GrammarWriter writer, string hint) =>
            writer.Rule(hint, "\"\\\"\" " + GrammarWriter.StringLiteral(Name + " ") + " " + writer.Class(CharClass.Text) + string.Create(CultureInfo.InvariantCulture, $"{{1,{Rest}}}") + " \"\\\"\"");
    }

    private sealed record NullableShape(ReplyShape Inner) : ReplyShape
    {
        internal override JsonNode SchemaNode() => new JsonObject { ["anyOf"] = new JsonArray(Inner.SchemaNode(), new JsonObject { ["type"] = "null" }) };

        internal override string GrammarTerm(GrammarWriter writer, string hint) =>
            writer.Rule(hint, GrammarWriter.Literal("null") + " | " + Inner.GrammarTerm(writer, hint + "-value"));
    }

    private sealed record CustomShape(JsonNode Schema, string GrammarRules, string RootRule) : ReplyShape
    {
        internal override JsonNode SchemaNode() => Schema.DeepClone();

        internal override string GrammarTerm(GrammarWriter writer, string hint)
        {
            writer.Raw(GrammarRules, RootRule);
            return RootRule;
        }
    }
}

// Collects the rules a grammar needs: each under a unique name taken from its field's key, the character classes
// shared by their text, and hand-written rules verbatim.
internal sealed class GrammarWriter
{
    private readonly List<(string Name, string Body)> rules = [];
    private readonly List<string> raw = [];
    private readonly Dictionary<string, string> classes = new(StringComparer.Ordinal);
    private readonly HashSet<string> names = new(StringComparer.Ordinal);
    private bool rootTaken;

    // A unique rule name made from the hint; the first ask for "root" is the root rule itself.
    public string Name(string hint)
    {
        if (!rootTaken && string.Equals(hint, "root", StringComparison.Ordinal))
        {
            rootTaken = true;
            _ = names.Add("root");
            return "root";
        }
        if (!rootTaken)
        {
            // a field named root must leave the name to the reply's own rule
            rootTaken = true;
            _ = names.Add("root");
        }
        return Unique(Sanitize(hint));
    }

    public void Add(string name, string body) => rules.Add((name, body));

    // A rule under a name made from the hint; returns the name.
    public string Rule(string hint, string body)
    {
        var name = Name(hint);
        rules.Add((name, body));
        return name;
    }

    // The rule for a character class, one per distinct class.
    public string Class(CharClass cls)
    {
        if (classes.TryGetValue(cls.Pattern, out var name)) return name;
        name = Unique("c");
        rules.Add((name, cls.Pattern));
        classes[cls.Pattern] = name;
        return name;
    }

    public void Raw(string grammarRules, string rootRule)
    {
        raw.Add(grammarRules.TrimEnd('\n'));
        _ = names.Add(rootRule);
    }

    // The whole grammar: root first (the term when it is not already the root rule), then every rule in order.
    public string Text(string rootTerm)
    {
        var text = new StringBuilder();
        if (!string.Equals(rootTerm, "root", StringComparison.Ordinal)) text.Append("root ::= ").Append(rootTerm).Append('\n');
        foreach (var (name, body) in rules.OrderBy(r => string.Equals(r.Name, "root", StringComparison.Ordinal) ? 0 : 1))
            text.Append(name).Append(" ::= ").Append(body).Append('\n');
        foreach (var block in raw) text.Append(block).Append('\n');
        return text.ToString();
    }

    // A GBNF literal producing the text as is (JSON syntax: braces, quoted keys, a quoted enum value).
    public static string Literal(string text)
    {
        var escaped = new StringBuilder("\"");
        foreach (var ch in text)
        {
            switch (ch)
            {
                case '\\':
                    escaped.Append("\\\\");
                    break;
                case '"':
                    escaped.Append("\\\"");
                    break;
                case '\n':
                    escaped.Append("\\n");
                    break;
                case '\r':
                    escaped.Append("\\r");
                    break;
                case '\t':
                    escaped.Append("\\t");
                    break;
                default:
                    if (ch < ' ') escaped.Append(CultureInfo.InvariantCulture, $"\\x{(int)ch:x2}");
                    else escaped.Append(ch);
                    break;
            }
        }
        return escaped.Append('"').ToString();
    }

    // A GBNF literal producing text as the content of a JSON string: JSON-escaped, then GBNF-escaped (a name that
    // opens a memory, a fixed phrase inside a string).
    public static string StringLiteral(string text) => Literal(JsonSerializer.Serialize(text, LiteralOptions)[1..^1]);

    private static readonly JsonSerializerOptions LiteralOptions = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private string Unique(string stem)
    {
        if (names.Add(stem)) return stem;
        for (var i = 2; ; i++)
        {
            var candidate = stem + i.ToString(CultureInfo.InvariantCulture);
            if (names.Add(candidate)) return candidate;
        }
    }

    // llama.cpp reads a rule name as letters, digits and hyphens only; any other character ends the grammar.
    private static string Sanitize(string hint)
    {
        var kept = new StringBuilder();
        foreach (var ch in hint)
            kept.Append(char.IsAsciiLetterOrDigit(ch) || ch == '-' ? ch : '-');
        if (kept.Length == 0 || !char.IsAsciiLetter(kept[0])) kept.Insert(0, 'r');
        return kept.ToString();
    }
}

// A rule body built from literals and terms, adjacent literals merged.
internal sealed class GrammarBody
{
    private readonly List<string> parts = [];
    private readonly StringBuilder pending = new();

    public void Literal(string text) => pending.Append(text);

    public void Term(string term)
    {
        Flush();
        parts.Add(term);
    }

    public override string ToString()
    {
        Flush();
        return string.Join(' ', parts);
    }

    private void Flush()
    {
        if (pending.Length == 0) return;
        parts.Add(GrammarWriter.Literal(pending.ToString()));
        pending.Clear();
    }
}
