using AICore.Providers;

namespace AICore.Tests;

public class RuntimeCardTests
{
    private static ProviderStatusView Status(IReadOnlyList<TierModelView>? tiers) =>
        new("chatgpt", true, "player@example.com", "gpt-6.1-sol", 0, 0, 0, "ok", "", "", false, tiers);

    [Fact]
    public void The_model_line_names_each_tier_s_model_once_the_server_reports_all_three()
    {
        var status = Status([new("strong", "gpt-6-astra", "GPT-6 Astra"), new("fast", "gpt-6-luna", "GPT-6 Luna"), new("balanced", "gpt-6.1-sol", "GPT-6.1 Sol")]);

        Assert.Equal(("GPT-6 Luna", "GPT-6.1 Sol", "GPT-6 Astra"), RuntimeCardPage.TaskModelNames(status));
        Assert.Null(RuntimeCardPage.TaskModelNames(Status(null)));
        Assert.Null(RuntimeCardPage.TaskModelNames(Status([new("fast", "haiku", "Haiku")])));
    }
}
