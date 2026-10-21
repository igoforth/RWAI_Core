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

public static class ModelProviders
{
    // A hosted provider answers from a plan or a server of the player's: no model file, and on ChatGPT and Claude
    // Code the server picks the model for each task.
    public static bool Hosted(ModelProvider provider) => provider != ModelProvider.Local;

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
