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

    [Fact]
    public void The_custom_server_record_is_what_the_setup_knows_until_its_server_reports()
    {
        var setup = new CustomServerSetup(() => null);
        Assert.False(setup.SetUp);

        setup.Observe(Accounts(chatGptSignedIn: false, address: "http://127.0.0.1:50062"));
        Assert.True(setup.SetUp);
        Assert.Equal(("http://127.0.0.1:50062", "qwen-local"), (setup.KnownAddress, setup.KnownModel));

        setup.Observe(Status("chatgpt", "player@example.com", needsLogin: false));
        Assert.Equal("http://127.0.0.1:50062", setup.KnownAddress);

        setup.Observe(new ProviderStatusWire("custom", true, "http://box:8080", "m2", 0, 0, 0, "ok", "", "", false));
        Assert.Equal(("http://box:8080", "m2"), (setup.KnownAddress, setup.KnownModel));
    }
}
