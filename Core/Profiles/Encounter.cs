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
// colony's founding (a starting colonist), the colony making the pawn (Created: built, printed or grown there, never
// met; ColonyBeginnings), or nothing the mod could see (the pawn's faction and kind stand in).
public enum EncounterCause
{
    Unknown,
    Incident,
    Quest,
    Start,
    Created,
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

    // A fresh colonist that appears outside every scope counts as made by the colony (ColonyBeginnings) only when no
    // incident or quest scope closed within this many ticks (an in-game hour): a joiner the game spawns without
    // showing it (a wanderer) is swept a few seconds after its incident, past LingerTicks, and must not read as made.
    public const int MadeQuietTicks = 2_500;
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

    // The compact line the origin job takes: "where: ...; how: ...; letter: ...", in the words of phrases (English
    // when null). Render it after its placeholders are filled in (StoredNames.Map).
    public string Render(EncounterPhrases? phrases = null)
    {
        var p = phrases ?? EncounterPhrases.English;
        var where = RenderWhere(Where, p);
        var how = RenderHow(p);
        if (How.Letter is not { Length: > 0 } letter) return TextFrame.Format(p.Line, where, how);
        var told = How.LetterLabel is { Length: > 0 } label ? TextFrame.Format(p.LetterTitled, label, letter) : letter;
        return TextFrame.Format(p.LineWithLetter, where, how, told);
    }

    private static string RenderWhere(EncounterWhere where, EncounterPhrases p)
    {
        var text = where.Place switch
        {
            EncounterPlace.Home => p.Home,
            EncounterPlace.Settlement => p.Settlement,
            EncounterPlace.Site => p.Site,
            EncounterPlace.Camp => p.Camp,
            EncounterPlace.TemporaryMap => p.TemporaryMap,
            EncounterPlace.Space => p.Space,
            EncounterPlace.PocketMap => p.PocketMap,
            EncounterPlace.Map => p.Map,
            EncounterPlace.Caravan => p.Caravan,
            _ => p.World,
        };
        if (where.Label is { Length: > 0 } label) text = TextFrame.Format(p.PlaceLabel, text, label);
        if (where.Faction is { Length: > 0 } faction && where.Place != EncounterPlace.Home) text = TextFrame.Format(p.PlaceFaction, text, faction);
        if (where.Biome is { Length: > 0 } biome) text = TextFrame.Format(p.PlaceBiome, text, biome);
        return text;
    }

    private string RenderHow(EncounterPhrases p)
    {
        string text;
        switch (How.Cause)
        {
            case EncounterCause.Start:
                return How.Label is { Length: > 0 } scenario ? TextFrame.Format(p.FounderScenario, scenario) : p.Founder;
            case EncounterCause.Incident:
                text = How.Label ?? How.Def ?? p.AnIncident;
                if (How.Faction is { Length: > 0 } faction) text = TextFrame.Format(p.IncidentBy, text, faction);
                var raid = new[] { How.Strategy, How.Arrival }.Where(part => !string.IsNullOrEmpty(part)).ToList();
                if (raid.Count > 0) text = TextFrame.Format(p.IncidentDetails, text, string.Join(p.ListSeparator, raid));
                break;
            case EncounterCause.Created:
                text = p.Made;
                break;
            case EncounterCause.Quest:
                var quest = How.Label ?? How.Def ?? "";
                text = How.Faction is { Length: > 0 } asker ? TextFrame.Format(p.QuestOf, quest, asker) : TextFrame.Format(p.Quest, quest);
                break;
            default:
                text = p.Met;
                break;
        }
        var kind = PawnKind is { Length: > 0 } k ? p.Article(k) : null;
        var own = PawnFaction is { Length: > 0 } f ? f : null;
        return (kind, own) switch
        {
            ({ } named, { } of) => TextFrame.Format(p.AsKindOf, text, named, of),
            ({ } named, null) => TextFrame.Format(p.AsKind, text, named),
            (null, { } of) => TextFrame.Format(p.AsStrangerOf, text, of),
            _ => TextFrame.Format(p.AsStranger, text),
        };
    }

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

    // Whether a frame is open, or one closed within the window before tick.
    public bool Busy(long tick, long window) => depth > 0 || (lingering is not null && tick >= lingeringTick && tick - lingeringTick <= window);

    public void Clear()
    {
        for (var i = 0; i < depth; i++) frames[i].Seen.Clear();
        depth = 0;
        lingering = null;
    }
}

// The encounter line's words in the game's language (PawnEncounter.Render): AICore fills one from its RWAI_Encounter*
// keys and the defaults are the English ones. Line frames the place ({0}) and the how ({1}), LineWithLetter adds the
// letter ({2}), which LetterTitled gives as its title ({0}) and text ({1}). A place word is extended by PlaceLabel
// (the place's name, {1}), PlaceFaction (its faction, {1}) and PlaceBiome (its biome, {1}), each with the place so far
// as {0}. The how is one of Founder, FounderScenario ({0} the scenario), an incident's label (AnIncident when it has
// none) extended by IncidentBy ({1} its faction) and IncidentDetails ({1} a raid's strategy and arrival), Quest or
// QuestOf ({0} the quest, {1} who asked), Made (the colony made the pawn) or Met, then one of the As frames adds who the pawn was ({0} the how so far,
// {1} the pawn's kind with Article, {2} or {1} its faction). Article is as on DraftPhrases: the English rule, which
// AICore turns off for a language whose frames carry their own articles.
public sealed record EncounterPhrases
{
    public static EncounterPhrases English { get; } = new();

    public Func<string, string> Article { get; init; } = DraftPhrases.EnglishArticle;

    public string ListSeparator { get; init; } = ", ";
    public string Line { get; init; } = "where: {0}; how: {1}";
    public string LineWithLetter { get; init; } = "where: {0}; how: {1}; letter: {2}";
    public string LetterTitled { get; init; } = "{0}: {1}";
    public string Home { get; init; } = "the colony's home";
    public string Settlement { get; init; } = "a settlement";
    public string Site { get; init; } = "a site";
    public string Camp { get; init; } = "a camp";
    public string TemporaryMap { get; init; } = "a stop on the road, where the colony's caravan was met";
    public string Space { get; init; } = "an orbital map";
    public string PocketMap { get; init; } = "a pocket map";
    public string Map { get; init; } = "a map";
    public string Caravan { get; init; } = "a caravan on the road";
    public string World { get; init; } = "away from any map";
    public string PlaceLabel { get; init; } = "{0}, {1}";
    public string PlaceFaction { get; init; } = "{0}, of {1}";
    public string PlaceBiome { get; init; } = "{0} ({1})";
    public string Founder { get; init; } = "one of the colony's founders";
    public string FounderScenario { get; init; } = "one of the colony's founders, scenario {0}";
    public string AnIncident { get; init; } = "an incident";
    public string IncidentBy { get; init; } = "{0}, by {1}";
    public string IncidentDetails { get; init; } = "{0} ({1})";
    public string Quest { get; init; } = "the quest {0}";
    public string QuestOf { get; init; } = "the quest {0}, of {1}";
    public string Met { get; init; } = "met";
    public string Made { get; init; } = "made in the colony, not met";
    public string AsKindOf { get; init; } = "{0}, as {1} of {2}";
    public string AsKind { get; init; } = "{0}, as {1} without a faction";
    public string AsStrangerOf { get; init; } = "{0}, as a stranger of {1}";
    public string AsStranger { get; init; } = "{0}, as a stranger without a faction";
}
