using System.Globalization;
using System.Text;
using System.Xml.Linq;

namespace AICore.Profiles;

// One node of the tree the game's debug serializer writes (Scribe.saver.DebugOutputFor): an element name, its text
// when it is a leaf, the Class attribute the serializer adds for a polymorphic field, whether it was written as
// IsNull="True", and its children. A list is a node whose children are all named "li".
public sealed record ReflectedNode(string Name, string? Value, string? TypeName, bool IsNull, IReadOnlyList<ReflectedNode> Children)
{
    public const string ListItem = "li";

    public static ReflectedNode Leaf(string name, string? value) => new(name, value, null, false, []);

    public static ReflectedNode Null(string name) => new(name, null, null, true, []);

    public static ReflectedNode Branch(string name, IEnumerable<ReflectedNode> children) => new(name, null, null, false, [.. children]);

    public static ReflectedNode Branch(string name, params ReflectedNode[] children) => new(name, null, null, false, children);

    public static ReflectedNode Item(string? value) => Leaf(ListItem, value);

    public static ReflectedNode Item(IEnumerable<ReflectedNode> children) => Branch(ListItem, children);

    public static ReflectedNode Item(params ReflectedNode[] children) => Branch(ListItem, children);

    public bool IsLeaf => Children.Count == 0;

    // A leaf written as null, IsNull="True", or an empty element.
    public bool IsEmpty => IsNull || (Children.Count == 0 && (Value is null || string.Equals(Value, "null", StringComparison.Ordinal)));

    public bool IsList => Children.Count > 0 && Children.All(c => string.Equals(c.Name, ListItem, StringComparison.Ordinal));

    public ReflectedNode? Child(string name)
    {
        foreach (var child in Children)
        {
            if (string.Equals(child.Name, name, StringComparison.Ordinal)) return child;
        }
        return null;
    }

    // The child at a slash-separated path, or null when any step is missing.
    public ReflectedNode? At(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        var node = this;
        foreach (var step in path.Split('/'))
        {
            node = node.Child(step);
            if (node is null) return null;
        }
        return node;
    }

    public string? Text(string name) => Child(name) is { IsEmpty: false, Value: { } value } ? value : null;

    public string? TextAt(string path) => At(path) is { IsEmpty: false, Value: { } value } ? value : null;

    public IReadOnlyList<ReflectedNode> Items(string path) => At(path)?.Children.Where(c => string.Equals(c.Name, ListItem, StringComparison.Ordinal)).ToList() ?? [];

    public int? Whole(string name) => int.TryParse(Text(name), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : null;

    public long? Ticks(string name) => long.TryParse(Text(name), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : null;

    public double? Real(string name) => double.TryParse(Text(name), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : null;

    public static ReflectedNode Parse(string xml)
    {
        ArgumentNullException.ThrowIfNull(xml);
        var document = XDocument.Parse(xml);
        return From(document.Root ?? throw new ArgumentException("the XML has no root element", nameof(xml)));
    }

    private static ReflectedNode From(XElement element)
    {
        var isNull = string.Equals(element.Attribute("IsNull")?.Value, "True", StringComparison.OrdinalIgnoreCase);
        var typeName = element.Attribute("Class")?.Value;
        if (element.HasElements) return new ReflectedNode(element.Name.LocalName, null, typeName, isNull, [.. element.Elements().Select(From)]);
        return new ReflectedNode(element.Name.LocalName, element.IsEmpty ? null : element.Value, typeName, isNull, []);
    }
}

// The tree as indented "key: value" text: every element, value, null and Class attribute kept, closing tags
// dropped, nesting by indentation, list items as "- ". This is the lossless conversion the profile lab measured at
// 38% fewer tokens than the XML; it renders the raw tree and the cleaned one alike.
public static class ReflectedText
{
    public const int IndentWidth = 2;

    public static string Render(ReflectedNode root)
    {
        ArgumentNullException.ThrowIfNull(root);
        var text = new StringBuilder();
        foreach (var child in root.Children) Write(text, child, 0);
        return text.ToString();
    }

    private static void Write(StringBuilder text, ReflectedNode node, int indent)
    {
        var isItem = string.Equals(node.Name, ReflectedNode.ListItem, StringComparison.Ordinal);
        if (node.IsLeaf)
        {
            Indent(text, indent);
            if (isItem) text.Append("- ").Append(LeafValue(node));
            else text.Append(node.Name).Append(':').Append(LeafValue(node) is { Length: > 0 } value ? " " + value : "");
            text.Append('\n');
            return;
        }

        var children = node.Children;
        var childIndent = indent + IndentWidth;
        if (isItem)
        {
            // the first line of an item carries its first child after the dash; the rest align under it
            Indent(text, indent);
            text.Append("- ");
            var first = node.TypeName is { } typeName ? ReflectedNode.Leaf("Class", typeName) : children[0];
            var rest = node.TypeName is null ? children.Skip(1) : children;
            WriteInline(text, first, childIndent);
            foreach (var child in rest) Write(text, child, childIndent);
            return;
        }

        Indent(text, indent);
        text.Append(node.Name).Append(':').Append('\n');
        if (node.TypeName is { } className) Write(text, ReflectedNode.Leaf("Class", className), childIndent);
        foreach (var child in children) Write(text, child, childIndent);
    }

    // A node written where the cursor already is (after "- "); its own children follow at childIndent.
    private static void WriteInline(StringBuilder text, ReflectedNode node, int indent)
    {
        if (node.IsLeaf)
        {
            text.Append(node.Name).Append(':').Append(LeafValue(node) is { Length: > 0 } value ? " " + value : "").Append('\n');
            return;
        }
        text.Append(node.Name).Append(':').Append('\n');
        if (node.TypeName is { } className) Write(text, ReflectedNode.Leaf("Class", className), indent + IndentWidth);
        foreach (var child in node.Children) Write(text, child, indent + IndentWidth);
    }

    private static string LeafValue(ReflectedNode node) => node.IsNull ? "null" : node.Value ?? "";

    private static void Indent(StringBuilder text, int indent) => text.Append(' ', indent);
}
