using AICore.Providers;

namespace AICore.Tests;

// What the strip and the card know about the hosted accounts, from the records every hello reports and from
// the running provider's status, with no server behind the transport func.
public class AccountStateTests
{
    private static ProviderStatusWire Status(string name, string account, bool needsLogin, string limit = "ok") =>
        new(name, !needsLogin, account, "gpt-a", 1, 10, 5, limit, "", "", needsLogin);

    private static Dictionary<string, ProviderAccountWire> Accounts(bool chatGptSignedIn, string address = "") => new(StringComparer.Ordinal)
    {
        ["chatgpt"] = new("chatgpt", chatGptSignedIn, chatGptSignedIn ? "player@example.com" : "", "", ""),
        ["custom"] = new("custom", address.Length > 0, address, address.Length > 0 ? "qwen-local" : "", ""),
    };

    [Fact]
    public void The_chatgpt_record_reported_by_any_server_is_what_the_account_knows()
    {
        var account = new ChatGptAccount(() => null);
        Assert.False(account.SignedIn);

        account.Observe(Accounts(chatGptSignedIn: true));

        Assert.True(account.SignedIn);
        Assert.Equal("player@example.com", account.AccountName);
        Assert.False(account.Limited);
        Assert.Null(account.Live);
    }

    [Fact]
    public void The_chatgpt_servers_live_status_replaces_the_record_and_another_providers_does_not()
    {
        var account = new ChatGptAccount(() => null);
        account.Observe(Accounts(chatGptSignedIn: true));

        account.Observe(Status("local", "local", needsLogin: false));
        Assert.True(account.SignedIn);

        account.Observe(Status("chatgpt", "player@example.com", needsLogin: false, limit: "plan_cap"));
        Assert.True(account.SignedIn);
        Assert.True(account.Limited);

        account.Observe(Status("chatgpt", "", needsLogin: true));
        Assert.False(account.SignedIn);
        Assert.Equal("", account.AccountName);
    }

    [Fact]
    public void A_record_without_the_plan_permission_keeps_the_email_but_is_not_signed_in()
    {
        var account = new ChatGptAccount(() => null);

        account.Observe(new Dictionary<string, ProviderAccountWire>(StringComparer.Ordinal) { ["chatgpt"] = new("chatgpt", false, "player@example.com", "", "") });

        Assert.False(account.SignedIn);
        Assert.Equal("player@example.com", account.AccountName);
    }

    // A server the player runs as the setup reads it, with no network behind the provider.
    private sealed class FakeCustomServer : ICustomServerSetup
    {
        public ProviderStatus Status { get; set; } = new("custom", false, "", "", NeedsLogin: true);

        public ProviderConfigResult Record { get; set; } = new("", "", false, null, null);

        public IReadOnlyList<ProviderModelWire> Models { get; set; } = [];

        public List<(string Address, string? Key, string Model)> Configured { get; } = [];

        public Task LoadAsync(CancellationToken token) => Task.CompletedTask;

        public Task<ProviderStatus> ConfigureAsync(string address, string? key, string model, CancellationToken token)
        {
            Configured.Add((address, key, model));
            Record = new ProviderConfigResult(address, model.Length > 0 ? model : "first-listed", key is null ? Record.HasKey : key.Length > 0, "json_schema", false);
            Status = new ProviderStatus("custom", true, address, Record.Model);
            Models = [new ProviderModelWire("first-listed", "First")];
            return Task.FromResult(Status);
        }
    }

    [Fact]
    public void The_custom_server_record_is_what_the_setup_knows_and_the_live_status_only_while_it_runs()
    {
        var active = false;
        var fake = new FakeCustomServer();
        var setup = new CustomServerSetup(() => fake, () => active);
        Assert.False(setup.SetUp);
        Assert.Null(setup.Live);

        fake.Record = new ProviderConfigResult("http://127.0.0.1:50062", "qwen-local", true, null, null);
        Assert.True(setup.SetUp);
        Assert.Equal(("http://127.0.0.1:50062", "qwen-local"), (setup.KnownAddress, setup.KnownModel));

        fake.Status = new ProviderStatus("custom", true, "http://127.0.0.1:50062", "qwen-local");
        Assert.Null(setup.Live);
        active = true;
        Assert.Equal("http://127.0.0.1:50062", setup.Live!.Account);
        Assert.Equal("ok", setup.Live.Limit);
    }

    [Fact]
    public void Check_saves_the_fields_through_the_provider_and_takes_back_what_it_settled_on()
    {
        var fake = new FakeCustomServer();
        var setup = new CustomServerSetup(() => fake) { Address = " box:8080 ", Key = "k3y", Model = "" };

        setup.Check();
        Assert.True(SpinWait.SpinUntil(() => setup.Current == CustomServerSetup.Phase.Checked, 5000), $"still {setup.Current}");

        Assert.Equal([("box:8080", "k3y", "")], fake.Configured);
        Assert.Equal(("box:8080", "first-listed"), (setup.Address, setup.Model));
        Assert.True(setup.HasKey);
        Assert.Null(setup.Key);
        Assert.Equal("first-listed", setup.Models.Single().Slug);
        Assert.True(setup.Checked!.Ready);
        Assert.Equal(("box:8080", "first-listed"), (setup.KnownAddress, setup.KnownModel));
        Assert.Equal("", setup.Error);

        setup.Forget();
        Assert.Null(setup.Checked);
        Assert.Empty(setup.Models);
        Assert.Equal(CustomServerSetup.Phase.Idle, setup.Current);
    }

    [Fact]
    public void Without_a_provider_the_setup_reports_that_nothing_runs()
    {
        var setup = new CustomServerSetup(() => null) { Address = "box" };
        setup.Check();
        Assert.True(SpinWait.SpinUntil(() => setup.Current == CustomServerSetup.Phase.Failed, 5000), $"still {setup.Current}");
        Assert.NotEqual("", setup.Error);
        Assert.False(setup.SetUp);
    }
}
