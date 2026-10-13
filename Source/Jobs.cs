namespace AICore;

// The job contract shared with AIServer; the Python side mirrors it in jobs.py.

public enum SupportedLanguage
{
    Arabic,
    ChineseSimplified,
    ChineseTraditional,
    Czech,
    Danish,
    Dutch,
    English,
    Estonian,
    Finnish,
    French,
    German,
    Hungarian,
    Italian,
    Japanese,
    Korean,
    Norwegian,
    Polish,
    Portuguese,
    PortugueseBrazilian,
    Romanian,
    Russian,
    Slovak,
    Spanish,
    SpanishLatin,
    Swedish,
    Turkish,
    Ukrainian,
}

// A closed set of job kinds: each case is one RPC method on the server. Adding a kind means adding a
// case here and in JobResult, and one arm in JsonRpcTransport.SendAsync.
public abstract record Job
{
    public sealed record ArtDescription(int ThingHash, string XmlDef, string Title, string Description) : Job;
}

public abstract record JobResult
{
    public sealed record ArtDescription(int ThingHash, string XmlDef, string Title, string Description) : JobResult;
}

public sealed record JobRequest(uint JobId, DateTime Time, SupportedLanguage Language, Job Job);

public sealed record JobResponse(uint JobId, TimeSpan Duration, SupportedLanguage Language, JobResult Result);

// The wire transport between the mod and AIServer. JobClient owns connection state and
// job bookkeeping; implementations only move one request to one response.
public interface IJobTransport : IAsyncDisposable
{
    bool IsConnected { get; }
    Task ConnectAsync(CancellationToken token);
    Task DisconnectAsync();
    Task<JobResponse> SendAsync(JobRequest request, CancellationToken token);
}
