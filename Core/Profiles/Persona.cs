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
    // the server's word rule (profiles.py MAX_WORD_CHARS), room for a long word in German or Finnish
    public const int MaxPersonaWord = 24;
    public const int MaxPersonaPhrase = 60;
    public const int MaxOrigin = 600;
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
        // never inside a name placeholder: a text is clipped before its names are replaced, so this only guards
        var open = cut.LastIndexOf(NameTokens.Open);
        if (open >= 0 && cut.LastIndexOf(NameTokens.Close) < open) cut = cut[..open];
        var space = cut.LastIndexOf(' ');
        return (space > max / 2 ? cut[..space] : cut).TrimEnd(' ', ',', ';', ':');
    }

    // How far a rendered part may run past its cap: the cap holds the text as stored, and a name filled in at read
    // time can be longer than the one it replaced ("New Tribe" renamed "The Kinship of the Lake").
    public const int RenameSlack = 48;

    // A rendered part held near its cap: whole while within the cap plus RenameSlack, else cut back to its last
    // sentence end under the cap, or to a whole word when no sentence ends there.
    public static string Fit(string? text, int max)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(max);
        if (string.IsNullOrWhiteSpace(text)) return "";
        var line = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (line.Length <= max + RenameSlack) return line;
        var end = line.LastIndexOfAny(SentenceEnds, max - 1);
        return end >= max / 2 ? line[..(end + 1)] : Clip(line, max);
    }

    private static readonly char[] SentenceEnds = ['.', '!', '?', '。', '！', '？'];

    public static string Key(int pawn) => pawn.ToString(CultureInfo.InvariantCulture);
}

// How the pawn acts and speaks: the invented part of a profile, which the game does not track. Written once by the
// persona job from the origin and the traits and then canon for every later job; a player's edit is a new version
// with Source = Player and changes how the pawn acts from then on, never the origin or the saga already written.
// Temperament, speech and outlook are one word each (the job picks from a closed list, a player writes any word);
// wants, fears and habit one short phrase each. Stances toward other people are not part of it: they change with
// opinion, so a job computes them live.
// Language is the one the six slots were written in (TextLanguage; null for a row written before languages were
// recorded), which a translation changes without touching Source or Tick.
public sealed record Persona(string Temperament, string Speech, string Outlook, string Wants, string Fears, string Habit, ProfileSource Source = ProfileSource.Model, long Tick = 0,
    SupportedLanguage? Language = null)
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

// The pawn's life before the colony: Text is one paragraph woven from its vanilla childhood and adulthood backstories,
// canon, and what the pawn card carries. Childhood and Adulthood are derived from Text by the split job for the Bio
// tab's two backstory rows (Adulthood null for a child, both null until the split answers); a player edits only Text,
// and the split runs again. PartsStale marks parts split from an earlier Text: an edit keeps them showing in the Bio
// tab until the new split is stored. It is never evicted, and a player's edit is a new version with Source = Player.
// A row written before the origin was one paragraph holds only the two parts, and reads with Text as the two joined.
// Language is the one Text was written in and PartsLanguage the one the parts were (TextLanguage; null for a row
// written before languages were recorded): the split runs in its job's language, which may differ from the text's.
public sealed record PawnOrigin(string Text, string? Childhood = null, string? Adulthood = null, ProfileSource Source = ProfileSource.Model, long Tick = 0,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool PartsStale = false,
    SupportedLanguage? Language = null, SupportedLanguage? PartsLanguage = null)
{
    public const string Kind = "origin";

    public static string Key(int pawn) => ProfileText.Key(pawn);

    [JsonIgnore]
    public bool HasParts => !string.IsNullOrWhiteSpace(Childhood) || !string.IsNullOrWhiteSpace(Adulthood);

    // Whether the split job is due: no parts yet, or parts from an earlier text.
    [JsonIgnore]
    public bool NeedsSplit => !HasParts || PartsStale;

    // The player's new text in the language it was typed in, keeping this version's parts (marked stale when there are
    // any) until the split answers.
    public PawnOrigin Edited(string text, long tick, SupportedLanguage language) =>
        this with { Text = text, Source = ProfileSource.Player, Tick = tick, PartsStale = HasParts, Language = language };

    public PawnOrigin Clipped() => this with
    {
        Text = ProfileText.Clip(Text, ProfileLimits.MaxOrigin),
        Childhood = string.IsNullOrWhiteSpace(Childhood) ? null : ProfileText.Clip(Childhood, ProfileLimits.MaxOriginPart),
        Adulthood = string.IsNullOrWhiteSpace(Adulthood) ? null : ProfileText.Clip(Adulthood, ProfileLimits.MaxOriginPart),
    };

    // The part the Bio tab's row for a slot shows, or null to keep the game's text.
    public string? For(bool adulthood)
    {
        var part = adulthood ? Adulthood : Childhood;
        return string.IsNullOrWhiteSpace(part) ? null : part;
    }

    public string ToJson() => JsonSerializer.Serialize(this, ProfileJsonContext.Default.PawnOrigin);

    public static PawnOrigin? FromJson(string json) =>
        ProfileJson.Read(json, ProfileJsonContext.Default.PawnOrigin) is { } origin ? Joined(origin) : null;

    private static PawnOrigin Joined(PawnOrigin origin) => string.IsNullOrWhiteSpace(origin.Text)
        ? origin with { Text = string.Join(' ', new[] { origin.Childhood, origin.Adulthood }.Where(part => !string.IsNullOrWhiteSpace(part))) }
        : origin;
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
[JsonSerializable(typeof(PawnEncounter))]
[JsonSerializable(typeof(NameMigrationMark))]
public sealed partial class ProfileJsonContext : JsonSerializerContext;
