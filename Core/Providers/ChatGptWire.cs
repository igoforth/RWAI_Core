using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace AICore.Providers;

// The Responses API as the plan route speaks it: the event stream's output items and usage, the error bodies and
// what they mean, Retry-After, and the account's model listing.
public static class ChatGptWire
{
    public const string ApiBase = "https://api.openai.com/v1";
    public const string ResponsesUrl = ApiBase + "/responses";
    public const string ModelsUrl = ApiBase + "/models";
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(1);
    // a request the route refused because it does not know the model (or the plan does not offer it): kept narrow, so
    // a refused parameter is never read as this
    private static readonly HashSet<string> ModelRefusedCodes = new(StringComparer.Ordinal) { "model_not_found" };
    private static readonly Regex ModelRefusedText = new(@"\bmodel\b[^.]*\b(?:does not exist|not found|is not available)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, RegexTimeout);
    // response headers worth keeping for diagnostics: rate-limit and plan-usage families (retry-after too: a
    // throttle's wait is read from it)
    private static readonly string[] HeaderPrefixes = ["x-ratelimit", "x-codex", "x-request-id", "openai-", "retry-after"];

    // The codes and recoveries of developers.openai.com/siwc/token-sharing-open-source/errors-and-recovery.
    public const string UsageLimitCode = "subscription_sharing_usage_limit_exceeded";
    public const string UnsupportedCapabilityCode = "subscription_sharing_unsupported_capability";

    // 503s the page says to meet with bounded backoff, credentials kept; still failing after the retries, they are the
    // provider's Unavailable limit until a request succeeds.
    public static IReadOnlySet<string> UnavailableCodes { get; } = new HashSet<string>(StringComparer.Ordinal) { "subscription_sharing_usage_unavailable", "subscription_sharing_user_unavailable" };

    // A 401 on inference that means the access token is no longer accepted: refresh once, then ask for a sign-in.
    public static IReadOnlySet<string> SignInAgainCodes { get; } = new HashSet<string>(StringComparer.Ordinal) { "subscription_sharing_invalid_user" };

    // 403: the signed permission context does not authorize the operation; the request fails once with the code and
    // the account is kept.
    public static IReadOnlySet<string> GrantCodes { get; } = new HashSet<string>(StringComparer.Ordinal) { "chatpass_v2_scope_not_authorized", "chatpass_v2_invalid_authorization_context" };

    // The parsed error of a non-200 answer: OpenAI's code and message (with the param named), or a bare {"detail":
    // ...} from direct admission, which is diagnostic text and never a code.
    public static (string Code, string Message) ErrorOf(string body, int status)
    {
        ArgumentNullException.ThrowIfNull(body);
        JsonNode? parsed = null;
        try
        {
            if (body.Length > 0) parsed = JsonNode.Parse(body);
        }
        catch (JsonException)
        {
            parsed = null;
        }
        var root = parsed as JsonObject;
        var code = "";
        var message = "";
        if (root?["error"] is JsonObject error)
        {
            code = ChatGptAuth.Text(error["code"]);
            message = ChatGptAuth.Text(error["message"]);
            var param = ChatGptAuth.Text(error["param"]);
            if (param.Length > 0) message = $"{message} (param {param})";
        }
        else if (root is not null)
        {
            message = ChatGptAuth.Text(root["detail"]);
        }
        return (code, message.Length > 0 ? message : $"HTTP {status.ToString(CultureInfo.InvariantCulture)}");
    }

    // The route does not know the model, or the plan does not offer it (a 400 or 404 naming it).
    public static bool ModelRefused(ProviderException error)
    {
        ArgumentNullException.ThrowIfNull(error);
        if (error.HttpStatus is not (400 or 404)) return false;
        return ModelRefusedCodes.Contains(error.Code) || ModelRefusedText.IsMatch(error.Message);
    }

    // A failure worth asking again after a wait: the 503 codes the SIWC page says to back off from, a bare 503 from
    // direct admission, and a 429 that is not the plan's usage limit (a throttle, not a limit state).
    public static bool Transient(ProviderException error)
    {
        ArgumentNullException.ThrowIfNull(error);
        if (UnavailableCodes.Contains(error.Code)) return true;
        if (string.Equals(error.Code, UsageLimitCode, StringComparison.Ordinal) || GrantCodes.Contains(error.Code)) return false;
        return error.HttpStatus == 429 || (error.HttpStatus == 503 && error.Code.Length == 0);
    }

    // Retry-After in seconds, as a number or an HTTP date; null when absent or unreadable.
    public static TimeSpan? RetryAfter(IReadOnlyDictionary<string, string> headers, DateTimeOffset? now = null)
    {
        ArgumentNullException.ThrowIfNull(headers);
        var value = headers.FirstOrDefault(pair => string.Equals(pair.Key, "retry-after", StringComparison.OrdinalIgnoreCase)).Value;
        if (value is null) return null;
        if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds)) return TimeSpan.FromSeconds(Math.Max(0, seconds));
        if (DateTimeOffset.TryParseExact(value, "r", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var when)
            || DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out when))
        {
            var wait = when - (now ?? DateTimeOffset.UtcNow);
            return wait > TimeSpan.Zero ? wait : TimeSpan.Zero;
        }
        return null;
    }

    // The headers kept from a response, by name regardless of case.
    public static IReadOnlyDictionary<string, string> KeptHeaders(IEnumerable<KeyValuePair<string, IEnumerable<string>>> headers)
    {
        ArgumentNullException.ThrowIfNull(headers);
        var kept = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, values) in headers)
        {
            if (HeaderPrefixes.Any(prefix => name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))) kept[name] = string.Join(", ", values);
        }
        return kept;
    }

    // The stream's server-sent events as parsed JSON objects, in order.
    public static IAsyncEnumerable<JsonObject> EventsAsync(TextReader reader, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(reader);
        return ReadEventsAsync(reader, token);
    }

    private static async IAsyncEnumerable<JsonObject> ReadEventsAsync(TextReader reader, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken token)
    {
        var data = new List<string>();
        while (await reader.ReadLineAsync(token).ConfigureAwait(false) is { } line)
        {
            if (line.Length == 0)
            {
                if (data.Count > 0 && ParseEvent(data) is { } complete) yield return complete;
                data.Clear();
                continue;
            }
            if (line.StartsWith("data:", StringComparison.Ordinal)) data.Add(line[5..].TrimStart());
        }
        if (data.Count > 0 && ParseEvent(data) is { } last) yield return last;
    }

    private static JsonObject? ParseEvent(List<string> data)
    {
        try
        {
            return JsonNode.Parse(string.Join('\n', data)) as JsonObject;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // The reply's text: the first tool call's arguments or the first message's output_text; a reasoning item is
    // the model's thinking, not the reply, and is passed over.
    public static string OutputText(IReadOnlyList<JsonObject> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        foreach (var item in items)
        {
            var kind = ChatGptAuth.Text(item["type"]);
            if (string.Equals(kind, "function_call", StringComparison.Ordinal)) return ChatGptAuth.Text(item["arguments"]);
            if (!string.Equals(kind, "message", StringComparison.Ordinal)) continue;
            foreach (var part in (item["content"] as JsonArray)?.OfType<JsonObject>() ?? [])
            {
                var partKind = ChatGptAuth.Text(part["type"]);
                if (string.Equals(partKind, "refusal", StringComparison.Ordinal))
                    throw new ProviderException($"ChatGPT refused: {ChatGptAuth.Text(part["refusal"])}", "refusal");
                if (string.Equals(partKind, "output_text", StringComparison.Ordinal)) return ChatGptAuth.Text(part["text"]);
            }
        }
        throw new ProviderException("reply carries no output", ProviderErrorCodes.Empty);
    }

    // The token counts: the top-level fields when the route sends them, else the sum of the per-item attribution the
    // plan route reports (usage.attribution.items).
    public static Usage UsageOf(JsonObject completed)
    {
        ArgumentNullException.ThrowIfNull(completed);
        var usage = completed["usage"] as JsonObject;
        var input = Long(usage?["input_tokens"]);
        var output = Long(usage?["output_tokens"]);
        if (input is not null || output is not null)
            return new Usage(input, output, Long((usage?["input_tokens_details"] as JsonObject)?["cached_tokens"]), Long((usage?["output_tokens_details"] as JsonObject)?["reasoning_tokens"]));
        if ((usage?["attribution"] as JsonObject)?["items"] is not JsonObject attributed || attributed.Count == 0) return Usage.None;
        long inputs = 0, outputs = 0, cached = 0;
        foreach (var (_, entry) in attributed)
        {
            if (entry is not JsonObject item) continue;
            inputs += Long(item["input_tokens"]) ?? 0;
            outputs += Long(item["output_tokens"]) ?? 0;
            cached += Long(item["cached_tokens"]) ?? 0;
        }
        return new Usage(inputs, outputs, cached);
    }

    // The models a listing names for a picker: models[] or data[], visibility "list" (or unsaid), slug or id with
    // display_name.
    public static IReadOnlyList<(string Slug, string Name)> ListedModels(string body)
    {
        ArgumentNullException.ThrowIfNull(body);
        JsonNode? parsed;
        try
        {
            parsed = JsonNode.Parse(body);
        }
        catch (JsonException)
        {
            return [];
        }
        var root = parsed as JsonObject;
        var listed = root?["models"] as JsonArray ?? root?["data"] as JsonArray;
        if (listed is null) return [];
        var models = new List<(string, string)>();
        foreach (var entry in listed.OfType<JsonObject>())
        {
            var visibility = entry["visibility"] is { } flag ? ChatGptAuth.Text(flag) : "list";
            if (!string.Equals(visibility, "list", StringComparison.Ordinal)) continue;
            var slug = ChatGptAuth.Text(entry["slug"]) is { Length: > 0 } named ? named : ChatGptAuth.Text(entry["id"]);
            if (slug.Length == 0) continue;
            var display = ChatGptAuth.Text(entry["display_name"]);
            models.Add((slug, display.Length > 0 ? display : slug));
        }
        return models;
    }

    private static long? Long(JsonNode? node) => node is JsonValue value && value.TryGetValue<long>(out var number) ? number : null;
}

// The output items as the stream delivers them, by output index: a finished item from response.output_item.done,
// or, for an item the stream never finished that way, the text from response.output_text.done or the arguments from
// response.function_call_arguments.done.
public sealed class StreamedOutput
{
    private readonly SortedDictionary<int, JsonObject> done = [];
    private readonly SortedDictionary<int, string> texts = [];
    private readonly SortedDictionary<int, string> arguments = [];

    public void Take(JsonObject @event)
    {
        ArgumentNullException.ThrowIfNull(@event);
        if (@event["output_index"] is not JsonValue indexValue || !indexValue.TryGetValue<int>(out var index)) return;
        switch (ChatGptAuth.Text(@event["type"]))
        {
            case "response.output_item.done" when @event["item"] is JsonObject item:
                done[index] = item;
                break;
            case "response.output_text.done" when @event["text"] is JsonValue text && text.TryGetValue<string>(out var spoken):
                texts[index] = spoken;
                break;
            case "response.function_call_arguments.done" when @event["arguments"] is JsonValue args && args.TryGetValue<string>(out var called):
                arguments[index] = called;
                break;
            default:
                break;
        }
    }

    public IReadOnlyList<JsonObject> Items()
    {
        var indexes = new SortedSet<int>(done.Keys.Concat(texts.Keys).Concat(arguments.Keys));
        var items = new List<JsonObject>();
        foreach (var index in indexes)
        {
            if (done.TryGetValue(index, out var finished)) items.Add((JsonObject)finished.DeepClone());
            else if (arguments.TryGetValue(index, out var called)) items.Add(new JsonObject { ["type"] = "function_call", ["arguments"] = called });
            else items.Add(new JsonObject { ["type"] = "message", ["content"] = new JsonArray(new JsonObject { ["type"] = "output_text", ["text"] = texts[index] }) });
        }
        return items;
    }
}

// A request setting the route may refuse per model: Param is its place in the body, Word what a refusal of it names,
// Ladder its values from least to most.
public sealed record ChatGptOption(string Param, string Word, IReadOnlyList<string> Ladder)
{
    public static ChatGptOption Effort { get; } = new("reasoning.effort", "reasoning", Efforts.EffortLadder);

    public static ChatGptOption Verbosity { get; } = new("text.verbosity", "verbosity", Efforts.VerbosityLadder);

    // Whether a 400 refused this setting (its value, or the setting itself).
    public bool RefusedBy(ProviderException error)
    {
        ArgumentNullException.ThrowIfNull(error);
        return error.HttpStatus == 400 && error.Message.Contains(Word, StringComparison.Ordinal);
    }
}

// What each model takes of one ChatGptOption, learnt from its refusals for the rest of the process: the values it
// names as supported, the values it refused when it named none, or that it takes the setting not at all (a model that
// does not reason refuses every effort). A request asks for the nearest value the model takes, a tie going to the
// higher (nearer the model's own default).
public sealed class OptionMemory(ChatGptOption option)
{
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(1);
    // "Unsupported value: 'minimal' is not supported with the 'gpt-6-luna' model. Supported values are: 'none', 'low',
    // 'medium', 'high', 'xhigh', and 'max'." (the plan route, 2026-10-21)
    private static readonly Regex SupportedValues = new(@"Supported values are:?(?<rest>.*)", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, RegexTimeout);
    private static readonly Regex Quoted = new(@"'(?<value>[^']+)'", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, RegexTimeout);
    private readonly Lock gate = new();
    private readonly Dictionary<string, IReadOnlyList<string>> supported = new(StringComparer.Ordinal);
    private readonly Dictionary<string, HashSet<string>> refused = new(StringComparer.Ordinal);
    private readonly HashSet<string> none = new(StringComparer.Ordinal);

    public ChatGptOption Option { get; } = option;

    // The value to ask the model with for the one wanted; null leaves the setting out.
    public string? Value(string model, string? wanted)
    {
        ArgumentNullException.ThrowIfNull(model);
        lock (gate) return ValueLocked(model, wanted);
    }

    private string? ValueLocked(string model, string? wanted)
    {
        if (wanted is null || none.Contains(model)) return null;
        var ladder = Option.Ladder;
        var refusedHere = refused.TryGetValue(model, out var set) ? set : [];
        var at = ladder.IndexOf(wanted);
        if (at < 0) return refusedHere.Contains(wanted) ? null : wanted;
        var allowed = (supported.TryGetValue(model, out var listed) ? listed : ladder).Where(value => !refusedHere.Contains(value));
        string? best = null;
        var bestDistance = (int.MaxValue, 0);
        foreach (var value in allowed)
        {
            var index = ladder.IndexOf(value);
            var distance = (Math.Abs(index - at), index >= at ? 0 : 1);
            if (best is null || distance.CompareTo(bestDistance) < 0)
            {
                best = value;
                bestDistance = distance;
            }
        }
        return best;
    }

    // Learn from a refusal of sent; returns what the model is asked with next (null: without the setting).
    public string? Refuse(string model, string sent, ProviderException error)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(sent);
        ArgumentNullException.ThrowIfNull(error);
        var text = error.Message;
        var listed = SupportedValues.Match(text);
        var named = listed.Success ? Quoted.Matches(listed.Groups["rest"].Value).Select(m => m.Groups["value"].Value).Where(value => Option.Ladder.Contains(value, StringComparer.Ordinal)).ToArray() : [];
        lock (gate)
        {
            if (named.Length > 0 && !named.Contains(sent, StringComparer.Ordinal)) supported[model] = named;
            else if (text.Contains("Unsupported parameter", StringComparison.Ordinal) || string.Equals(error.Code, "unsupported_parameter", StringComparison.Ordinal)) _ = none.Add(model);
            else
            {
                if (!refused.TryGetValue(model, out var set)) refused[model] = set = new HashSet<string>(StringComparer.Ordinal);
                _ = set.Add(sent);
            }
            var after = ValueLocked(model, sent);
            if (string.Equals(after, sent, StringComparison.Ordinal))
            {
                _ = none.Add(model);
                after = null;
            }
            return after;
        }
    }
}

internal static class ListExtensions
{
    public static int IndexOf(this IReadOnlyList<string> list, string value)
    {
        for (var i = 0; i < list.Count; i++)
            if (string.Equals(list[i], value, StringComparison.Ordinal)) return i;
        return -1;
    }
}
