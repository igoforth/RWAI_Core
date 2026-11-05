using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace AICore.Providers;

// One claude -p run for one structured reply: the command line (the prompt goes on stdin, not here), with every
// built-in tool removed, no MCP server, no settings file, nothing persisted, nobody to ask, the job's effort, the
// tier below as the fallback model for an overloaded or unavailable model, and a turn cap.
public static class ClaudeCodeCommand
{
    // the answer is one turn; the CLI's structured-output tool call and one re-prompt on a schema miss are turns too
    public const int MaxTurns = 3;

    // the CLI's --effort values, least first; a job's effort below them asks for the least
    public static IReadOnlyList<string> Efforts { get; } = ["low", "medium", "high", "xhigh", "max"];

    // the empty system prompt would hand the CLI's default (agentic) prompt to a job that wants a plain completion
    public const string DefaultInstructions = "Answer the request below. Reply only through the structured output.";

    // The --effort this request runs at: its job's, the least the CLI takes when the job asks for less (Claude Code
    // cannot turn thinking off), the default for a job not listed.
    public static string EffortFor(string requestName)
    {
        var wanted = AICore.Providers.Efforts.ClaudeEffort(requestName);
        return Efforts.Contains(wanted, StringComparer.Ordinal) ? wanted : Efforts[0];
    }

    // Fallback is the alias the CLI answers with when model is overloaded or not available (its --fallback-model).
    public static IReadOnlyList<string> Build(StructuredRequest request, string model, string fallback = "")
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(fallback);
        var schema = request.Shape.ToSchema();
        _ = schema.Remove("$schema");
        var command = new List<string>
        {
            "-p",
            "--output-format", "json",
            "--json-schema", schema.ToJsonString(),
            "--tools", "",
            "--disallowedTools", "mcp__*",
            "--strict-mcp-config",
            "--setting-sources", "",
            "--max-turns", MaxTurns.ToString(CultureInfo.InvariantCulture),
            "--no-session-persistence",
            "--permission-mode", "dontAsk",
            "--permission-prompts", "none",
            "--effort", EffortFor(request.Name),
            "--system-prompt", request.Instructions.Length > 0 ? request.Instructions : DefaultInstructions,
        };
        if (model.Length > 0 && fallback.Length > 0 && !string.Equals(fallback, model, StringComparison.Ordinal)) command.AddRange(["--fallback-model", fallback]);
        if (model.Length > 0) command.AddRange(["--model", model]);
        return command;
    }
}

// The --output-format json result line, the fields the provider reads.
public sealed record ClaudeEnvelope(
    string Subtype,
    bool IsError,
    string Result,
    JsonNode? StructuredOutput,
    Usage Usage,
    double? CostUsd,
    string Model,
    IReadOnlyList<string> Errors,
    int? ApiErrorStatus,
    int NumTurns,
    int DurationMs,
    int ApiMs)
{
    // The last JSON object line on stdout with type "result" (the CLI prints one; anything before it is noise).
    public static ClaudeEnvelope Parse(string stdout)
    {
        ArgumentNullException.ThrowIfNull(stdout);
        JsonObject? data = null;
        foreach (var raw in stdout.Split('\n').Reverse())
        {
            var line = raw.Trim();
            if (!line.StartsWith('{')) continue;
            try
            {
                if (JsonNode.Parse(line) is JsonObject parsed && string.Equals(ClaudeCodeDiscovery.Text(parsed["type"]), "result", StringComparison.Ordinal))
                {
                    data = parsed;
                    break;
                }
            }
            catch (JsonException)
            {
                // not the result line
            }
        }
        if (data is null) throw new ProviderException($"claude printed no result: '{ClaudeCodeDiscovery.Clip(stdout.Trim(), 200)}'", ProviderErrorCodes.BadReply);
        var usage = data["usage"] as JsonObject;
        var models = data["modelUsage"] as JsonObject;
        var errors = data["errors"] switch
        {
            JsonArray list => list.Select(e => e?.ToString() ?? "").ToList(),
            null => [],
            var other => [other.ToString()],
        };
        var cached = Count(usage, "cache_read_input_tokens");
        return new ClaudeEnvelope(
            ClaudeCodeDiscovery.Text(data["subtype"]) ?? "",
            data["is_error"] is JsonValue flag && flag.GetValueKind() == JsonValueKind.True,
            ClaudeCodeDiscovery.Text(data["result"]) ?? "",
            data["structured_output"],
            new Usage(
                Count(usage, "input_tokens") + Count(usage, "cache_creation_input_tokens") + cached,
                usage?["output_tokens"] is JsonValue output && output.TryGetValue<long>(out var outputTokens) ? outputTokens : null,
                usage?["cache_read_input_tokens"] is JsonValue read && read.TryGetValue<long>(out var readTokens) ? readTokens : null),
            data["total_cost_usd"] is JsonValue cost && cost.TryGetValue<double>(out var usd) ? usd : null,
            models?.FirstOrDefault().Key ?? "",
            errors,
            data["api_error_status"] is JsonValue status && status.TryGetValue<int>(out var code) ? code : null,
            Int(data, "num_turns"),
            Int(data, "duration_ms"),
            Int(data, "duration_api_ms"));
    }

    private static long Count(JsonObject? usage, string key) => usage?[key] is JsonValue value && value.TryGetValue<long>(out var count) ? count : 0;

    private static int Int(JsonObject data, string key) => data[key] is JsonValue value && value.TryGetValue<int>(out var number) ? number : 0;

    // The reply text: the structured output re-serialized, else the result (the validator judges it).
    public string Text => StructuredOutput is { } output ? output.ToJsonString() : Result;
}

// What an envelope or a failed run means for the provider's status.
public enum ClaudeOutcome
{
    // the plan's window is used up
    Limit,
    // the CLI wants a sign-in
    Login,
    Unavailable,
    // another Claude Code process holds the shared refresh lock (or left it behind): the login is fine and the
    // request was never sent; transient, never a sign-in (the text says "login" and "sign in again")
    RefreshBusy,
    // the plan does not include the model asked for: never a sign-in (the text says "/login"), the tier steps down
    ModelRefused,
    Error,
}

public static class ClaudeOutcomes
{
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(2);
    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture;
    // what the result's text says when the plan's window is used up (the exact wording is the CLI's; matched loosely)
    private static readonly Regex LimitPattern = new(@"rate.?limit|usage limit|limit (?:reached|exceeded)|out of (?:extra )?usage|\b429\b", Options, RegexTimeout);
    private static readonly Regex LoginPattern = new(@"not logged in|\blog ?in\b|authentication|invalid api key|\b401\b|unauthorized", Options, RegexTimeout);
    private static readonly Regex UnavailablePattern = new(@"overloaded|\b5\d\d\b|unavailable|ECONN|ENOTFOUND|network", Options, RegexTimeout);
    private static readonly Regex RefreshBusyPattern = new("another Claude Code process is refreshing|exited mid-refresh", Options, RegexTimeout);
    private static readonly Regex ModelRefusedPattern = new("is not available with the Claude|issue with the selected model", Options, RegexTimeout);

    public static ClaudeOutcome Classify(string text, int? apiErrorStatus)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (RefreshBusyPattern.IsMatch(text)) return ClaudeOutcome.RefreshBusy;
        if (ModelRefusedPattern.IsMatch(text)) return ClaudeOutcome.ModelRefused;
        if (apiErrorStatus == 429 || LimitPattern.IsMatch(text)) return ClaudeOutcome.Limit;
        if (apiErrorStatus is 401 or 403 || LoginPattern.IsMatch(text)) return ClaudeOutcome.Login;
        if ((apiErrorStatus ?? 0) >= 500 || UnavailablePattern.IsMatch(text)) return ClaudeOutcome.Unavailable;
        return ClaudeOutcome.Error;
    }

    // The error code a failed request carries.
    public static string Code(ClaudeOutcome outcome) => outcome switch
    {
        ClaudeOutcome.Limit => "limit",
        ClaudeOutcome.Login => "login",
        ClaudeOutcome.Unavailable => ProviderErrorCodes.Unavailable,
        ClaudeOutcome.RefreshBusy => "refresh_busy",
        ClaudeOutcome.ModelRefused => "model_refused",
        ClaudeOutcome.Error => "error",
        _ => throw new ArgumentOutOfRangeException(nameof(outcome), outcome, null),
    };
}
