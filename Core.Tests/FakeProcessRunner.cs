using AICore.Providers;

namespace AICore.Tests;

// A child that answers as scripted: finished at once with a result, or held until the test ends it or the caller
// asks it to stop. Every signal it was sent is recorded.
internal sealed class FakeChild(string stdout = "", string stderr = "", bool stopsWhenAsked = true) : IChildProcess
{
    private readonly TaskCompletionSource<int> exit = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public static FakeChild Done(ProcessResult result)
    {
        var child = new FakeChild(result.Stdout, result.Stderr);
        child.Exit(result.ExitCode);
        return child;
    }

    public int Id => 4242;

    public Task<int> Exited => exit.Task;

    public string Stdout { get; } = stdout;

    public string Stderr { get; } = stderr;

    public List<string> Signals { get; } = [];

    public void Exit(int code) => exit.TrySetResult(code);

    public void AskToStop()
    {
        Signals.Add("term");
        if (stopsWhenAsked) exit.TrySetResult(143);
    }

    public void Kill()
    {
        Signals.Add("kill");
        exit.TrySetResult(137);
    }

    public void Dispose()
    {
    }
}

// Stands in for the system's processes: rules answer the probes (--version, auth status, auth logout) by the
// command, a queue answers the claude -p runs in order, and every launch is recorded.
internal sealed class FakeProcessRunner : IProcessRunner
{
    public const string VersionText = "2.1.301 (Claude Code)\n";
    public const string StatusMax = """{"loggedIn":true,"authMethod":"claude.ai","apiProvider":"firstParty","email":"player@example.com","subscriptionType":"max"}""";
    public const string StatusKey = """{"loggedIn":true,"authMethod":"api_key","apiKeySource":"ANTHROPIC_API_KEY"}""";
    public const string StatusOut = """{"loggedIn":false,"authMethod":"none"}""";

    private readonly Lock gate = new();
    private readonly List<ProcessSpec> launches = [];

    public IReadOnlyList<ProcessSpec> Launches
    {
        get
        {
            lock (gate) return [.. launches];
        }
    }

    // Tried in order; the first answer that is not null wins: a ProcessResult, an Exception to throw at start, or a FakeChild.
    public List<Func<ProcessSpec, object?>> Rules { get; } = [];

    // The claude -p runs, in order, when no rule answers them.
    public Queue<object> Replies { get; } = new();

    // The claude -p launches so far.
    public IReadOnlyList<ProcessSpec> Jobs => [.. Launches.Where(IsJob)];

    public static bool IsJob(ProcessSpec spec) => spec.Arguments.Count > 0 && string.Equals(spec.Arguments[0], "-p", StringComparison.Ordinal);

    public static bool Is(ProcessSpec spec, params string[] arguments) => spec.Arguments.SequenceEqual(arguments, StringComparer.Ordinal);

    // The probes answered as a signed-in install of the given version answers them.
    public FakeProcessRunner Answering(string version = VersionText, string authStatus = StatusMax, int authExit = 0, int logoutExit = 0)
    {
        Rules.Add(spec => Is(spec, "--version") ? new ProcessResult(0, version, "") : null);
        Rules.Add(spec => Is(spec, "auth", "status") ? new ProcessResult(authExit, authStatus + "\n", "") : null);
        Rules.Add(spec => Is(spec, "auth", "logout") ? new ProcessResult(logoutExit, "", "") : null);
        return this;
    }

    public IChildProcess Start(ProcessSpec spec)
    {
        lock (gate) launches.Add(spec);
        object? answer = null;
        foreach (var rule in Rules)
        {
            answer = rule(spec);
            if (answer is not null) break;
        }
        if (answer is null && IsJob(spec) && Replies.Count > 0) answer = Replies.Dequeue();
        return answer switch
        {
            ProcessResult result => FakeChild.Done(result),
            Exception error => throw error,
            FakeChild child => child,
            _ => throw new InvalidOperationException($"no scripted answer for {spec.FileName} {string.Join(' ', spec.Arguments.Take(2))}"),
        };
    }

    public static string? FlagValue(ProcessSpec spec, string flag)
    {
        var index = spec.Arguments.ToList().IndexOf(flag);
        return index >= 0 && index + 1 < spec.Arguments.Count ? spec.Arguments[index + 1] : null;
    }
}
