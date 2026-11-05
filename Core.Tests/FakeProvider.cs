using AICore.Providers;

namespace AICore.Tests;

// A provider answering from a queue of replies (or exceptions), recording every prompt it was asked.
internal sealed class FakeProvider(bool constrains = false, int concurrency = 1) : IProvider
{
    public Queue<object> Replies { get; } = new();

    public List<string> Prompts { get; } = [];

    public List<StructuredRequest> Requests { get; } = [];

    public string Name => "fake";

    public int MaxConcurrentJobs => concurrency;

    public bool ConstrainsReplies => constrains;

    public ProviderStatus Status { get; set; } = new("fake", true, "tester", "fake-model");

    public Action<ProviderStatus>? StatusChanged { get; set; }

    public Task<StructuredReply> CompleteAsync(StructuredRequest request, string prompt, CancellationToken token)
    {
        Requests.Add(request);
        Prompts.Add(prompt);
        if (Replies.Count == 0) throw new InvalidOperationException("the fake provider has no reply left");
        var next = Replies.Dequeue();
        if (next is Exception error) throw error;
        return Task.FromResult(new StructuredReply((string)next, new Usage(10, 5), "fake-model"));
    }
}
