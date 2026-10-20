using System.Reflection;
using RimWorld;
using Verse;

namespace AICore.Perception;

// Reads an InteractionDef into the plain facts EventSeverity.Interaction weighs, once per def: the strongest opinion
// and mood offsets over every stage of the initiator's and recipient's thoughts and the follow-up thought each makes
// (KindWords' mood), the social fight chance, whether the worker takes part in the chat loop's random pick (it
// overrides InteractionWorker.RandomSelectionWeight), and the severity a RWAIEventExtension declares. Game thread.
public static class InteractionFactsReader
{
    private static readonly Dictionary<InteractionDef, InteractionFacts> cache = [];

    public static InteractionFacts Of(InteractionDef def)
    {
        ArgumentNullException.ThrowIfNull(def);
        if (cache.TryGetValue(def, out var known)) return known;
        float opinion = 0, mood = 0;
        foreach (var thought in Thoughts(def))
        {
            foreach (var stage in thought.stages ?? [])
            {
                if (stage is null) continue;
                opinion = Math.Max(opinion, Math.Abs(stage.baseOpinionOffset));
                mood = Math.Max(mood, Math.Abs(stage.baseMoodEffect));
            }
        }
        var facts = new InteractionFacts(opinion, mood, def.socialFightBaseChance, ChatLoop(def), def.GetModExtension<RWAIEventExtension>()?.Declared);
        cache[def] = facts;
        return facts;
    }

    private static IEnumerable<ThoughtDef> Thoughts(InteractionDef def)
    {
        foreach (var thought in new[] { def.initiatorThought, def.recipientThought })
        {
            if (thought is null) continue;
            yield return thought;
            if (thought.thoughtToMake is { } follow) yield return follow;
        }
    }

    private static bool ChatLoop(InteractionDef def)
    {
        try
        {
            var weight = def.Worker?.GetType().GetMethod(nameof(InteractionWorker.RandomSelectionWeight), BindingFlags.Public | BindingFlags.Instance, [typeof(Pawn), typeof(Pawn)]);
            return weight is not null && weight.DeclaringType != typeof(InteractionWorker);
        }
#pragma warning disable CA1031 // a mod's worker that cannot be built counts as not in the chat loop
        catch (Exception)
#pragma warning restore CA1031
        {
            return false;
        }
    }
}
