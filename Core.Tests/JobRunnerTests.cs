using AICore.Profiles;
using AICore.Providers;

namespace AICore.Tests;

public class JobRunnerTests
{
    private const string Fits = """{"text":"Here lies one who never once looked away from the storm."}""";

    // Builds an epitaph request from the job and parses the reply's text.
    private sealed class EpitaphBuilder : IJobBuilder
    {
        public List<BuildContext> Contexts { get; } = [];

        public StructuredRequest Build(Job job, BuildContext context)
        {
            Contexts.Add(context);
            var epitaph = (Job.Epitaph)job;
            return new StructuredRequest("write_epitaph", "Write.", $"An epitaph for {epitaph.Facts.Name}.", FixedShapes.Epitaph, context.Language, Sampling.Factual, 200, TimeSpan.FromSeconds(30));
        }

        public JobResult Parse(string reply, Job job, BuildContext context) =>
            new JobResult.Epitaph(((Job.Epitaph)job).Pawn, System.Text.Json.Nodes.JsonNode.Parse(reply)!["text"]!.GetValue<string>());
    }

    private static Job.RelicLegend Legend() => new(1, new RelicFacts("Holy flag", "a flag", null), new IdeoFacts("Ideo", null, [], [], "desc"));

    private static Job.Epitaph EpitaphJob() => new(7, new EpitaphFacts("Tam", "female", 40, "card", "died", "grave"));

    private static JobRequest Request(Job job, uint id = 1) => new(id, DateTime.UtcNow, SupportedLanguage.German, job);

    [Fact]
    public async Task A_job_with_a_builder_is_built_completed_and_parsed_on_the_provider()
    {
        var builder = new EpitaphBuilder();
        var provider = new FakeProvider();
        provider.Replies.Enqueue(Fits);
        var runner = new JobRunner(new Dictionary<Type, IJobBuilder> { [typeof(Job.Epitaph)] = builder }, () => null, () => new NameDirectory(new Dictionary<string, string>(StringComparer.Ordinal) { ["pawn:7"] = "Tam" })) { Provider = provider };
        await runner.ConnectAsync(CancellationToken.None);

        var response = await runner.SendAsync(Request(EpitaphJob()), CancellationToken.None);

        var result = Assert.IsType<JobResult.Epitaph>(response.Result);
        Assert.Equal((7, "Here lies one who never once looked away from the storm."), (result.Pawn, result.Text));
        Assert.Equal(SupportedLanguage.German, response.Language);
        Assert.Equal(["An epitaph for Tam."], provider.Prompts);
        var context = Assert.Single(builder.Contexts);
        Assert.Null(context.Ledger);
        Assert.Equal("Tam", context.Names!["pawn:7"]);
        Assert.Equal(SupportedLanguage.German, context.Language);
        Assert.True(runner.IsConnected);
        Assert.Equal(1, runner.MaxConcurrentJobs);
    }

    [Fact]
    public async Task A_provider_error_surfaces_as_the_job_s_failure_with_its_code()
    {
        var provider = new FakeProvider();
        provider.Replies.Enqueue(new ProviderException("the plan's limit is reached", ProviderErrorCodes.PlanRequired, 429));
        var runner = new JobRunner(new Dictionary<Type, IJobBuilder> { [typeof(Job.Epitaph)] = new EpitaphBuilder() }, () => null) { Provider = provider };

        var error = await Assert.ThrowsAsync<ProviderException>(() => runner.SendAsync(Request(EpitaphJob()), CancellationToken.None));

        Assert.Equal("the plan's limit is reached", error.Message);
        Assert.Equal(429, error.HttpStatus);
        Assert.True(runner.Gate.Serial);
    }

    [Fact]
    public async Task A_reply_out_of_shape_twice_fails_the_job()
    {
        var provider = new FakeProvider();
        provider.Replies.Enqueue("{}");
        provider.Replies.Enqueue("[]");
        var runner = new JobRunner(new Dictionary<Type, IJobBuilder> { [typeof(Job.Epitaph)] = new EpitaphBuilder() }, () => null, retryFrame: error => "FRAME " + error) { Provider = provider };

        _ = await Assert.ThrowsAsync<StructuredReplyException>(() => runner.SendAsync(Request(EpitaphJob()), CancellationToken.None));

        Assert.Equal(2, provider.Prompts.Count);
        Assert.EndsWith("FRAME $ is missing text", provider.Prompts[1], StringComparison.Ordinal);
    }

    [Fact]
    public void Setting_the_provider_sizes_the_gate_to_its_concurrency()
    {
        var runner = new JobRunner(new Dictionary<Type, IJobBuilder>(), () => null);
        Assert.Equal(1, runner.Gate.Limit);
        runner.Provider = new FakeProvider(concurrency: 2);
        Assert.Equal(2, runner.Gate.Limit);
        Assert.Equal(2, runner.MaxConcurrentJobs);
        runner.Provider = null;
        Assert.Equal(1, runner.MaxConcurrentJobs);
    }
}
