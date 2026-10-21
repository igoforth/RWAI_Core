using System.Text.RegularExpressions;
using AICore.Ledger;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace AICore.Profiles;

// The game's side of name placeholders (NameTokens). Refresh, from the scheduled task table and on the game thread,
// takes the current names of the player's faction, its settlements and every pawn the game holds, alive or dead (on the
// new-game screen too, where the starting pawns are the game's temporary pawns), into an immutable NameDirectory that
// any thread renders stored text with (the Bio and Profile tabs each frame, the bridge on its own thread, a job's
// names param on a worker); a rename shows within one refresh. A pawn the game
// discarded is not in it, and its placeholders render with the name they stored. The rest builds the names one job
// had, on the game thread: the pawn first, then the colony, its settlements, the pawn's relatives, the people its
// input named and the placeholders its stored input held. A pawn without a name of its own (Named) is never a name:
// the directory keeps it as a label, and no job tokenizes it.
public static partial class GameNames
{
    private static volatile NameDirectory directory = NameDirectory.Empty;

    public static NameDirectory Directory => directory;

    public static void Refresh()
    {
        if ((Current.ProgramState != ProgramState.Playing && !StartingStories.Configuring) || Find.World is null)
        {
            directory = NameDirectory.Empty;
            return;
        }
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        var labels = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var name in Colony()) names[name.Key] = name.Name;
        foreach (var pawn in PawnsFinder.AllMapsWorldAndTemporary_AliveOrDead)
        {
            if (Named(pawn))
            {
                foreach (var name in Of(pawn)) names[name.Key] = name.Name;
            }
            else if (pawn.LabelShort is { Length: > 0 } label)
            {
                labels[NameKeys.Pawn(pawn.thingIDNumber)] = label;
                labels[NameKeys.PawnFull(pawn.thingIDNumber)] = label;
            }
        }
        directory = new NameDirectory(names, labels);
    }

    public static string Render(string text) => directory.Render(text);

    public static PawnOrigin? Render(PawnOrigin? origin) => origin is null ? null : StoredNames.Map(origin, directory.Render);

    public static Persona? Render(Persona? persona) => persona is null ? null : StoredNames.Map(persona, directory.Render);

    public static PawnSaga? Render(PawnSaga? saga) => saga is null ? null : StoredNames.Map(saga, directory.Render);

    // A pawn's own names: the short one and the full one. A pawn without a name of its own (Named) has none.
    public static IEnumerable<NamedText> Of(Pawn pawn)
    {
        ArgumentNullException.ThrowIfNull(pawn);
        return Named(pawn) ? NameKeys.ForPawn(pawn.thingIDNumber, pawn.Name.ToStringShort, pawn.Name.ToStringFull) : [];
    }

    // Whether the pawn has a name of its own: an animal nobody named has none, and neither has a pawn whose name is
    // only its kind's label. Such a label is a word of the game's language, which a job may carry into another one.
    public static bool Named(Pawn pawn)
    {
        ArgumentNullException.ThrowIfNull(pawn);
        return pawn.Name is { } name && !string.IsNullOrWhiteSpace(name.ToStringShort)
            && !string.Equals(name.ToStringShort, pawn.KindLabel, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(name.ToStringShort, pawn.def?.label, StringComparison.OrdinalIgnoreCase);
    }

    // The player's faction and each of its settlements. With unnamed, also the faction's name before the player named
    // it (the faction def's label, "New Tribe"), which the game does not keep otherwise: the migration catches text
    // written before a rename that way.
    public static IEnumerable<NamedText> Colony(bool unnamed = false)
    {
        if (Faction.OfPlayerSilentFail is not { } player) yield break;
        yield return new NamedText(NameKeys.Colony, player.Name);
        if (unnamed && player.def?.LabelCap.ToString() is { Length: > 0 } label && !string.Equals(label, player.Name, StringComparison.Ordinal))
            yield return new NamedText(NameKeys.Colony, label);
        foreach (var settlement in Find.WorldObjects?.Settlements ?? [])
        {
            if (settlement.Faction == player && !string.IsNullOrWhiteSpace(settlement.Name))
                yield return new NamedText(NameKeys.Settlement(settlement.ID), settlement.Name);
        }
    }

    // The pawn's names, the colony's and its relatives': what every job about the pawn knows.
    public static IEnumerable<NamedText> About(Pawn pawn, bool unnamed = false)
    {
        ArgumentNullException.ThrowIfNull(pawn);
        return Of(pawn).Concat(Colony(unnamed)).Concat((pawn.relations?.RelatedPawns ?? []).SelectMany(Of));
    }

    // The names one job had: the pawn (found by id; the directory's names when the game no longer holds it), the colony,
    // the pawn's relatives, the people its input named (as named there and as named now) and the placeholders its stored
    // input held (likewise).
    public static NameSet ForJob(int pawn, IEnumerable<NamedText> people, IEnumerable<NamedText> placeholders, bool unnamed = false)
    {
        ArgumentNullException.ThrowIfNull(people);
        ArgumentNullException.ThrowIfNull(placeholders);
        var names = new List<NamedText>();
        if (PawnLookup.Find(pawn) is { } subject) names.AddRange(About(subject, unnamed));
        else
        {
            names.AddRange(NamesNow(pawn));
            names.AddRange(Colony(unnamed));
        }
        foreach (var person in people)
        {
            if (Unnamed(person.Key)) continue;
            names.Add(person);
            if (NameKeys.PawnOf(person.Key) is { } id) names.AddRange(NamesNow(id));
        }
        names.AddRange(directory.Known(placeholders));
        return new NameSet(names);
    }

    // The people a draft names, by the id in their load id ("Thing_Human419").
    public static IEnumerable<NamedText> People(CleanPawn clean)
    {
        ArgumentNullException.ThrowIfNull(clean);
        return clean.People.SelectMany(person =>
            ThingId().Match(person.LoadId) is { Success: true } match && int.TryParse(match.Value, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var id)
                ? NameKeys.ForPawn(id, person.ShortName, person.Name)
                : []);
    }

    // A pawn key the game knows as unnamed now: one the directory holds as a label, or a pawn it holds without a name.
    private static bool Unnamed(string key) =>
        directory.IsLabel(key) || (NameKeys.PawnOf(key) is { } id && PawnLookup.Find(id) is { } pawn && !Named(pawn));

    private static IEnumerable<NamedText> NamesNow(int pawn)
    {
        if (directory.Resolve(NameKeys.Pawn(pawn)) is { } shortName) yield return new NamedText(NameKeys.Pawn(pawn), shortName);
        if (directory.Resolve(NameKeys.PawnFull(pawn)) is { } fullName) yield return new NamedText(NameKeys.PawnFull(pawn), fullName);
    }

    [GeneratedRegex(@"\d+$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
    private static partial Regex ThingId();
}
