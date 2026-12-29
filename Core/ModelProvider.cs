namespace AICore;

// Who answers the jobs: the llamafile the runtime installs and launches, or a hosted model billed to a plan the
// player already has (or a server of the player's own).
public enum ModelProvider
{
    Local,
    ChatGpt,
    ClaudeCode,
    // a server the player runs: any endpoint that speaks the OpenAI chat API, here or on a machine of theirs
    CustomServer,
}

public static class ModelProviders
{
    // The provider's short identifier in status snapshots and bridge tools.
    public static string WireName(ModelProvider provider) => provider switch
    {
        ModelProvider.Local => "local",
        ModelProvider.ChatGpt => "chatgpt",
        ModelProvider.ClaudeCode => "claude_cli",
        ModelProvider.CustomServer => "custom",
        _ => throw new ArgumentOutOfRangeException(nameof(provider), provider, null),
    };

    // The providers the UI offers, in the order the welcome, the provider picker and the accounts strip list them.
    public static IReadOnlyList<ModelProvider> Offered { get; } = [ModelProvider.Local, ModelProvider.ChatGpt, ModelProvider.ClaudeCode, ModelProvider.CustomServer];
}
