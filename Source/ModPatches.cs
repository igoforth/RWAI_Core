using System.Reflection;
using HarmonyLib;
using Verse;

namespace AICore;

// The feature a Harmony patch class belongs to, as the key of its player-facing label ("RWAI_FeatureBioTab"). A class
// without one counts toward the default feature its mod passes to ModPatches.Apply.
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class PatchFeatureAttribute(string labelKey) : Attribute
{
    public string LabelKey { get; } = labelKey;
}

// Patches a mod one class at a time, so one patch that cannot be applied (another mod changed or replaced its target)
// costs its feature and not the whole mod: each failure is logged once with the class and the method it targets, the
// rest are applied, and the report says which features are missing for the mod's settings card.
public static class ModPatches
{
    public static PatchReport Apply(Harmony harmony, Assembly assembly, ModLog log, string defaultFeatureKey)
    {
        ArgumentNullException.ThrowIfNull(harmony);
        ArgumentNullException.ThrowIfNull(assembly);
        ArgumentNullException.ThrowIfNull(log);
        var report = new PatchReport();
        foreach (var type in AccessTools.GetTypesFromAssembly(assembly))
        {
            if (!type.IsDefined(typeof(HarmonyPatch), inherit: true)) continue;
            try
            {
                _ = harmony.CreateClassProcessor(type).Patch();
                report.Succeeded();
            }
#pragma warning disable CA1031 // a patch may fail in any way another mod's changes allow; the mod carries on without it
            catch (Exception ex)
#pragma warning restore CA1031
            {
                var feature = type.GetCustomAttribute<PatchFeatureAttribute>()?.LabelKey ?? defaultFeatureKey;
                var failure = new PatchFailure(type.FullName ?? type.Name, Target(type), feature, Innermost(ex).Message);
                report.Add(failure);
                log.Error($"Patch {failure.PatchClass} on {failure.Target} could not be applied, so the feature it serves ({feature}) is off; another mod may change that method. {ex}");
            }
        }
        return report;
    }

    // The card's attention line for a report with failures, else null.
    public static string? AttentionLine(PatchReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        return report.FeatureList(key => key.Translate()) is { } features ? "RWAI_PatchesFailed".Translate(features).ToString() : null;
    }

    // A card's tooltip with the attention line under the mod's description.
    public static string? Tooltip(string? description, PatchReport? report) =>
        report is null || AttentionLine(report) is not { } line ? description : string.IsNullOrEmpty(description) ? line : description + "\n\n" + line;

    private static string Target(Type type)
    {
        try
        {
            var info = HarmonyMethod.Merge(HarmonyMethodExtensions.GetFromType(type));
            var owner = info.declaringType?.FullName ?? "?";
            return info.methodName is { Length: > 0 } method ? $"{owner}.{method}" : $"{owner} ({info.methodType?.ToString() ?? "method"})";
        }
#pragma warning disable CA1031 // the name is only for the log line
        catch (Exception)
#pragma warning restore CA1031
        {
            return "?";
        }
    }

    private static Exception Innermost(Exception ex)
    {
        while (ex is TargetInvocationException { InnerException: { } inner }) ex = inner;
        return ex.InnerException ?? ex;
    }
}
