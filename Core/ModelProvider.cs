namespace AICore;

// Who answers the jobs: the llamafile the runtime installs and launches, or a hosted model billed to a plan the
// player already has. The server receives the wire name on its command line (--provider) and echoes it in hello.
public enum ModelProvider
{
    Local,
    ChatGpt,
    ClaudeCode,
    // a server the player runs: any endpoint that speaks the OpenAI chat API, here or on a machine of theirs
    CustomServer,
}

// What the server is launched for: the provider and, for a hosted one, the model slug the player picked
// (null leaves the choice to the server).
public sealed record ProviderChoice(ModelProvider Provider, string? Model)
{
    public static ProviderChoice LocalModel { get; } = new(ModelProvider.Local, null);

    public bool Hosted => Provider != ModelProvider.Local;
}

public static class ModelProviders
{
    // The names the server's --provider option accepts.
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
