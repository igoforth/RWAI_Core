using AICore.Providers;

namespace AICore.Tests;

public class ValidationTests
{
    private static StructuredRequest Request() =>
        new("write_epitaph", "Write.", "An epitaph for Tam.", FixedShapes.Epitaph, SupportedLanguage.English, Sampling.Factual, 200, TimeSpan.FromSeconds(30));

    private const string Fits = """{"text":"Here lies one who never once looked away from the storm."}""";

    [Fact]
    public async Task A_reply_in_shape_is_taken_at_once()
    {
        var provider = new FakeProvider();
        provider.Replies.Enqueue(Fits);

        var reply = await Validation.OnceAsync(provider, Request(), Validation.DefaultRetryFrame, CancellationToken.None);

        Assert.Equal(Fits, reply.Text);
        Assert.Equal(["An epitaph for Tam."], provider.Prompts);
        Assert.Equal(10, reply.Usage.InputTokens);
    }

    [Fact]
    public async Task A_miss_is_asked_once_more_with_the_error_in_the_retry_frame_and_the_usage_summed()
    {
        var provider = new FakeProvider();
        provider.Replies.Enqueue("""{"text":"Short."}""");
        provider.Replies.Enqueue(Fits);
        var frames = new List<string>();

        var reply = await Validation.OnceAsync(provider, Request(), error =>
        {
            frames.Add(error);
            return "RETRY[" + error + "]";
        }, CancellationToken.None);

        Assert.Equal(Fits, reply.Text);
        Assert.Equal(2, provider.Prompts.Count);
        Assert.StartsWith("An epitaph for Tam.\n\nRETRY[$.text does not match", provider.Prompts[1], StringComparison.Ordinal);
        Assert.Single(frames);
        Assert.Equal((20L, 10L), (reply.Usage.InputTokens, reply.Usage.OutputTokens));
    }

    [Fact]
    public async Task A_second_miss_fails_the_job()
    {
        var provider = new FakeProvider();
        provider.Replies.Enqueue("not json");
        provider.Replies.Enqueue("""{"text":"x"}""");

        var error = await Assert.ThrowsAsync<StructuredReplyException>(() => Validation.OnceAsync(provider, Request(), Validation.DefaultRetryFrame, CancellationToken.None));

        Assert.Contains("write_epitaph after a retry", error.Message, StringComparison.Ordinal);
        Assert.Contains("reply is not JSON", provider.Prompts[1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_constraining_provider_is_parsed_without_the_schema_and_never_retried()
    {
        var provider = new FakeProvider(constrains: true);
        provider.Replies.Enqueue("""{"text":"x"}""");

        var reply = await Validation.OnceAsync(provider, Request(), Validation.DefaultRetryFrame, CancellationToken.None);
        Assert.Equal("""{"text":"x"}""", reply.Text);

        provider.Replies.Enqueue("not json at all");
        _ = await Assert.ThrowsAsync<StructuredReplyException>(() => Validation.OnceAsync(provider, Request(), Validation.DefaultRetryFrame, CancellationToken.None));
        Assert.Equal(2, provider.Prompts.Count);
    }

    [Fact]
    public async Task A_provider_error_passes_through_untouched()
    {
        var provider = new FakeProvider();
        provider.Replies.Enqueue(new ProviderException("signed out", ProviderErrorCodes.SignedOut, 401));

        var error = await Assert.ThrowsAsync<ProviderException>(() => Validation.OnceAsync(provider, Request(), Validation.DefaultRetryFrame, CancellationToken.None));
        Assert.Equal(("signed_out", 401), (error.Code, error.HttpStatus));
    }

    [Fact]
    public void The_default_retry_frame_carries_the_error()
    {
        var frame = Validation.DefaultRetryFrame("$.text is missing");
        Assert.Contains("$.text is missing", frame, StringComparison.Ordinal);
        Assert.Contains("once more", frame, StringComparison.Ordinal);
    }
}
