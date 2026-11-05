using System.Text.RegularExpressions;

namespace AICore.Providers;

// Which model answers a job on a provider that offers several. Fast: work that runs often or that the player waits
// on (a conversation, the memory pass, translations). Balanced: one piece of writing the player reads when it appears
// (art, books, legends, epitaphs, sagas, the persona, the Bio tab's split). Strong: the origin, written once per pawn,
// which every later job about the pawn builds on.
public enum Tier
{
    Fast,
    Balanced,
    Strong,
}

// The model a tier runs on: Model is what the provider is sent, Name what the player reads.
public sealed record TierModel(Tier Tier, string Model, string Name)
{
    public TierModelWire ToWire() => new(Tiers.WireName(Tier), Model, Name);
}

public static class Tiers
{
    public static IReadOnlyList<Tier> All { get; } = [Tier.Fast, Tier.Balanced, Tier.Strong];

    private static readonly Dictionary<string, Tier> JobTiers = new(StringComparer.Ordinal)
    {
        ["converse"] = Tier.Fast,
        ["consolidate"] = Tier.Fast,
        ["translate_texts"] = Tier.Fast,
        ["describe_art"] = Tier.Balanced,
        ["describe_book"] = Tier.Balanced,
        ["write_relic_legend"] = Tier.Balanced,
        ["write_epitaph"] = Tier.Balanced,
        ["write_saga"] = Tier.Balanced,
        ["write_persona"] = Tier.Balanced,
        ["split_origin"] = Tier.Balanced,
        ["write_origin"] = Tier.Strong,
    };

    // The tier a request name asks for; one not listed takes Balanced.
    public static Tier Of(string requestName)
    {
        ArgumentNullException.ThrowIfNull(requestName);
        return JobTiers.TryGetValue(requestName, out var tier) ? tier : Tier.Balanced;
    }

    public static string WireName(Tier tier) => tier switch
    {
        Tier.Fast => "fast",
        Tier.Balanced => "balanced",
        Tier.Strong => "strong",
        _ => throw new ArgumentOutOfRangeException(nameof(tier), tier, null),
    };

    // The model a table gives a job; empty when the table is empty.
    public static string ModelFor(IReadOnlyList<TierModel> table, string requestName)
    {
        ArgumentNullException.ThrowIfNull(table);
        var tier = Of(requestName);
        return table.FirstOrDefault(entry => entry.Tier == tier)?.Model ?? "";
    }

    // The first model below the job's tier that is not the job's own (one tier down, past a tier that stepped down
    // onto it); empty for the fastest tier.
    public static string FallbackFor(IReadOnlyList<TierModel> table, string requestName)
    {
        ArgumentNullException.ThrowIfNull(table);
        var own = ModelFor(table, requestName);
        var index = All.IndexOf(Of(requestName));
        for (var i = index - 1; i >= 0; i--)
        {
            var below = table.FirstOrDefault(entry => entry.Tier == All[i]);
            if (below is not null && !string.Equals(below.Model, own, StringComparison.Ordinal)) return below.Model;
        }
        return "";
    }

    private static int IndexOf(this IReadOnlyList<Tier> tiers, Tier tier)
    {
        for (var i = 0; i < tiers.Count; i++)
            if (tiers[i] == tier) return i;
        return -1;
    }
}

// ChatGPT's plan route lists the account's slugs (gpt-6.1-sol, gpt-6-astra, gpt-6-luna, ...) in its own order, its
// first the account's default. OpenAI names its tiers by word across generations (Luna the smallest, Sol the default,
// Astra the flagship), so a tier takes the newest listed slug carrying its word and Balanced the account's default. A
// tier the account does not list falls back to that default.
public static class ChatGptTiers
{
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(1);
    private static readonly Regex VersionPattern = new(@"(?<version>\d+(?:\.\d+)*)", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, RegexTimeout);

    public static IReadOnlyDictionary<Tier, string> Words { get; } = new Dictionary<Tier, string> { [Tier.Fast] = "luna", [Tier.Strong] = "astra" };

    // What answers while the account's listing cannot be had: the plan route's models as listed on a Plus account on
    // 2026-10-15, default first.
    public static IReadOnlyList<(string Slug, string Name)> Known { get; } =
    [
        ("gpt-6.1-sol", "GPT-6.1 Sol"),
        ("gpt-6-luna", "GPT-6 Luna"),
        ("gpt-6-astra", "GPT-6 Astra"),
    ];

    // The tier table for an account's listing of (slug, display name), in the route's order; empty when it lists nothing.
    public static IReadOnlyList<TierModel> Table(IReadOnlyList<(string Slug, string Name)> listed)
    {
        ArgumentNullException.ThrowIfNull(listed);
        if (listed.Count == 0) return [];
        var chosen = new Dictionary<Tier, (string Slug, string Name)> { [Tier.Balanced] = listed[0] };
        foreach (var (tier, word) in Words)
        {
            (string Slug, string Name)? best = null;
            foreach (var entry in listed)
            {
                if (!entry.Slug.ToUpperInvariant().Split('-').Contains(word.ToUpperInvariant(), StringComparer.Ordinal)) continue;
                // newest generation first; among equals the route's order stands
                if (best is null || Compare(Version(entry.Slug), Version(best.Value.Slug)) > 0) best = entry;
            }
            chosen[tier] = best ?? listed[0];
        }
        return [.. Tiers.All.Select(tier => new TierModel(tier, chosen[tier].Slug, chosen[tier].Name))];
    }

    internal static int[] Version(string slug)
    {
        var found = VersionPattern.Match(slug);
        return found.Success ? [.. found.Groups["version"].Value.Split('.').Select(part => int.Parse(part, System.Globalization.CultureInfo.InvariantCulture))] : [];
    }

    private static int Compare(int[] a, int[] b)
    {
        for (var i = 0; i < Math.Max(a.Length, b.Length); i++)
        {
            var left = i < a.Length ? a[i] : int.MinValue;
            var right = i < b.Length ? b[i] : int.MinValue;
            if (left != right) return left.CompareTo(right);
        }
        return 0;
    }
}

// Claude Code's family aliases float to the newest model of each family. Fable (and "best", which picks it) stays
// out: on plans that do not include it a -p run bills it to usage credits without asking. An alias the plan refuses
// is set aside for the session and its tier steps down to the next alias below; Haiku is always available.
public static class ClaudeTiers
{
    public static IReadOnlyDictionary<Tier, (string Alias, string Name)> Aliases { get; } = new Dictionary<Tier, (string, string)>
    {
        [Tier.Fast] = ("haiku", "Haiku"),
        [Tier.Balanced] = ("sonnet", "Sonnet"),
        [Tier.Strong] = ("opus", "Opus"),
    };

    // The tier table with the refused aliases stepped down past.
    public static IReadOnlyList<TierModel> Table(IEnumerable<string>? refused = null)
    {
        var refusedSet = new HashSet<string>(refused ?? [], StringComparer.Ordinal);
        var table = new List<TierModel>();
        for (var index = 0; index < Tiers.All.Count; index++)
        {
            var choice = Aliases[Tier.Fast];
            for (var below = index; below >= 0; below--)
            {
                var candidate = Aliases[Tiers.All[below]];
                if (refusedSet.Contains(candidate.Alias)) continue;
                choice = candidate;
                break;
            }
            table.Add(new TierModel(Tiers.All[index], choice.Alias, choice.Name));
        }
        return table;
    }
}
