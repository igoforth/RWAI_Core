using System.Text;
using System.Text.Json;

namespace AICore.Profiles;

// The kind of place a pawn was first met: the colony's home map, another faction's settlement, a quest site, a camp,
// a temporary map made for an incident on the road (an ambush, a caravan meeting), an orbital or space map, a pocket
// map, any other map, a caravan on the world map, or nowhere on a map (a trade ship's goods).
public enum EncounterPlace
{
    Home,
    Settlement,
    Site,
    Camp,
    TemporaryMap,
    Space,
    PocketMap,
    Map,
    Caravan,
    World,
}

// What brought the meeting about: an incident or a quest whose scope was open when the game showed the pawn, the
// colony's founding (a starting colonist), or nothing the mod could see (the pawn's faction and kind stand in).
public enum EncounterCause
{
    Unknown,
    Incident,
    Quest,
    Start,
}

public static class EncounterLimits
{
    // A letter's text as the row keeps it; the opening names what happened.
    public const int MaxLetter = 300;

    public const int MaxLabel = 80;

    // A sighting outside every scope this soon after an incident's scope closed still belongs to it. The incidents that
    // show their pawns after TryExecute returns do it while the game stands still: a caravan meeting's dialog (trade or
    // attack, paused), a caravan ambush's map (a queued long event).
    public const int LingerTicks = 60;
}

public sealed record EncounterWhere(EncounterPlace Place, string? Label = null, string? Faction = null, string? Biome = null, int? Tile = null);

// Def is the incident's or quest script's def name, Label the player-facing name (the incident's label, the quest's
// title, the scenario's name), Faction the incident's faction, Strategy and Arrival a raid's, and the letter the first
// one the scope sent (a quest without a letter keeps its description there).
public sealed record EncounterHow(
    EncounterCause Cause,
    string? Def = null,
    string? Label = null,
    string? Faction = null,
    string? Strategy = null,
    string? Arrival = null,
    string? LetterLabel = null,
    string? Letter = null)
{
    public static EncounterHow Unknown { get; } = new(EncounterCause.Unknown);
}

// Where and how the player first met a pawn (kind "encounter", keyed by the pawn id), written once when the game first
// shows the pawn; the origin job closes with it. PawnFaction and PawnKind are the pawn's own at that moment, which
// stand in for the how when no scope was open. Text fields hold name placeholders like every stored text (NameTokens).
public sealed record PawnEncounter(EncounterWhere Where, EncounterHow How, string? PawnFaction, string? PawnKind, long Tick)
{
    public const string Kind = "encounter";

    public static string Key(int pawn) => ProfileText.Key(pawn);

    public PawnEncounter Clipped() => this with
    {
        Where = Where with { Label = Short(Where.Label), Faction = Short(Where.Faction), Biome = Short(Where.Biome) },
        How = How with
        {
            Label = Short(How.Label),
            Faction = Short(How.Faction),
            Strategy = Short(How.Strategy),
            Arrival = Short(How.Arrival),
            LetterLabel = Short(How.LetterLabel),
            Letter = Optional(How.Letter, EncounterLimits.MaxLetter),
        },
        PawnFaction = Short(PawnFaction),
        PawnKind = Short(PawnKind),
    };

    // The compact line the origin job takes: "where: ...; how: ...; letter: ...". Render it after its placeholders are
    // filled in (StoredNames.Map).
    public string Render()
    {
        var text = new StringBuilder();
        text.Append("where: ").Append(RenderWhere(Where));
        text.Append("; how: ").Append(RenderHow());
        if (How.Letter is { Length: > 0 } letter)
        {
            text.Append("; letter: ");
            if (How.LetterLabel is { Length: > 0 } label) text.Append(label).Append(": ");
            text.Append(letter);
        }
        return text.ToString();
    }

    private static string RenderWhere(EncounterWhere where)
    {
        var text = new StringBuilder(where.Place switch
        {
            EncounterPlace.Home => "the colony's home",
            EncounterPlace.Settlement => "a settlement",
            EncounterPlace.Site => "a site",
            EncounterPlace.Camp => "a camp",
            EncounterPlace.TemporaryMap => "a stop on the road, where the colony's caravan was met",
            EncounterPlace.Space => "an orbital map",
            EncounterPlace.PocketMap => "a pocket map",
            EncounterPlace.Map => "a map",
            EncounterPlace.Caravan => "a caravan on the road",
            _ => "away from any map",
        });
        if (where.Label is { Length: > 0 } label) text.Append(", ").Append(label);
        if (where.Faction is { Length: > 0 } faction && where.Place != EncounterPlace.Home) text.Append(", of ").Append(faction);
        if (where.Biome is { Length: > 0 } biome) text.Append(" (").Append(biome).Append(')');
        return text.ToString();
    }

    private string RenderHow()
    {
        var text = new StringBuilder();
        switch (How.Cause)
        {
            case EncounterCause.Start:
                text.Append("one of the colony's founders");
                if (How.Label is { Length: > 0 } scenario) text.Append(", scenario ").Append(scenario);
                return text.ToString();
            case EncounterCause.Incident:
                text.Append(How.Label ?? How.Def ?? "an incident");
                if (How.Faction is { Length: > 0 } faction) text.Append(", by ").Append(faction);
                var raid = new[] { How.Strategy, How.Arrival }.Where(part => !string.IsNullOrEmpty(part)).ToList();
                if (raid.Count > 0) text.Append(" (").AppendJoin(", ", raid).Append(')');
                break;
            case EncounterCause.Quest:
                text.Append("the quest ").Append(How.Label ?? How.Def ?? "");
                if (How.Faction is { Length: > 0 } asker) text.Append(", of ").Append(asker);
                break;
            default:
                text.Append("met");
                break;
        }
        text.Append(", as ").Append(PawnKind is { Length: > 0 } kind ? Article(kind) : "a stranger");
        text.Append(PawnFaction is { Length: > 0 } own ? " of " + own : " without a faction");
        return text.ToString();
    }

    private static string Article(string noun) => "aeiouAEIOU".Contains(noun[0], StringComparison.Ordinal) ? "an " + noun : "a " + noun;

    private static string? Short(string? text) => Optional(text, EncounterLimits.MaxLabel);

    private static string? Optional(string? text, int max) => ProfileText.Clip(text, max) is { Length: > 0 } clipped ? clipped : null;

    public string ToJson() => JsonSerializer.Serialize(this, ProfileJsonContext.Default.PawnEncounter);

    public static PawnEncounter? FromJson(string json) => ProfileJson.Read(json, ProfileJsonContext.Default.PawnEncounter);

    // The founders' encounter, from what the new game said about itself.
    public static PawnEncounter Founder(ColonySeed seed, EncounterWhere where, string? pawnFaction, string? pawnKind, long tick)
    {
        ArgumentNullException.ThrowIfNull(seed);
        ArgumentNullException.ThrowIfNull(where);
        var opening = new[] { seed.StartDialog, seed.Summary, seed.Description }.FirstOrDefault(text => !string.IsNullOrWhiteSpace(text));
        return new PawnEncounter(where, new EncounterHow(EncounterCause.Start, Label: seed.Scenario, Letter: opening), pawnFaction, pawnKind, tick).Clipped();
    }
}

// One pawn the game showed the player, as read at that moment.
public sealed record EncounterSighting(int Pawn, EncounterWhere Where, string? PawnFaction, string? PawnKind, long Tick)
{
    public PawnEncounter With(EncounterHow how) => new PawnEncounter(Where, how, PawnFaction, PawnKind, Tick).Clipped();
}

// The scopes a first sighting can belong to, innermost last: an incident (IncidentWorker.TryExecute) or a quest's
// signal (Quest.Notify_SignalReceived), each opened in a prefix and closed in a finalizer. The game shows an incident's
// pawns inside its scope (Notify_PawnsSeenByPlayer runs inside TryExecuteWorker, before the incident sends its letter),
// so a sighting is held by the innermost frame and completed when the frame closes, with the first letter the frame
// received by then. A closed frame's how lingers for EncounterLimits.LingerTicks for the sightings that come after
// TryExecute returns while the game stands still. Context is the caller's (the game objects the how is read from).
// Frames are reused, so opening one costs no allocation. Game thread only.
public sealed class EncounterFrames
{
    private sealed class Frame
    {
        public object? Context;
        public string? LetterLabel;
        public string? Letter;
        public bool HasLetter;
        public readonly List<EncounterSighting> Seen = [];
    }

    // What a frame held when it closed.
    public sealed record Closed(object? Context, string? LetterLabel, string? Letter, IReadOnlyList<EncounterSighting> Seen)
    {
        public bool Touched => Letter is not null || LetterLabel is not null || Seen.Count > 0;
    }

    private readonly List<Frame> frames = [];
    private int depth;
    private EncounterHow? lingering;
    private long lingeringTick;

    public int Depth => depth;

    public object? Innermost => depth == 0 ? null : frames[depth - 1].Context;

    public void Push(object? context)
    {
        if (depth == frames.Count) frames.Add(new Frame());
        var frame = frames[depth++];
        frame.Context = context;
        frame.LetterLabel = null;
        frame.Letter = null;
        frame.HasLetter = false;
        frame.Seen.Clear();
    }

    // The innermost frame, which the caller completes with the how read from its context; null when none is open.
    public Closed? Pop()
    {
        if (depth == 0) return null;
        var frame = frames[--depth];
        var closed = new Closed(frame.Context, frame.LetterLabel, frame.Letter, frame.Seen.Count == 0 ? [] : [.. frame.Seen]);
        frame.Context = null;
        frame.Seen.Clear();
        return closed;
    }

    // The innermost frame keeps the first letter it is sent.
    public void Letter(string? label, string? text)
    {
        if (depth == 0) return;
        var frame = frames[depth - 1];
        if (frame.HasLetter) return;
        frame.HasLetter = true;
        frame.LetterLabel = label;
        frame.Letter = text;
    }

    // Holds the sighting in the innermost frame; false when no frame is open.
    public bool Hold(EncounterSighting sighting)
    {
        ArgumentNullException.ThrowIfNull(sighting);
        if (depth == 0) return false;
        var seen = frames[depth - 1].Seen;
        if (!seen.Exists(s => s.Pawn == sighting.Pawn)) seen.Add(sighting);
        return true;
    }

    public void Linger(EncounterHow how, long tick)
    {
        ArgumentNullException.ThrowIfNull(how);
        lingering = how;
        lingeringTick = tick;
    }

    // The last closed scope's how, while a sighting outside every frame comes within EncounterLimits.LingerTicks of it.
    public EncounterHow? Lingering(long tick) =>
        lingering is not null && depth == 0 && tick >= lingeringTick && tick - lingeringTick <= EncounterLimits.LingerTicks ? lingering : null;

    public void Clear()
    {
        for (var i = 0; i < depth; i++) frames[i].Seen.Clear();
        depth = 0;
        lingering = null;
    }
}
