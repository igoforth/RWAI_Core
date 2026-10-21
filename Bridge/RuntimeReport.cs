namespace AICore.Bridge;

// What rwai/get_runtime_status answers, built from plain values so the shape is testable without the game.
public sealed record AccountReport(bool SignedIn, string Account, bool NeedsLogin, string Limit, string LimitDetail, string LastError, string Model);

public sealed record RuntimeReport(
    string State,
    string Status,
    string Text,
    bool Installed,
    string Provider,
    string ProviderWireName,
    // the model each tier of jobs runs on (fast, balanced, strong), as the running server reports it
    IReadOnlyDictionary<string, string> TierModels,
    string Tier,
    string ServerVersion,
    string ModVersion,
    string GameVersion,
    bool Connected,
    AccountReport? Account)
{
    public IReadOnlyDictionary<string, object?> ToPayload() => new Dictionary<string, object?>(StringComparer.Ordinal)
    {
        ["state"] = State,
        ["status"] = Status,
        ["text"] = Text,
        ["installed"] = Installed,
        ["provider"] = Provider,
        ["providerWireName"] = ProviderWireName,
        ["tierModels"] = TierModels,
        ["tier"] = Tier,
        ["serverVersion"] = ServerVersion,
        ["modVersion"] = ModVersion,
        ["gameVersion"] = GameVersion,
        ["connected"] = Connected,
        ["account"] = Account is null ? null : new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["signedIn"] = Account.SignedIn,
            ["account"] = Account.Account,
            ["needsLogin"] = Account.NeedsLogin,
            ["limit"] = Account.Limit,
            ["limitDetail"] = Account.LimitDetail.Length == 0 ? null : Account.LimitDetail,
            ["lastError"] = Account.LastError.Length == 0 ? null : Account.LastError,
            ["model"] = Account.Model,
        },
    };
}

// The reply every tool wraps its payload in: success, an error in plain words when there is one.
public static class Reply
{
    public static IReadOnlyDictionary<string, object?> Ok(IEnumerable<KeyValuePair<string, object?>> fields)
    {
        ArgumentNullException.ThrowIfNull(fields);
        var payload = new Dictionary<string, object?>(StringComparer.Ordinal) { ["success"] = true };
        foreach (var (key, value) in fields) payload[key] = value;
        return payload;
    }

    public static IReadOnlyDictionary<string, object?> Ok(params (string Key, object? Value)[] fields) =>
        Ok(fields.Select(f => new KeyValuePair<string, object?>(f.Key, f.Value)));

    public static IReadOnlyDictionary<string, object?> Error(string message) => new Dictionary<string, object?>(StringComparer.Ordinal)
    {
        ["success"] = false,
        ["error"] = message,
    };

    public static IReadOnlyDictionary<string, object?> Page(string key, IReadOnlyList<object> items, PageInfo page, params (string Key, object? Value)[] more)
    {
        ArgumentNullException.ThrowIfNull(page);
        return Ok([
            .. more.Select(f => new KeyValuePair<string, object?>(f.Key, f.Value)),
            new KeyValuePair<string, object?>(key, items),
            new KeyValuePair<string, object?>("page", new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["offset"] = page.Offset,
                ["returned"] = page.Returned,
                ["total"] = page.Total,
                ["nextOffset"] = page.NextOffset,
            }),
        ]);
    }
}
