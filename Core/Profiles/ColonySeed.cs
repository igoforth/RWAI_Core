using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AICore.Profiles;

// What a new game already says about itself, read once from Game.FinalizeInit when the game started from the
// scenario entry: the scenario's own name, summary and description, its full information text (the description
// followed by every visible part's summary), the game-start dialog the player reads on the first frame, and what
// PostGameStart knows (storyteller and difficulty, the player faction, the settlement, biome and season, the starting
// colonists). The first colony profile is a rewrite of this text; it is stored under its own state kind so the job
// that writes it can run later, since the season and the starting roster are not recoverable from a loaded game.
public sealed record ColonySeed(
    string Scenario,
    string Summary,
    string Description,
    string FullInformation,
    string? StartDialog,
    string Storyteller,
    string Difficulty,
    string Faction,
    string? Settlement,
    string Biome,
    string Season,
    IReadOnlyList<string> Colonists,
    long Tick)
{
    public const string Kind = "colony_seed";
    public const string Key = "colony";

    public string ToJson() => JsonSerializer.Serialize(this, ProfileJsonContext.Default.ColonySeed);

    public static ColonySeed? FromJson(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        try
        {
            return JsonSerializer.Deserialize(json, ProfileJsonContext.Default.ColonySeed);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // The seed as the text block the chronicle's first entry will be rewritten from.
    public string Render()
    {
        var text = new StringBuilder();
        text.Append("Scenario: ").Append(Scenario).Append('\n');
        if (Summary.Length > 0) text.Append("Summary: ").Append(Summary).Append('\n');
        text.Append(FullInformation.Length > 0 ? FullInformation : Description).Append('\n');
        if (StartDialog is { Length: > 0 } dialog) text.Append("Opening: ").Append(dialog).Append('\n');
        text.Append("Storyteller: ").Append(Storyteller).Append(", ").Append(Difficulty).Append('\n');
        text.Append("Faction: ").Append(Faction);
        if (Settlement is { Length: > 0 } settlement) text.Append(", settled at ").Append(settlement);
        text.Append('\n');
        text.Append("Land: ").Append(Biome).Append(", arrived in ").Append(Season).Append('\n');
        if (Colonists.Count > 0) text.Append("Starting colonists: ").AppendJoin(", ", Colonists).Append('\n');
        return text.ToString();
    }
}

