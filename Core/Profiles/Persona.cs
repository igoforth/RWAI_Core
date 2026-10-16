using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace AICore.Profiles;

public enum ProfileSource
{
    Model = 0,
    Player = 1,
}

// The caps every stored part keeps, so a pawn card stays inside its token budget (PawnCard): the model's grammar
// and schema hold the same numbers, and a player's edit is cut to them as it is saved.
public static class ProfileLimits
{
    public const int MaxPersonaWord = 12;
    public const int MaxPersonaPhrase = 60;
    public const int MaxOriginPart = 350;
    public const int MaxSagaEntry = 240;
    public const int MaxNotes = 4000;
}

// Text as a stored part keeps it: one line of trimmed text, cut back to the last whole word under the cap.
public static class ProfileText
{
    public static string Clip(string? text, int max)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(max);
        if (string.IsNullOrWhiteSpace(text)) return "";
        var line = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (line.Length <= max) return line;
        var cut = line[..max];
        var space = cut.LastIndexOf(' ');
        return (space > max / 2 ? cut[..space] : cut).TrimEnd(' ', ',', ';', ':');
    }

    public static string Key(int pawn) => pawn.ToString(CultureInfo.InvariantCulture);
}

// How the pawn acts and speaks: the invented part of a profile, which the game does not track. Written once by the
// persona job from the origin and the traits and then canon for every later job; a player's edit is a new version
// with Source = Player and changes how the pawn acts from then on, never the origin or the saga already written.
// Temperament, speech and outlook are one word each (the job picks from a closed list, a player writes any word);
// wants, fears and habit one short phrase each. Stances toward other people are not part of it: they change with
// opinion, so a job computes them live.
public sealed record Persona(string Temperament, string Speech, string Outlook, string Wants, string Fears, string Habit, ProfileSource Source = ProfileSource.Model, long Tick = 0)
{
    public const string Kind = "persona";

    public static string Key(int pawn) => ProfileText.Key(pawn);

    // Every slot cut to its cap; a slot left empty stays empty.
    public Persona Clipped() => this with
    {
        Temperament = ProfileText.Clip(Temperament, ProfileLimits.MaxPersonaWord),
        Speech = ProfileText.Clip(Speech, ProfileLimits.MaxPersonaWord),
        Outlook = ProfileText.Clip(Outlook, ProfileLimits.MaxPersonaWord),
        Wants = ProfileText.Clip(Wants, ProfileLimits.MaxPersonaPhrase),
        Fears = ProfileText.Clip(Fears, ProfileLimits.MaxPersonaPhrase),
        Habit = ProfileText.Clip(Habit, ProfileLimits.MaxPersonaPhrase),
    };

    public string ToJson() => JsonSerializer.Serialize(this, ProfileJsonContext.Default.Persona);

    public static Persona? FromJson(string json) => ProfileJson.Read(json, ProfileJsonContext.Default.Persona);
}

// The pawn's life before the colony, a retelling of its vanilla childhood and adulthood backstories: Adulthood is
// null for a child, and a pawn born in the colony has its birth in Childhood. Its parts replace the Bio tab's
// backstory tooltips; it is never evicted, and a player's edit is a new version with Source = Player.
public sealed record PawnOrigin(string Childhood, string? Adulthood, ProfileSource Source = ProfileSource.Model, long Tick = 0)
{
    public const string Kind = "origin";

    public static string Key(int pawn) => ProfileText.Key(pawn);

    [JsonIgnore]
    public OriginParts Parts => new(Childhood, Adulthood);

    public PawnOrigin Clipped() => this with
    {
        Childhood = ProfileText.Clip(Childhood, ProfileLimits.MaxOriginPart),
        Adulthood = string.IsNullOrWhiteSpace(Adulthood) ? null : ProfileText.Clip(Adulthood, ProfileLimits.MaxOriginPart),
    };

    // The part the Bio tab's row for a slot shows, or null to keep the game's text.
    public string? For(bool adulthood)
    {
        var part = adulthood ? Adulthood : Childhood;
        return string.IsNullOrWhiteSpace(part) ? null : part;
    }

    public string ToJson() => JsonSerializer.Serialize(this, ProfileJsonContext.Default.PawnOrigin);

    public static PawnOrigin? FromJson(string json) => ProfileJson.Read(json, ProfileJsonContext.Default.PawnOrigin);
}

// Whether the Bio tab shows the game's own backstory text for one pawn instead of its origin (kind "profile_view").
public sealed record ProfileView(bool Vanilla)
{
    public const string Kind = "profile_view";

    public static string Key(int pawn) => ProfileText.Key(pawn);

    public string ToJson() => JsonSerializer.Serialize(this, ProfileJsonContext.Default.ProfileView);

    public static ProfileView? FromJson(string json) => ProfileJson.Read(json, ProfileJsonContext.Default.ProfileView);
}

// Free prose about a pawn (kind "profile", keyed by the pawn id or ColonyKey). No job writes these: the origin and the
// saga hold what the storyteller writes, and a row the player wrote is kept and shown as the player's notes.
public sealed record ProfileRow(string Text, ProfileSource Source, long Tick)
{
    public const string Kind = "profile";
    public const string ColonyKey = "colony";

    public static string Key(int pawn) => ProfileText.Key(pawn);

    public string ToJson() => JsonSerializer.Serialize(this, ProfileJsonContext.Default.ProfileRow);

    public static ProfileRow? FromJson(string json) => ProfileJson.Read(json, ProfileJsonContext.Default.ProfileRow);
}

internal static class ProfileJson
{
    public static T? Read<T>(string json, JsonTypeInfo<T> type) where T : class
    {
        ArgumentNullException.ThrowIfNull(json);
        try
        {
            return JsonSerializer.Deserialize(json, type);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull, UseStringEnumConverter = true)]
[JsonSerializable(typeof(Persona))]
[JsonSerializable(typeof(PawnOrigin))]
[JsonSerializable(typeof(PawnSaga))]
[JsonSerializable(typeof(ProfileView))]
[JsonSerializable(typeof(ProfileRow))]
[JsonSerializable(typeof(ColonySeed))]
public sealed partial class ProfileJsonContext : JsonSerializerContext;
