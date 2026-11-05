using System.Diagnostics;
using System.Globalization;
using System.Net.Http;
using System.Text.Json.Nodes;
using AICore.Diagnostics;

namespace AICore.Providers;

// The llamafile the runtime launched, reached over its OpenAI-compatible chat endpoint. Every request is sampled
// under the shape's grammar, so the reply is in shape by construction; the request's own sampling or the production
// settings, top_p 0.8, top_k 20 and no repeat penalty; thinking off per request as at launch.
public sealed class LlamafileProvider(LlamafileProcess process, HttpClient http) : IProvider
{
    // ChatML's turn end: the only stop for a structured reply, whose JSON is one line that may hold runs of spaces.
    public const string EndOfTurn = "<|im_end|>";

    private readonly Lock gate = new();
    private ProviderStatus status = new(ModelProviders.WireName(ModelProvider.Local), false, "local", "");

    public string Name => ModelProviders.WireName(ModelProvider.Local);

    public int MaxConcurrentJobs => 1;

    public bool ConstrainsReplies => true;

    public ProviderStatus Status
    {
        get
        {
            lock (gate) return status with { Ready = process.Ready, Model = process.ModelFile };
        }
    }

    public Action<ProviderStatus>? StatusChanged { get; set; }

    // Whether the model speaks ChatML, whose turn end the reply stops at (Qwen does; Gemma uses its own).
    public static bool IsChatMl(string modelFile)
    {
        ArgumentNullException.ThrowIfNull(modelFile);
        return modelFile.Contains("qwen", StringComparison.OrdinalIgnoreCase);
    }

    // The request body: one user message holding the instructions and the prompt, the grammar, the sampling.
    public static JsonObject Body(StructuredRequest request, string prompt, string modelFile)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(prompt);
        ArgumentNullException.ThrowIfNull(modelFile);
        var sampling = request.Sampling ?? Sampling.Production;
        var content = (request.Instructions.Length > 0 ? request.Instructions + "\n\n" + prompt : prompt).Trim();
        var body = new JsonObject
        {
            ["messages"] = new JsonArray(new JsonObject { ["role"] = "user", ["content"] = content }),
            ["model"] = "models/" + modelFile,
            ["temperature"] = sampling.Temperature,
            ["top_p"] = 0.8,
            ["presence_penalty"] = sampling.PresencePenalty,
            ["max_tokens"] = request.MaxTokens,
            ["grammar"] = request.Shape.ToGrammar(),
            ["top_k"] = 20,
            ["repeat_penalty"] = 1.0,
            ["reasoning_effort"] = "none",
        };
        if (IsChatMl(modelFile)) body["stop"] = new JsonArray(EndOfTurn);
        return body;
    }

    public async Task<StructuredReply> CompleteAsync(StructuredRequest request, string prompt, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(request);
        var address = process.BaseAddress ?? throw new ProviderException("llamafile is not running", ProviderErrorCodes.Unavailable);
        var model = process.ModelFile;
        var clock = Stopwatch.StartNew();
        using var span = DevLog.Provider.Method($"{request.Name} {model}");
        try
        {
            using var bounded = CancellationTokenSource.CreateLinkedTokenSource(token);
            bounded.CancelAfter(request.Timeout);
            using var content = OpenAiChat.Body(Body(request, prompt, model));
            using var response = await http.PostAsync(new Uri(address, OpenAiChat.Completions), content, bounded.Token).ConfigureAwait(false);
            var text = await response.Content.ReadAsStringAsync(bounded.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                throw new ProviderException($"llamafile answered {(int)response.StatusCode}: {OpenAiChat.ErrorMessage(text)}", ProviderErrorCodes.BadRequest, (int)response.StatusCode);
            var data = OpenAiChat.Parse(text);
            var reply = OpenAiChat.Text(data).Replace(EndOfTurn, "", StringComparison.Ordinal).Trim();
            var usage = OpenAiChat.UsageOf(data);
            Count(usage);
            DevLog.Provider.Debug($"{request.Name} on {model}: {clock.Elapsed.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture)} s, prompt {usage.InputTokens?.ToString(CultureInfo.InvariantCulture) ?? "?"} tokens, completion {usage.OutputTokens?.ToString(CultureInfo.InvariantCulture) ?? "?"} tokens");
            return span.Return(new StructuredReply(reply, usage, model));
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            var error = new ProviderException($"llamafile did not answer {request.Name} within {request.Timeout.TotalSeconds:0}s", ProviderErrorCodes.Timeout);
            _ = span.Fail(error);
            throw error;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            var error = new ProviderException($"cannot reach llamafile: {ex.Message}", ex, ProviderErrorCodes.Unreachable);
            _ = span.Fail(error);
            throw error;
        }
        catch (Exception ex) when (span.Fail(ex))
        {
            throw;
        }
    }

    private void Count(Usage usage)
    {
        ProviderStatus counted;
        lock (gate)
        {
            status = status.Counting(usage);
            counted = status with { Ready = process.Ready, Model = process.ModelFile };
        }
        StatusChanged?.Invoke(counted);
    }
}
