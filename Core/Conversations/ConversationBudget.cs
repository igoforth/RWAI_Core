namespace AICore.Conversations;

// The player's rate setting: a multiplier on the provider's rate.
public enum ConversationRate
{
    Low,
    Normal,
    High,
}

// How many conversations a provider can afford per real minute (CONVERSATION.md 7.2). The local model and a server
// the player runs are adaptive: rate = clamp(floor(Share * 60 / d), 1, MaxAdaptiveRate), d the median of the last
// DurationWindow conversation durations in seconds, so conversations take about Share of the one slot and memories
// and art keep the rest; before any is measured the tier's seed stands. A hosted plan has a fixed rate. Concurrency
// is the lane width the scheduler keeps for conversations (the provider's parallel jobs).
public sealed record BudgetPolicy(ModelProvider Provider, double SeedRate, double Share, bool Adaptive, int Concurrency, bool TiersAbOnly)
{
    public const int MaxAdaptiveRate = 8;
    public const int DurationWindow = 10;
    public const double LocalShare = 0.35;

    public static BudgetPolicy For(ModelProvider provider, ModelSize size) => provider switch
    {
        ModelProvider.ChatGpt => new(provider, 4, 0, Adaptive: false, Concurrency: 2, TiersAbOnly: false),
        ModelProvider.ClaudeCode => new(provider, 2, 0, Adaptive: false, Concurrency: 2, TiersAbOnly: true),
        // "the local rule with half the slot"
        ModelProvider.CustomServer => new(provider, 3, LocalShare / 2, Adaptive: true, Concurrency: 1, TiersAbOnly: false),
        _ => new(provider, LocalSeed(size), LocalShare, Adaptive: true, Concurrency: 1, TiersAbOnly: false),
    };

    // The seed rates from the estimated dyad durations per tier (mini 3 s, small 5 s, medium 8 s, large 6 s).
    public static double LocalSeed(ModelSize size) => size switch
    {
        ModelSize.MINI => 7,
        ModelSize.SMALL => 4,
        ModelSize.MEDIUM => 2,
        ModelSize.LARGE => 3,
        _ => 3,
    };

    public static double Multiplier(ConversationRate rate) => rate switch
    {
        ConversationRate.Low => 0.5,
        ConversationRate.High => 2,
        _ => 1,
    };
}

// The token bucket: refills continuously at the rate per real minute and holds one minute's worth (at least
// MinCapacity). Times are
// real seconds from any monotonic clock. Not thread-safe; the scheduler that owns it runs on the game thread.
public sealed class ConversationBudget
{
    // How long a throttle reported by the provider halves the rate.
    public const double ThrottleSeconds = 600;

    private readonly List<double> durations = [];
    private double tokens;
    private double lastRefill = double.NaN;
    private double throttledUntil = double.NegativeInfinity;

    public ConversationBudget(BudgetPolicy policy, ConversationRate rate = ConversationRate.Normal)
    {
        ArgumentNullException.ThrowIfNull(policy);
        Policy = policy;
        Rate = rate;
        tokens = Math.Max(BaseRate, MinCapacity);
    }

    public BudgetPolicy Policy { get; }

    public ConversationRate Rate { get; set; }

    // The plan's cap holds: nothing is spent until a status says ok again.
    public bool Capped { get; set; }

    public double Tokens => tokens;

    // A bucket must hold the reserved token and one to spend, or tiers B and C could never speak at a rate under 2.
    public const double MinCapacity = 2;

    // The bucket's size: one minute at the current rate, and never less than MinCapacity; nothing while capped.
    public double Capacity(double now) => Capped ? 0 : Math.Max(RatePerMinute(now), MinCapacity);

    // The rate before throttles and caps: the adaptive measure or the fixed rate, times the player's multiplier.
    public double BaseRate
    {
        get
        {
            var rate = Policy.SeedRate;
            if (Policy.Adaptive && Median() is { } median && median > 0)
                rate = Math.Clamp(Math.Floor(Policy.Share * 60 / median), 1, BudgetPolicy.MaxAdaptiveRate);
            return rate * BudgetPolicy.Multiplier(Rate);
        }
    }

    public double RatePerMinute(double now)
    {
        if (Capped) return 0;
        var rate = BaseRate;
        return now < throttledUntil ? rate / 2 : rate;
    }

    public bool ThrottledAt(double now) => now < throttledUntil;

    // The median of the measured durations in seconds, or null before the first.
    public double? Median()
    {
        if (durations.Count == 0) return null;
        var sorted = durations.Order().ToList();
        var mid = sorted.Count / 2;
        return sorted.Count % 2 == 1 ? sorted[mid] : (sorted[mid - 1] + sorted[mid]) / 2;
    }

    public void Measured(TimeSpan duration)
    {
        if (duration <= TimeSpan.Zero) return;
        durations.Add(duration.TotalSeconds);
        if (durations.Count > BudgetPolicy.DurationWindow) durations.RemoveAt(0);
    }

    public void Throttled(double now) => throttledUntil = now + ThrottleSeconds;

    public void Refill(double now)
    {
        var capacity = Capacity(now);
        if (!double.IsNaN(lastRefill) && now > lastRefill) tokens += (now - lastRefill) * RatePerMinute(now) / 60;
        tokens = Math.Min(tokens, capacity);
        lastRefill = now;
    }

    // Whether a trigger of the tier may spend cost tokens now: tiers B and C cannot spend the bucket's last token,
    // which stays for tier A.
    public bool CanSpend(double cost, ConversationTier tier)
    {
        if (Capped) return false;
        var reserve = tier == ConversationTier.A ? 0 : 1;
        return tokens >= cost + reserve;
    }

    // More than half full: the bar chitchat must clear.
    public bool AboveHalf(double now) => tokens > Capacity(now) / 2;

    public void Spend(double cost) => tokens = Math.Max(0, tokens - cost);
}
