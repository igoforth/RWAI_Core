using System.Text.Json;
using System.Text.Json.Serialization;

namespace AICore.Conversations;

// A consequential outcome a conversation decides (CONVERSATION.md 5.4): its kind and the floor below which a yes is
// never offered.
public enum DecisionKind
{
    Romance,
    Proposal,
    Breakup,
    SocialFight,
    ConversionFight,
}

// The rule that keeps a model's decisions near vanilla's odds. The code computes the vanilla prior at trigger time
// and offers only the answers it would accept:
//  - floor: yes only when the prior is at or above the kind's floor;
//  - ceiling: no only when the prior is at or below Ceiling (above it the outcome is yes and the model writes how);
//  - drift guard: over the kind's last Window decisions in this game, with E the sum of their priors and Y the count
//    of yes, while Y >= E + 2*sqrt(E) + 1 a yes is offered only when the prior is GuardPrior or more. That keeps the
//    long-run rate within about two standard deviations of vanilla's without forcing any single answer.
public static class DecisionOdds
{
    public const string Yes = "yes";
    public const string No = "no";
    public const string Void = "void";

    public const float Ceiling = 0.95f;
    public const float GuardPrior = 0.5f;
    public const int Window = 20;

    public static float Floor(DecisionKind kind) => kind switch
    {
        DecisionKind.Romance => 0.05f,
        DecisionKind.Proposal => 0.10f,
        DecisionKind.Breakup => 0.25f,
        DecisionKind.SocialFight => 0.01f,
        DecisionKind.ConversionFight => 0.02f,
        _ => 1f,
    };

    public static string Name(DecisionKind kind) => kind switch
    {
        DecisionKind.Romance => "romance",
        DecisionKind.Proposal => "proposal",
        DecisionKind.Breakup => "breakup",
        DecisionKind.SocialFight => "social_fight",
        DecisionKind.ConversionFight => "conversion_fight",
        _ => kind.ToString(),
    };

    // A breakup has no roll once vanilla picks it; this is how much room the couple has to talk it out: 0.5 at
    // neutral opinion and above, rising to 1 at -100.
    public static float BreakupPrior(float initiatorOpinionOfRecipient)
    {
        var t = Math.Clamp(initiatorOpinionOfRecipient / -100f, 0f, 1f);
        return 0.5f + (0.5f * t);
    }

    // True while the kind's recent yeses run ahead of its priors by the guard's margin.
    public static bool GuardActive(DriftTally tally)
    {
        ArgumentNullException.ThrowIfNull(tally);
        var expected = tally.ExpectedYes;
        return tally.YesCount >= expected + (2 * Math.Sqrt(expected)) + 1;
    }

    // The answers offered for a prior, in the order the grammar lists them; never empty.
    public static IReadOnlyList<string> Allowed(DecisionKind kind, float prior, DriftTally? tally = null)
    {
        var yes = prior >= Floor(kind) && (tally is null || !GuardActive(tally) || prior >= GuardPrior);
        var no = prior <= Ceiling;
        if (yes && no) return [Yes, No];
        return yes ? [Yes] : [No];
    }

    // Whether a yes may be offered at all: what the escalation list asks before it offers a fight.
    public static bool YesOffered(DecisionKind kind, float prior, DriftTally? tally = null) =>
        Allowed(kind, prior, tally).Contains(Yes, StringComparer.Ordinal);
}

// The kind's last decisions, oldest first: each the prior offered and whether the answer was yes. Kept in a state row
// (kind conversation_odds, keyed by the decision kind's name) so a reload keeps the guard's memory.
public sealed record DriftTally(IReadOnlyList<DriftEntry> Entries)
{
    public const string StateKind = "conversation_odds";

    public static DriftTally Empty { get; } = new([]);

    [JsonIgnore]
    public double ExpectedYes => Entries.Sum(e => (double)e.Prior);

    [JsonIgnore]
    public int YesCount => Entries.Count(e => e.Yes);

    // The tally with one more decision, keeping the newest DecisionOdds.Window.
    public DriftTally Add(float prior, bool yes) => new([.. Entries.Append(new DriftEntry(prior, yes)).TakeLast(DecisionOdds.Window)]);

    public string ToJson() => JsonSerializer.Serialize(this, ConversationJsonContext.Default.DriftTally);

    public static DriftTally FromJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return Empty;
        try
        {
            return JsonSerializer.Deserialize(json, ConversationJsonContext.Default.DriftTally) ?? Empty;
        }
        catch (JsonException)
        {
            return Empty;
        }
    }
}

public sealed record DriftEntry(float Prior, bool Yes);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(DriftTally))]
public sealed partial class ConversationJsonContext : JsonSerializerContext;
