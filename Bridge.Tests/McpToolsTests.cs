using RimBridgeServer.Sdk;

namespace AICore.Bridge.Tests;

public class McpToolsTests
{
    [Theory]
    [InlineData("System.String", "string")]
    [InlineData("System.Int32", "integer")]
    [InlineData("System.Int64", "integer")]
    [InlineData("System.UInt32", "integer")]
    [InlineData("System.Boolean", "boolean")]
    [InlineData("System.Double", "number")]
    [InlineData("System.Nullable`1[[System.Int32, System.Private.CoreLib, Version=10.0.0.0, Culture=neutral, PublicKeyToken=7cec85d7bea7798e]]", "integer")]
    [InlineData("System.String[]", "array")]
    [InlineData("System.Collections.Generic.List`1[[System.String, System.Private.CoreLib]]", "array")]
    [InlineData("RimWorld.SomeEnum", null)]
    public void Clr_types_map_to_json_schema_types(string clrType, string? jsonType) => Assert.Equal(jsonType, McpTools.JsonType(clrType));

    [Fact]
    public void A_descriptor_lists_under_its_alias_with_title_summary_and_parameters()
    {
        var descriptor = new RimBridgeToolDescriptor
        {
            Id = "extension.global/global/rwai-bridge/rwai-bridge-tools/list-events",
            Title = "",
            Summary = "Events",
            Aliases = ["rwai/list_events"],
            Parameters =
            [
                new RimBridgeToolParameter { Name = "pawn", ParameterType = "System.Int32", Description = "A pawn", Required = false, DefaultValue = 0 },
                new RimBridgeToolParameter { Name = "kind", ParameterType = "System.String", Description = "", Required = true },
            ],
        };

        var tool = McpTools.From(descriptor);
        var schema = McpTools.InputSchema(tool.Parameters);

        Assert.Equal(("rwai/list_events", "rwai/list_events", "Events"), (tool.BridgeName, tool.Title, tool.Description));
        Assert.Equal("integer", (string)schema["properties"]!["pawn"]!["type"]!);
        Assert.Equal(0, (int)schema["properties"]!["pawn"]!["default"]!);
        Assert.Equal("A pawn", (string)schema["properties"]!["pawn"]!["description"]!);
        Assert.Null(schema["properties"]!["kind"]!["description"]);
        Assert.Equal(["kind"], schema["required"]!.AsArray().Select(r => (string)r!));
    }

    [Fact]
    public void A_descriptor_without_an_alias_lists_under_its_id()
    {
        var tool = McpTools.From(new RimBridgeToolDescriptor { Id = "core/x", Title = "X" });

        Assert.Equal("core/x", tool.BridgeName);
        Assert.False(McpTools.InputSchema(tool.Parameters).ContainsKey("required"));
    }

    [Fact]
    public void Names_are_made_safe_and_unique()
    {
        static McpToolInfo Tool(string name) => new(name, name, "", []);

        var named = McpTools.Name([Tool("rwai/get_memory"), Tool("rwai.get_memory"), Tool("rwai_get_memory"), Tool("a b-c")]);

        Assert.Equal(["rwai_get_memory", "rwai_get_memory_2", "rwai_get_memory_3", "a_b-c"], named.Select(n => n.McpName));
        Assert.Equal("tool", McpTools.SafeName(""));
    }
}
