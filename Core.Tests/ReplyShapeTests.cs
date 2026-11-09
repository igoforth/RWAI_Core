using System.Text.Json.Nodes;
using AICore.Providers;

namespace AICore.Tests;

public class ReplyShapeTests
{
    private static readonly string[] Decoration = ["$schema", "title", "description"];

    private static JsonObject Fixture(string name)
    {
        var node = (JsonObject)JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Schemas", name + ".json")))!;
        foreach (var key in Decoration) _ = node.Remove(key);
        return node;
    }

    private static JsonObject Bare(ReplyShape shape)
    {
        var schema = shape.ToSchema();
        foreach (var key in Decoration) _ = schema.Remove(key);
        return schema;
    }

    public static TheoryData<string, ReplyShape> Fixed => new()
    {
        { "describe_art", FixedShapes.Art },
        { "describe_book", FixedShapes.Book },
        { "write_epitaph", FixedShapes.Epitaph },
        { "write_relic_legend", FixedShapes.RelicLegend },
        { "write_persona", FixedShapes.Persona },
    };

    [Theory]
    [MemberData(nameof(Fixed))]
    public void Each_fixed_shape_emits_its_schema(string name, ReplyShape shape)
    {
        var expected = Fixture(name);
        var actual = Bare(shape);
        Assert.True(JsonNode.DeepEquals(expected, actual), $"{name}:\n{actual.ToJsonString()}\nexpected\n{expected.ToJsonString()}");
    }

    [Fact]
    public void The_schema_root_names_draft_07_first()
    {
        var schema = FixedShapes.Epitaph.ToSchema();
        Assert.Equal("http://json-schema.org/draft-07/schema#", schema["$schema"]!.GetValue<string>());
        Assert.Equal("$schema", schema.First().Key);
    }

    // Every object in the schema names its properties, requires all of them and allows no others.
    private static void AssertClosed(JsonNode? node, string path)
    {
        if (node is not JsonObject schema) return;
        if (schema["type"]?.GetValue<string>() == "object")
        {
            var properties = Assert.IsType<JsonObject>(schema["properties"]);
            Assert.False(schema["additionalProperties"]!.GetValue<bool>(), path);
            var required = Assert.IsType<JsonArray>(schema["required"]).Select(r => r!.GetValue<string>()).Order(StringComparer.Ordinal);
            Assert.Equal(properties.Select(p => p.Key).Order(StringComparer.Ordinal), required);
            foreach (var (key, child) in properties) AssertClosed(child, path + "." + key);
        }
        AssertClosed(schema["items"], path + "[]");
        if (schema["anyOf"] is JsonArray any)
            foreach (var child in any) AssertClosed(child, path + ".anyOf");
    }

    [Theory]
    [MemberData(nameof(Fixed))]
    public void Every_fixed_shape_is_closed(string name, ReplyShape shape)
    {
        AssertClosed(shape.ToSchema(), name);
    }

    [Fact]
    public void Composite_shapes_are_closed_by_construction()
    {
        var shape = ReplyShape.Obj(
            ("events", ReplyShape.Arr(ReplyShape.Obj(("seq", ReplyShape.Const(42)), ("score", ReplyShape.Range(0, 10))), 1, 3)),
            ("retire", ReplyShape.Nullable(ReplyShape.Enum("a", "b"))));
        AssertClosed(shape.ToSchema(), "composite");
    }

    [Fact]
    public void The_grammar_starts_at_root_and_names_the_fields()
    {
        var grammar = FixedShapes.Art.ToGrammar();
        Assert.StartsWith("root ::= ", grammar, StringComparison.Ordinal);
        Assert.Contains("\ntitle ::= ", grammar, StringComparison.Ordinal);
        Assert.Contains("\ndescription ::= ", grammar, StringComparison.Ordinal);
        // the two classes are shared by their text
        Assert.Contains(@"c ::= [^\x00-\x2f\x3a-\x40\x5b-\x60\x7b-\x7f]", grammar, StringComparison.Ordinal);
        Assert.Contains(@"c2 ::= [^""\\\x00-\x1f]", grammar, StringComparison.Ordinal);
        Assert.Equal(2, grammar.Split('\n').Count(line => line.StartsWith("c", StringComparison.Ordinal) && line.Contains("::= [^", StringComparison.Ordinal)));
    }

    private static void AssertParity(ReplyShape shape, string reply, bool fits)
    {
        var grammar = new GbnfGrammar(shape.ToGrammar());
        var schema = shape.ToSchema();
        var error = SchemaCheck.Error(schema, reply);
        Assert.Equal(fits, error is null);
        Assert.Equal(fits, grammar.Accepts(reply));
    }

    [Theory]
    [InlineData("""{"title":"The Fall","description":"A long winter settled over the colony and no one spoke of the dead for a season. The painter remembered all of it and put it here."}""", true)]
    [InlineData("""{"title":"Short","description":"Too short."}""", false)]
    [InlineData("""{"title":":colon first","description":"A long winter settled over the colony and no one spoke of the dead for a season. The painter remembered all of it."}""", false)]
    [InlineData("""{"description":"A long winter settled over the colony and no one spoke of the dead for a season. The painter remembered all of it.","title":"Swapped"}""", false)]
    [InlineData("""{"title":"The Fall","description":"A long winter settled over the colony and no one spoke of the dead for a season. The painter remembered all of it.","extra":1}""", false)]
    public void Art_grammar_and_schema_accept_the_same_replies(string reply, bool fits)
    {
        // the schema accepts a key order the grammar fixes; the one reply that differs only in order is skipped there
        var grammar = new GbnfGrammar(FixedShapes.Art.ToGrammar());
        var fitsSchema = SchemaCheck.Error(FixedShapes.Art.ToSchema(), reply) is null;
        if (reply.StartsWith("{\"description\"", StringComparison.Ordinal))
        {
            Assert.True(fitsSchema);
            Assert.False(grammar.Accepts(reply));
            return;
        }
        Assert.Equal(fits, fitsSchema);
        Assert.Equal(fits, grammar.Accepts(reply));
    }

    [Theory]
    [InlineData("""{"temperament":"wary","speech":"blunt","outlook":"bleak","wants":[{"text":"a quiet room","open":"open"},{"text":"to be left alone at dusk","open":"close"}],"fears":[{"text":"the dark","open":"open"},{"text":"being forgotten","open":"private"},{"text":"raiders","open":"open"}],"habit":{"text":"counts the stars","open":"open"},"secret":"stole the ship's medicine"}""", true)]
    [InlineData("""{"temperament":"two words","speech":"blunt","outlook":"bleak","wants":[{"text":"a quiet room","open":"open"},{"text":"to be left alone","open":"close"}],"fears":[{"text":"the dark","open":"open"},{"text":"being forgotten","open":"private"}],"habit":{"text":"counts the stars","open":"open"},"secret":"stole the medicine"}""", false)]
    [InlineData("""{"temperament":"wary","speech":"blunt","outlook":"bleak","wants":[{"text":"a quiet room","open":"open"}],"fears":[{"text":"the dark","open":"open"},{"text":"being forgotten","open":"private"}],"habit":{"text":"counts the stars","open":"open"},"secret":"stole the medicine"}""", false)]
    [InlineData("""{"temperament":"wary","speech":"blunt","outlook":"bleak","wants":[{"text":"a quiet room","open":"open"},{"text":"to be left alone","open":"loud"}],"fears":[{"text":"the dark","open":"open"},{"text":"being forgotten","open":"private"}],"habit":{"text":"counts the stars","open":"open"},"secret":"stole the medicine"}""", false)]
    [InlineData("""{"temperament":"wary","speech":"blunt","outlook":"bleak","wants":[{"text":"a quiet room","open":"open"},{"text":"to be left alone","open":"close"}],"fears":[{"text":"the dark","open":"open"},{"text":"being forgotten","open":"private"}],"habit":{"text":"counts the stars","open":"open"},"secret":"no"}""", false)]
    public void Persona_grammar_and_schema_accept_the_same_replies(string reply, bool fits) => AssertParity(FixedShapes.Persona, reply, fits);

    [Theory]
    [InlineData("""{"text":"Here lies one who never once looked away from the storm."}""", true)]
    [InlineData("""{"text":"Too short here."}""", false)]
    [InlineData("""{"text":"\"Quoted at the start, which the first-character class refuses outright, you see."}""", false)]
    public void Epitaph_grammar_and_schema_accept_the_same_replies(string reply, bool fits) => AssertParity(FixedShapes.Epitaph, reply, fits);

    private static readonly ReplyShape Composite = ReplyShape.Obj(
        ("events", ReplyShape.Arr(ReplyShape.Obj(("seq", ReplyShape.Const(42)), ("score", ReplyShape.Range(0, 10)), ("decay", ReplyShape.Enum("fleeting", "ordinary"))), 1, 2)),
        ("retire", ReplyShape.Nullable(ReplyShape.Range(-1, 2))),
        ("tag", ReplyShape.Const("done")),
        ("note", ReplyShape.Str(0, 5)));

    [Theory]
    [InlineData("""{"events":[{"seq":42,"score":10,"decay":"fleeting"}],"retire":null,"tag":"done","note":""}""", true)]
    [InlineData("""{"events":[{"seq":42,"score":3,"decay":"ordinary"},{"seq":42,"score":0,"decay":"fleeting"}],"retire":-1,"tag":"done","note":"ok"}""", true)]
    [InlineData("""{"events":[],"retire":null,"tag":"done","note":""}""", false)]
    [InlineData("""{"events":[{"seq":42,"score":11,"decay":"fleeting"}],"retire":null,"tag":"done","note":""}""", false)]
    [InlineData("""{"events":[{"seq":43,"score":1,"decay":"fleeting"}],"retire":null,"tag":"done","note":""}""", false)]
    [InlineData("""{"events":[{"seq":42,"score":1,"decay":"fleeting"}],"retire":3,"tag":"done","note":""}""", false)]
    [InlineData("""{"events":[{"seq":42,"score":1,"decay":"fleeting"}],"retire":null,"tag":"other","note":""}""", false)]
    [InlineData("""{"events":[{"seq":42,"score":1,"decay":"fleeting"}],"retire":null,"tag":"done","note":"toolong"}""", false)]
    [InlineData("""{"events":[{"seq":42,"score":1,"decay":"fleeting"},{"seq":42,"score":1,"decay":"fleeting"},{"seq":42,"score":1,"decay":"fleeting"}],"retire":null,"tag":"done","note":""}""", false)]
    public void Arrays_ranges_constants_and_nullables_agree_between_grammar_and_schema(string reply, bool fits) => AssertParity(Composite, reply, fits);

    [Fact]
    public void A_custom_leaf_carries_its_own_schema_and_rules()
    {
        var schema = new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "string", ["enum"] = new JsonArray("t1", "t2") }, ["maxItems"] = 2 };
        var shape = ReplyShape.Obj(("topics", ReplyShape.Custom(schema, "used ::= ( u ( \",\" u )? )?\nu ::= \"\\\"t1\\\"\" | \"\\\"t2\\\"\"", "used-list")), ("gist", ReplyShape.Str(1, 10)));
        var grammar = shape.ToGrammar();
        Assert.StartsWith("root ::= \"{\\\"topics\\\":\" used-list \",\\\"gist\\\":\" gist \"}\"", grammar, StringComparison.Ordinal);
        Assert.Contains("\nu ::= ", grammar, StringComparison.Ordinal);
        Assert.True(JsonNode.DeepEquals(schema, shape.ToSchema()["properties"]!["topics"]));
    }

    [Fact]
    public void Custom_leaf_grammar_and_schema_accept_the_same_replies()
    {
        var schema = new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "string", ["enum"] = new JsonArray("t1", "t2") }, ["maxItems"] = 2 };
        var rules = "used ::= \"[\" ( u ( \",\" u )? )? \"]\"\nu ::= \"\\\"t1\\\"\" | \"\\\"t2\\\"\"";
        var shape = ReplyShape.Obj(("topics", ReplyShape.Custom(schema, rules, "used")), ("gist", ReplyShape.Str(1, 10)));
        AssertParity(shape, """{"topics":["t1","t2"],"gist":"short"}""", true);
        AssertParity(shape, """{"topics":[],"gist":"short"}""", true);
        AssertParity(shape, """{"topics":["t3"],"gist":"short"}""", false);
        AssertParity(shape, """{"topics":["t1","t2","t1"],"gist":"short"}""", false);
    }

    [Fact]
    public void Literals_are_json_then_gbnf_escaped()
    {
        var shape = ReplyShape.Obj(("a\"b\\c", ReplyShape.Const("x\"y")));
        var grammar = new GbnfGrammar(shape.ToGrammar());
        Assert.True(grammar.Accepts("""{"a\"b\\c":"x\"y"}"""));
        Assert.Null(SchemaCheck.Error(shape.ToSchema(), """{"a\"b\\c":"x\"y"}"""));
    }

    [Fact]
    public void Field_names_become_unique_rule_names_of_letters_digits_and_hyphens()
    {
        var shape = ReplyShape.Obj(("a b", ReplyShape.Str(1, 3)), ("a_b", ReplyShape.Str(1, 3)), ("root", ReplyShape.Str(1, 3)), ("1st", ReplyShape.Enum("x")));
        var grammar = new GbnfGrammar(shape.ToGrammar());
        Assert.Equal("root", grammar.RuleNames.First());
        Assert.Equal(["a-b", "a-b2", "c", "r1st", "root", "root2"], grammar.RuleNames.Order(StringComparer.Ordinal));
        Assert.True(grammar.Accepts("""{"a b":"xy","a_b":"z","root":"q","1st":"x"}"""));
    }

    // llama.cpp refuses a grammar whose rule names hold anything else ("failed to parse grammar"), an underscore included.
    [Fact]
    public void Nested_rules_are_named_with_hyphens()
    {
        var shape = ReplyShape.Obj(
            ("acq.8.fact.0", ReplyShape.Str(1, 9)),
            ("open", ReplyShape.Arr(ReplyShape.Enum("open", "close"), 2, 2)),
            ("retire", ReplyShape.Nullable(ReplyShape.Range(0, 2))));
        var grammar = new GbnfGrammar(shape.ToGrammar());
        Assert.All(grammar.RuleNames, name => Assert.Matches("^[A-Za-z0-9-]+$", name));
        Assert.Contains("open-item", grammar.RuleNames);
        Assert.Contains("retire-value", grammar.RuleNames);
        Assert.Throws<ArgumentException>(() => new GbnfGrammar("root ::= open_item\nopen_item ::= \"x\""));
    }

    [Fact]
    public void Schema_check_names_what_is_wrong()
    {
        var schema = FixedShapes.Epitaph.ToSchema();
        Assert.Contains("not JSON", SchemaCheck.Error(schema, "not json")!, StringComparison.Ordinal);
        Assert.Equal("$ is missing text", SchemaCheck.Error(schema, "{}"));
        Assert.Equal("$ must not have more", SchemaCheck.Error(schema, """{"text":"Here lies one who never once looked away from it.","more":1}"""));
        Assert.StartsWith("$.text does not match", SchemaCheck.Error(schema, """{"text":"x"}""")!, StringComparison.Ordinal);
        Assert.Equal("$.text must be string, not integer", SchemaCheck.Error(schema, """{"text":4}"""));
        Assert.Equal("$ must be object, not array", SchemaCheck.Error(schema, "[]"));
    }
}
