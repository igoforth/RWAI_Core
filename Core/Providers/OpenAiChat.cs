using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AICore.Providers;

// The parts of the OpenAI chat API that llamafile and a server the player runs share: the reply's text and usage,
// a request's error message, and a model listing.
public static class OpenAiChat
{
    public const string Completions = "/v1/chat/completions";
    public const string Models = "/v1/models";

    public static HttpContent Body(JsonObject body)
    {
        ArgumentNullException.ThrowIfNull(body);
        return new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
    }

    // The reply's text: a tool call's arguments when the reply made one, else the message content.
    public static string Text(JsonNode? data)
    {
        if (data is not JsonObject root || root["choices"] is not JsonArray { Count: > 0 } choices || choices[0] is not JsonObject first)
            throw new ProviderException("the reply carries no choices", ProviderErrorCodes.Empty);
        var message = first["message"] as JsonObject;
        if (message?["tool_calls"] is JsonArray { Count: > 0 } calls && calls[0] is JsonObject call)
            return (call["function"] as JsonObject)?["arguments"]?.GetValue<string>() ?? "";
        var content = message?["content"];
        if (content is null) throw new ProviderException("the reply carries no text", ProviderErrorCodes.Empty);
        return content.GetValue<string>().Trim();
    }

    public static Usage UsageOf(JsonNode? data)
    {
        var usage = (data as JsonObject)?["usage"] as JsonObject;
        var details = usage?["prompt_tokens_details"] as JsonObject;
        return new Usage(Long(usage?["prompt_tokens"]), Long(usage?["completion_tokens"]), Long(details?["cached_tokens"]));
    }

    // The models a listing names: data[].id with data[].name as the display name when present.
    public static IReadOnlyList<ProviderModelWire> ListedModels(JsonNode? data)
    {
        var listed = (data as JsonObject)?["data"] ?? data;
        if (listed is not JsonArray entries) return [];
        var models = new List<ProviderModelWire>();
        foreach (var entry in entries)
        {
            if (entry is not JsonObject model || model["id"] is not JsonValue id) continue;
            var slug = id.ToString();
            if (slug.Length == 0) continue;
            models.Add(new ProviderModelWire(slug, model["name"]?.ToString() is { Length: > 0 } name ? name : slug));
        }
        return models;
    }

    // What an error response says, in at most 200 characters.
    public static string ErrorMessage(string body)
    {
        ArgumentNullException.ThrowIfNull(body);
        try
        {
            var data = JsonNode.Parse(body);
            var error = (data as JsonObject)?["error"];
            var text = error is JsonObject details ? details["message"]?.ToString() ?? details.ToJsonString() : error?.ToString() ?? data?.ToJsonString() ?? "";
            return text.Length > 200 ? text[..200] : text;
        }
        catch (JsonException)
        {
            return body.Length > 200 ? body[..200] : body;
        }
    }

    public static JsonNode? Parse(string body)
    {
        try
        {
            return JsonNode.Parse(body);
        }
        catch (JsonException ex)
        {
            throw new ProviderException("the reply is not JSON", ex, ProviderErrorCodes.BadReply);
        }
    }

    private static long? Long(JsonNode? node) => node is JsonValue value && value.TryGetValue<long>(out var number) ? number : null;
}
