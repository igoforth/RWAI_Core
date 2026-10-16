using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using RimBridgeServer.Sdk;

namespace AICore.Bridge;

// How a bridge tool reads as an MCP tool: its name made safe for clients that allow only letters, digits, '_'
// and '-' ("rwai/get_memory" lists as "rwai_get_memory", a clash gets a numeric suffix) and its parameters as a
// JSON Schema object built from their CLR types.
public static class McpTools
{
    public static McpToolInfo From(RimBridgeToolDescriptor descriptor)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        var name = descriptor.Aliases.FirstOrDefault(a => !string.IsNullOrWhiteSpace(a)) ?? descriptor.Id;
        return new McpToolInfo(
            name,
            string.IsNullOrWhiteSpace(descriptor.Title) ? name : descriptor.Title,
            descriptor.Summary ?? "",
            [.. descriptor.Parameters.Select(p => new McpToolParameter(p.Name, p.ParameterType ?? "", p.Description ?? "", p.Required, p.DefaultValue))]);
    }

    // Each tool with its MCP name, in the host's order; names are unique.
    public static IReadOnlyList<(string McpName, McpToolInfo Tool)> Name(IEnumerable<McpToolInfo> tools)
    {
        ArgumentNullException.ThrowIfNull(tools);
        var used = new HashSet<string>(StringComparer.Ordinal);
        List<(string, McpToolInfo)> named = [];
        foreach (var tool in tools)
        {
            var baseName = SafeName(tool.BridgeName);
            var name = baseName;
            for (var n = 2; !used.Add(name); n++) name = baseName + "_" + n.ToString(CultureInfo.InvariantCulture);
            named.Add((name, tool));
        }
        return named;
    }

    public static string SafeName(string bridgeName)
    {
        ArgumentNullException.ThrowIfNull(bridgeName);
        var builder = new StringBuilder(bridgeName.Length);
        foreach (var c in bridgeName) _ = builder.Append(char.IsAsciiLetterOrDigit(c) || c is '_' or '-' ? c : '_');
        return builder.Length == 0 ? "tool" : builder.ToString();
    }

    public static JsonObject Definition(string mcpName, McpToolInfo tool)
    {
        ArgumentNullException.ThrowIfNull(tool);
        return new JsonObject
        {
            ["name"] = mcpName,
            ["title"] = tool.Title,
            ["description"] = tool.Description,
            ["inputSchema"] = InputSchema(tool.Parameters),
        };
    }

    public static JsonObject InputSchema(IEnumerable<McpToolParameter> parameters)
    {
        ArgumentNullException.ThrowIfNull(parameters);
        var properties = new JsonObject();
        var required = new JsonArray();
        foreach (var parameter in parameters)
        {
            var property = new JsonObject();
            var type = JsonType(parameter.ClrType);
            if (type is not null) property["type"] = type;
            if (type is "array") property["items"] = new JsonObject();
            if (parameter.Description.Length > 0) property["description"] = parameter.Description;
            if (DefaultValue(parameter.DefaultValue) is { } value) property["default"] = value;
            properties[parameter.Name] = property;
            if (parameter.Required) required.Add(parameter.Name);
        }
        var schema = new JsonObject { ["type"] = "object", ["properties"] = properties };
        if (required.Count > 0) schema["required"] = required;
        return schema;
    }

    // The JSON Schema type of a CLR type name as the bridge reports it (Type.FullName); null leaves it open.
    public static string? JsonType(string clrType)
    {
        ArgumentNullException.ThrowIfNull(clrType);
        var name = NullableInner(clrType);
        if (name.EndsWith("[]", StringComparison.Ordinal) || name.StartsWith("System.Collections.Generic.List`1", StringComparison.Ordinal)
            || name.StartsWith("System.Collections.Generic.IReadOnlyList`1", StringComparison.Ordinal)
            || name.StartsWith("System.Collections.Generic.IEnumerable`1", StringComparison.Ordinal))
        {
            return "array";
        }
        return name switch
        {
            "System.String" or "System.Char" or "System.Guid" or "System.DateTime" or "System.DateTimeOffset" or "System.TimeSpan" => "string",
            "System.Boolean" => "boolean",
            "System.Byte" or "System.SByte" or "System.Int16" or "System.UInt16" or "System.Int32" or "System.UInt32" or "System.Int64" or "System.UInt64" => "integer",
            "System.Single" or "System.Double" or "System.Decimal" => "number",
            _ => null,
        };
    }

    // "System.Nullable`1[[System.Int32, System.Private.CoreLib, ...]]" is "System.Int32".
    private static string NullableInner(string clrType)
    {
        const string prefix = "System.Nullable`1[[";
        if (!clrType.StartsWith(prefix, StringComparison.Ordinal)) return clrType;
        var inner = clrType[prefix.Length..];
        var comma = inner.IndexOf(',', StringComparison.Ordinal);
        return comma < 0 ? inner.TrimEnd(']') : inner[..comma];
    }

    private static JsonNode? DefaultValue(object? value) => value switch
    {
        null or DBNull => null,
        string text => text,
        bool flag => flag,
        int number => number,
        long number => number,
        uint number => number,
        double number => number,
        float number => number,
        decimal number => number,
        Enum member => member.ToString(),
        _ => null,
    };
}
