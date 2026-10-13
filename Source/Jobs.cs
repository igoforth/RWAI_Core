namespace AICore;

// The job contract shared with AIServer. One optional payload per job kind on each side,
// so new kinds can be added without touching existing ones.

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

public sealed record ArtDescriptionJob(int ThingHash, string XmlDef, string Title, string Description);

public sealed record ArtDescriptionResult(int ThingHash, string XmlDef, string Title, string Description);

public sealed class JobRequest
{
    public uint JobId { get; set; }
    public DateTime Time { get; set; }
    public SupportedLanguage Language { get; set; }
    public ArtDescriptionJob? ArtDescription { get; set; }
}

public sealed class JobResponse
{
    public uint JobId { get; set; }
    public TimeSpan Duration { get; set; }
    public SupportedLanguage Language { get; set; }
    public ArtDescriptionResult? ArtDescription { get; set; }
}

// The wire transport between the mod and AIServer. JobClient owns connection state and
// job bookkeeping; implementations only move one request to one response.
public interface IJobTransport : IAsyncDisposable
{
    bool IsConnected { get; }
    Task ConnectAsync(CancellationToken token);
    Task DisconnectAsync();
    Task<JobResponse> SendAsync(JobRequest request, CancellationToken token);
}
