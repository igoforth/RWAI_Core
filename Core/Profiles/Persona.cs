using System.Text.Json;
using System.Text.Json.Serialization;

namespace AICore.Profiles;

// The invented part of a profile: the personality the game does not track, written once by the model under its
// grammar and canon for every later job. Stored as its own state row (kind "persona", keyed by the pawn id) with the
// stances keyed by name only; the bracketed summaries the grammar carries are rebuilt from the digest each time.
public sealed record Persona(
    IReadOnlyList<string> Temperament,
    string Voice,
    IReadOnlyList<string> Values,
    IReadOnlyList<string> Fears,
    IReadOnlyList<string> Desires,
    IReadOnlyList<string> Quirks,
    IReadOnlyDictionary<string, string> Stances)
{
    public const string Kind = "persona";

    public static string Key(int pawn) => pawn.ToString(System.Globalization.CultureInfo.InvariantCulture);

    public string ToJson() => JsonSerializer.Serialize(this, ProfileJsonContext.Default.Persona);

    public static Persona? FromJson(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        try
        {
            return JsonSerializer.Deserialize(json, ProfileJsonContext.Default.Persona);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

public enum ProfileSource
{
    Model = 0,
    Player = 1,
}

// A profile's prose as the ledger holds it: state rows of kind "profile", keyed by the pawn id (or ColonyKey for
// the colony), the latest visible row being the current text and the row's source saying who wrote it. A player's
// edit is a new row with Source = Player, which later refinements treat as authoritative.
public sealed record ProfileRow(string Text, ProfileSource Source, long Tick)
{
    public const string Kind = "profile";
    public const string ColonyKey = "colony";

    public static string Key(int pawn) => pawn.ToString(System.Globalization.CultureInfo.InvariantCulture);

    public string ToJson() => JsonSerializer.Serialize(this, ProfileJsonContext.Default.ProfileRow);

    public static ProfileRow? FromJson(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        try
        {
            return JsonSerializer.Deserialize(json, ProfileJsonContext.Default.ProfileRow);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull, UseStringEnumConverter = true)]
[JsonSerializable(typeof(Persona))]
[JsonSerializable(typeof(ProfileRow))]
[JsonSerializable(typeof(ColonySeed))]
public sealed partial class ProfileJsonContext : JsonSerializerContext;
