using AICore.Providers;

namespace AICore.Tests;

public class TiersTests
{
    [Theory]
    [InlineData("converse", Tier.Fast)]
    [InlineData("consolidate", Tier.Fast)]
    [InlineData("translate_texts", Tier.Fast)]
    [InlineData("describe_art", Tier.Balanced)]
    [InlineData("write_persona", Tier.Balanced)]
    [InlineData("split_origin", Tier.Balanced)]
    [InlineData("write_origin", Tier.Strong)]
    [InlineData("something_else", Tier.Balanced)]
    public void Each_request_name_has_a_tier_and_an_unknown_one_is_balanced(string name, Tier tier)
    {
        Assert.Equal(tier, Tiers.Of(name));
    }

    [Fact]
    public void Tier_wire_names_are_the_lower_case_words()
    {
        Assert.Equal(["fast", "balanced", "strong"], Tiers.All.Select(Tiers.WireName));
        Assert.Equal(new TierModelWire("fast", "haiku", "Haiku"), new TierModel(Tier.Fast, "haiku", "Haiku").ToWire());
    }

    [Fact]
    public void ChatGpt_takes_the_newest_slug_carrying_each_tier_word_and_the_listing_s_first_as_default()
    {
        var table = ChatGptTiers.Table([("gpt-6.1-sol", "GPT-6.1 Sol"), ("gpt-6-astra", "GPT-6 Astra"), ("gpt-6-luna", "GPT-6 Luna"), ("gpt-6.1-luna", "GPT-6.1 Luna"), ("gpt-5.6-terra", "GPT-5.6 Terra")]);

        Assert.Equal(["gpt-6.1-luna", "gpt-6.1-sol", "gpt-6-astra"], table.Select(t => t.Model));
        Assert.Equal(["GPT-6.1 Luna", "GPT-6.1 Sol", "GPT-6 Astra"], table.Select(t => t.Name));
        Assert.Equal(Tiers.All, table.Select(t => t.Tier));
    }

    [Fact]
    public void A_tier_the_account_does_not_list_falls_back_to_the_default()
    {
        var table = ChatGptTiers.Table([("gpt-6.1-sol", "GPT-6.1 Sol"), ("gpt-6-luna", "GPT-6 Luna")]);
        Assert.Equal("gpt-6.1-sol", Tiers.ModelFor(table, "write_origin"));
        Assert.Equal("gpt-6-luna", Tiers.ModelFor(table, "converse"));
        Assert.Empty(ChatGptTiers.Table([]));
        Assert.Equal("", Tiers.ModelFor([], "converse"));
    }

    [Fact]
    public void The_known_listing_stands_in_and_carries_every_tier_word()
    {
        var table = ChatGptTiers.Table(ChatGptTiers.Known);
        Assert.Equal(["gpt-6-luna", "gpt-6.1-sol", "gpt-6-astra"], table.Select(t => t.Model));
        Assert.Equal(3, ChatGptTiers.Known.Count);
    }

    [Fact]
    public void A_word_counts_only_as_a_whole_dash_separated_token()
    {
        var table = ChatGptTiers.Table([("gpt-6-sol", "Sol"), ("gpt-6-lunatic", "Lunatic"), ("gpt-6-Luna", "Luna")]);
        Assert.Equal("gpt-6-Luna", Tiers.ModelFor(table, "converse"));
    }

    [Fact]
    public void Claude_aliases_step_down_past_a_refused_one_and_never_name_fable()
    {
        Assert.Equal(["haiku", "sonnet", "opus"], ClaudeTiers.Table().Select(t => t.Model));
        Assert.Equal(["haiku", "sonnet", "sonnet"], ClaudeTiers.Table(["opus"]).Select(t => t.Model));
        Assert.Equal(["haiku", "haiku", "haiku"], ClaudeTiers.Table(["opus", "sonnet"]).Select(t => t.Model));
        Assert.Equal(["haiku", "haiku", "opus"], ClaudeTiers.Table(["sonnet"]).Select(t => t.Model));
        Assert.DoesNotContain(ClaudeTiers.Table(["haiku", "sonnet", "opus"]), t => t.Model is "fable" or "best");
    }

    [Fact]
    public void The_fallback_is_the_first_different_model_below_the_job_s_tier()
    {
        var full = ClaudeTiers.Table();
        Assert.Equal("sonnet", Tiers.FallbackFor(full, "write_origin"));
        Assert.Equal("haiku", Tiers.FallbackFor(full, "describe_art"));
        Assert.Equal("", Tiers.FallbackFor(full, "converse"));

        var stepped = ClaudeTiers.Table(["opus"]);
        // strong stepped down onto sonnet, so its fallback is the tier below that
        Assert.Equal("haiku", Tiers.FallbackFor(stepped, "write_origin"));
    }

    [Fact]
    public void Efforts_follow_the_request_name()
    {
        Assert.Equal("low", Efforts.Effort("converse"));
        Assert.Equal("low", Efforts.Effort("consolidate"));
        Assert.Equal("low", Efforts.Effort("translate_texts"));
        Assert.Equal("medium", Efforts.Effort("write_origin"));
        Assert.Null(Efforts.Effort("describe_art"));
        Assert.Equal("low", Efforts.Verbosity("converse"));
        Assert.Null(Efforts.Verbosity("write_origin"));
        Assert.Equal("medium", Efforts.ClaudeEffort("write_origin"));
        Assert.Equal("low", Efforts.ClaudeEffort("describe_art"));
        Assert.Contains("low", Efforts.EffortLadder);
    }
}
