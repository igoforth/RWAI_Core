using System.Diagnostics;
using AICore.Profiles;
using Verse;

namespace AICore.Profiles;

// A pawn as the profile jobs will read it: the game's own serialized XML (Scribe.saver.DebugOutputFor, which runs
// every ExposeData in Saving mode and must run on the game thread with the Scribe idle, never during a save) parsed
// and cleaned through the live-game resolver. Capture runs on the game thread and returns the clean model, which
// holds no game object; the digest and the draft are pure over it and can be built on any thread.
public static class PawnReflection
{
    // In a game, or on the new-game screen, whose starting pawns serialize the same way (StartingStories).
    public static bool CanReflect => (Current.ProgramState == ProgramState.Playing || StartingStories.Configuring) && UnityData.IsInMainThread && Scribe.mode == LoadSaveMode.Inactive;

    // Null when the game is not in a state to serialize or the serializer produced nothing.
    public static CleanPawn? Reflect(Pawn pawn)
    {
        ArgumentNullException.ThrowIfNull(pawn);
        if (!CanReflect) return null;
        var watch = Stopwatch.StartNew();
        try
        {
            var xml = Scribe.saver.DebugOutputFor(pawn);
            if (string.IsNullOrEmpty(xml)) return null;
            var tree = ReflectedNode.Parse(xml);
            var clean = ProfileClean.Run(tree, new GameProfileResolver(pawn));
            LogTool.Debug($"Profile reflection: {pawn.LabelShort} ({pawn.thingIDNumber}) {xml.Length} chars of XML cleaned in {watch.Elapsed.TotalMilliseconds:F1} ms");
            return clean;
        }
#pragma warning disable CA1031 // a race or comp from another mod may not serialize or resolve; the pawn waits for its retry
        catch (Exception ex)
#pragma warning restore CA1031
        {
            if (failed.Add(pawn.thingIDNumber))
                LogTool.Warning($"Profile reflection of {pawn.LabelShort} ({pawn.thingIDNumber}, race {pawn.def?.defName}) failed, so its profile is not written now: {ex}");
            return null;
        }
    }

    // The pawns whose reflection failed, logged once each: a mod's pawn that cannot be serialized fails the same way on
    // every retry.
    private static readonly HashSet<int> failed = [];

    // Every view at once, for inspection and measurement; the same game-thread rule applies.
    public static ProfileViews? Views(Pawn pawn, Persona? persona = null)
    {
        ArgumentNullException.ThrowIfNull(pawn);
        if (!CanReflect) return null;
        var xml = Scribe.saver.DebugOutputFor(pawn);
        return string.IsNullOrEmpty(xml) ? null : ProfilePipeline.Run(xml, new GameProfileResolver(pawn), persona);
    }
}
