using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace AICore.Providers;

// The shape check every reply passes through. A provider that samples under the grammar answers in shape by
// construction, so its reply only has to be JSON; one that samples freely is checked against the schema and, when it
// misses, asked once more with the prompt plus the retry frame carrying the error. A second miss fails the job.
public static class Validation
{
    // The retry frame in English; the mod installs the translated one.
    public static string DefaultRetryFrame(string error) =>
        "Your previous reply did not fit the required shape: " + error + "\nReply once more in exactly the shape asked for, with that corrected.";

    public static Task<StructuredReply> OnceAsync(IProvider provider, StructuredRequest request, Func<string, string> retryFrame, CancellationToken token) =>
        OnceAsync(provider, request, retryFrame, null, token);

    // fault reads a reply that is in shape for what the shape cannot say (a translation that lost a name's marker) and
    // gives what is wrong, or null. A faulted reply is asked for once more with the frame carrying the fault, in shape
    // again; a second fault fails the job.
    public static async Task<StructuredReply> OnceAsync(IProvider provider, StructuredRequest request, Func<string, string> retryFrame, Func<string, string?>? fault, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(retryFrame);
        var reply = await ShapedAsync(provider, request, request.Prompt, retryFrame, token).ConfigureAwait(false);
        if (fault is null || fault(reply.Text) is not { } first) return reply;
        var again = await ShapedAsync(provider, request, request.Prompt + "\n\n" + retryFrame(first), retryFrame, token).ConfigureAwait(false);
        if (fault(again.Text) is { } second)
            throw new StructuredReplyException($"reply to {request.Name} was asked for again and still faulted: {second}");
        return again with { Usage = reply.Usage.Plus(again.Usage) };
    }

    // One reply in the request's shape to the prompt: a constrained provider's checked as JSON, any other's against the
    // schema, asked once more with the retry frame when it misses.
    private static async Task<StructuredReply> ShapedAsync(IProvider provider, StructuredRequest request, string prompt, Func<string, string> retryFrame, CancellationToken token)
    {
        var reply = await provider.CompleteAsync(request, prompt, token).ConfigureAwait(false);
        if (provider.ConstrainsReplies)
        {
            if (ParseError(reply.Text) is { } notJson) throw new StructuredReplyException($"reply to {request.Name} is not JSON: {notJson}");
            return reply;
        }
        var schema = request.Shape.ToSchema();
        if (SchemaCheck.Error(schema, reply.Text) is not { } first) return reply;
        var again = await provider.CompleteAsync(request, prompt + "\n\n" + retryFrame(first), token).ConfigureAwait(false);
        var merged = again with { Usage = reply.Usage.Plus(again.Usage) };
        if (SchemaCheck.Error(schema, again.Text) is { } second)
            throw new StructuredReplyException($"reply did not fit {request.Name} after a retry: {second}");
        return merged;
    }

    private static string? ParseError(string text)
    {
        try
        {
            _ = JsonNode.Parse(text);
            return null;
        }
        catch (JsonException ex)
        {
            return ex.Message;
        }
    }
}

// Checks data against the schema subset the reply shapes use: type, const, enum, anyOf, closed objects, bounded
// arrays, string patterns and lengths, integer ranges. Error returns null when the data fits, else what is wrong
// and where.
public static class SchemaCheck
{
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(2);

    public static string? Error(JsonNode schema, string text)
    {
        ArgumentNullException.ThrowIfNull(schema);
        JsonNode? data;
        try
        {
            data = JsonNode.Parse(text);
        }
        catch (JsonException ex)
        {
            return "reply is not JSON: " + ex.Message;
        }
        return Error(schema, data, "$");
    }

    public static string? Error(JsonNode schema, JsonNode? data, string path)
    {
        ArgumentNullException.ThrowIfNull(schema);
        if (schema is not JsonObject rules) return null;

        if (rules.TryGetPropertyValue("const", out var constant) && !JsonNode.DeepEquals(constant, data))
            return $"{path} must be {ReplyShape.Json(constant)}";
        if (rules.TryGetPropertyValue("enum", out var allowed) && allowed is JsonArray options && !options.Any(option => JsonNode.DeepEquals(option, data)))
            return $"{path} must be one of {ReplyShape.Json(options)}";
        if (rules.TryGetPropertyValue("anyOf", out var any) && any is JsonArray choices)
        {
            var errors = new List<string>();
            foreach (var choice in choices)
            {
                if (choice is null) continue;
                var error = Error(choice, data, path);
                if (error is null) return null;
                errors.Add(error);
            }
            return $"{path} fits none of its forms: {string.Join("; ", errors)}";
        }
        if (rules.TryGetPropertyValue("type", out var type) && TypeError(type, data, path) is { } wrongType) return wrongType;

        return data switch
        {
            JsonObject obj => ObjectError(rules, obj, path),
            JsonArray array => ArrayError(rules, array, path),
            JsonValue value => ValueError(rules, value, path),
            _ => null,
        };
    }

    private static string? TypeError(JsonNode? type, JsonNode? data, string path)
    {
        var names = type is JsonArray several ? several.Select(t => t?.GetValue<string>() ?? "") : [type?.GetValue<string>() ?? ""];
        var actual = Kind(data);
        return names.Any(name => string.Equals(name, actual, StringComparison.Ordinal) || (string.Equals(name, "number", StringComparison.Ordinal) && string.Equals(actual, "integer", StringComparison.Ordinal)))
            ? null
            : $"{path} must be {string.Join(" or ", names)}, not {actual}";
    }

    private static string Kind(JsonNode? data) => data switch
    {
        null => "null",
        JsonObject => "object",
        JsonArray => "array",
        JsonValue value => value.GetValueKind() switch
        {
            JsonValueKind.String => "string",
            JsonValueKind.True or JsonValueKind.False => "boolean",
            JsonValueKind.Number => value.TryGetValue<long>(out _) ? "integer" : "number",
            JsonValueKind.Null => "null",
            _ => "unknown",
        },
        _ => "unknown",
    };

    private static string? ObjectError(JsonObject rules, JsonObject obj, string path)
    {
        var properties = rules["properties"] as JsonObject;
        if (rules.TryGetPropertyValue("required", out var required) && required is JsonArray keys)
        {
            foreach (var key in keys)
            {
                var name = key?.GetValue<string>() ?? "";
                if (!obj.ContainsKey(name)) return $"{path} is missing {name}";
            }
        }
        if (rules.TryGetPropertyValue("additionalProperties", out var additional) && additional is JsonValue flag && flag.GetValueKind() == JsonValueKind.False)
        {
            foreach (var (key, _) in obj)
                if (properties is null || !properties.ContainsKey(key)) return $"{path} must not have {key}";
        }
        if (properties is null) return null;
        foreach (var (key, child) in properties)
        {
            if (child is null || !obj.TryGetPropertyValue(key, out var value)) continue;
            if (Error(child, value, path + "." + key) is { } error) return error;
        }
        return null;
    }

    private static string? ArrayError(JsonObject rules, JsonArray array, string path)
    {
        if (rules["minItems"] is JsonValue min && array.Count < min.GetValue<int>()) return $"{path} must have at least {min.GetValue<int>()} items";
        if (rules["maxItems"] is JsonValue max && array.Count > max.GetValue<int>()) return $"{path} must have at most {max.GetValue<int>()} items";
        if (rules["items"] is not { } item) return null;
        for (var i = 0; i < array.Count; i++)
        {
            if (Error(item, array[i], path + "[" + i.ToString(CultureInfo.InvariantCulture) + "]") is { } error) return error;
        }
        return null;
    }

    private static string? ValueError(JsonObject rules, JsonValue value, string path)
    {
        if (value.GetValueKind() == JsonValueKind.String)
        {
            var text = value.GetValue<string>();
            if (rules["minLength"] is JsonValue minLength && text.Length < minLength.GetValue<int>()) return $"{path} is shorter than {minLength.GetValue<int>()} characters";
            if (rules["maxLength"] is JsonValue maxLength && text.Length > maxLength.GetValue<int>()) return $"{path} is longer than {maxLength.GetValue<int>()} characters";
            if (rules["pattern"] is JsonValue pattern && !Regex.IsMatch(text, pattern.GetValue<string>(), RegexOptions.CultureInvariant, RegexTimeout))
                return $"{path} does not match {pattern.GetValue<string>()}";
            return null;
        }
        if (value.GetValueKind() == JsonValueKind.Number)
        {
            var number = Number(value);
            if (rules["minimum"] is JsonValue minimum && number < Number(minimum)) return $"{path} is below {Number(minimum)}";
            if (rules["maximum"] is JsonValue maximum && number > Number(maximum)) return $"{path} is above {Number(maximum)}";
        }
        return null;
    }

    private static double Number(JsonValue value) => double.Parse(value.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture);
}
