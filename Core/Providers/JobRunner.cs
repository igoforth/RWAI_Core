using System.Diagnostics;
using AICore.Diagnostics;
using AICore.Ledger;

namespace AICore.Providers;

// What a builder has besides the job: the open ledger's reader (null outside a game), the names map the job carries
// (placeholder keys to rendered names), the language the prompt is written in, and whether the provider samples under
// the grammar (Constrained), so a builder can read a reply as the local sampler shapes it.
public sealed record BuildContext(LedgerQuery? Ledger, IReadOnlyDictionary<string, string>? Names, SupportedLanguage Language, bool Constrained = false);

// One job kind's request and reply: Build turns the job's facts into a StructuredRequest, Parse reads the reply text
// (already in shape) into the job's result.
public interface IJobBuilder
{
    StructuredRequest Build(Job job, BuildContext context);

    JobResult Parse(string reply, Job job, BuildContext context);

    // What is wrong with a reply that is in shape yet cannot be used as it stands (a translation that lost a name's
    // marker), worded for the retry frame; null when nothing is. The reply is asked for once more with it, and a second
    // fault fails the job.
    string? Fault(string reply, Job job, BuildContext context) => null;
}

// The in-process transport: builds each job's request with the builder for its kind, completes it on the active
// provider under the gate, validates and parses the reply. A provider's refusal surfaces as the ProviderException itself,
// which the job client reports as the job's failure. A kind without a builder goes to the fallback transport when one
// is connected.
public sealed class JobRunner(IReadOnlyDictionary<Type, IJobBuilder> builders, Func<LedgerQuery?> ledger, Func<string, string>? retryFrame = null, Func<IJobTransport?>? fallback = null) : IJobTransport
{
    private readonly Func<string, string> retry = retryFrame ?? Validation.DefaultRetryFrame;
    private IProvider? provider;
    private JobGate gate = new(1);
    private bool connected;

    // Who answers; set by the host for the run's length. Setting it resets the gate to the provider's concurrency.
    public IProvider? Provider
    {
        get => provider;
        set
        {
            provider = value;
            gate = new JobGate(value?.MaxConcurrentJobs ?? 1);
        }
    }

    public JobGate Gate => gate;

    public IReadOnlyDictionary<Type, IJobBuilder> Builders => builders;

    private IJobTransport? Fallback => fallback?.Invoke();

    public bool IsConnected => connected || Fallback?.IsConnected == true;

    public int MaxConcurrentJobs => provider?.MaxConcurrentJobs ?? Fallback?.MaxConcurrentJobs ?? 1;

    public bool Handles(Job job)
    {
        ArgumentNullException.ThrowIfNull(job);
        return provider is not null && builders.ContainsKey(job.GetType());
    }

    public async Task ConnectAsync(CancellationToken token)
    {
        connected = true;
        if (Fallback is { IsConnected: false } other) await other.ConnectAsync(token).ConfigureAwait(false);
    }

    public async Task DisconnectAsync()
    {
        connected = false;
        if (Fallback is { } other) await other.DisconnectAsync().ConfigureAwait(false);
    }

    public async Task<JobResponse> SendAsync(JobRequest request, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!Handles(request.Job))
        {
            if (Fallback is { IsConnected: true } other) return await other.SendAsync(request, token).ConfigureAwait(false);
            throw new InvalidOperationException($"nothing answers a {JobSummary.Kind(request.Job)} job");
        }
        var active = provider!;
        var builder = builders[request.Job.GetType()];
        var clock = Stopwatch.StartNew();
        using var span = DevLog.Provider.Operation($"job {request.JobId} {JobSummary.Kind(request.Job)}");
        try
        {
            var context = new BuildContext(ledger(), Names(request.Job), request.Language, active.ConstrainsReplies);
            var structured = builder.Build(request.Job, context);
            var reply = await gate.RunAsync(
                () => Validation.OnceAsync(active, structured, retry, text => builder.Fault(text, request.Job, context), token),
                error => JobGate.IsThrottle(error, active.Status),
                token).ConfigureAwait(false);
            var result = builder.Parse(reply.Text, request.Job, context);
            return span.Return(new JobResponse(request.JobId, clock.Elapsed, request.Language, result));
        }
        catch (Exception ex) when (span.Fail(ex))
        {
            throw;
        }
    }

    // The names map a job carries for the server-side rendering of stored text, where the kind has one.
    internal static IReadOnlyDictionary<string, string>? Names(Job job) => job switch
    {
        Job.Epitaph epitaph => epitaph.Names,
        Job.Consolidation consolidation => consolidation.Names,
        Job.Saga saga => saga.Names,
        Job.Translation translation => translation.Names,
        Job.Conversation conversation => FirstNames(conversation.Names),
        _ => null,
    };

    // The first name a key has wins, as NameSet keeps the job's own pawn first.
    private static Dictionary<string, string> FirstNames(IEnumerable<Profiles.NamedText> names)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var name in names) _ = map.TryAdd(name.Key, name.Name);
        return map;
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
