using AICore.Bridge;

namespace AICore.Bridge.Tests;

public class RuntimeReportTests
{
    [Fact]
    public void The_payload_carries_every_field_with_camel_case_keys()
    {
        var report = new RuntimeReport("Online", "Online", "AI Server Online", true, "ChatGpt", "chatgpt", new Dictionary<string, string>(StringComparer.Ordinal) { ["fast"] = "gpt-6-luna" }, "small", "0.9.0", "0.0.1.0", "1.7.4980", true,
            new AccountReport(true, "a@b.c", false, "ok", "", "", "gpt-6"));

        var payload = report.ToPayload();

        Assert.Equal("Online", payload["state"]);
        Assert.Equal("chatgpt", payload["providerWireName"]);
        Assert.Equal("gpt-6-luna", Assert.IsAssignableFrom<IReadOnlyDictionary<string, string>>(payload["tierModels"])["fast"]);
        Assert.Equal(true, payload["connected"]);
        var account = Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(payload["account"]);
        Assert.Equal(true, account["signedIn"]);
        Assert.Null(account["limitDetail"]);
        Assert.Equal("gpt-6", account["model"]);
    }

    [Fact]
    public void Replies_carry_success_errors_and_pages()
    {
        var ok = Reply.Ok(("a", 1));
        var error = Reply.Error("bad");
        var page = Reply.Page("items", [1, 2], new PageInfo(0, 2, 5, 2), ("head", 9L));

        Assert.Equal(true, ok["success"]);
        Assert.Equal(1, ok["a"]);
        Assert.Equal(false, error["success"]);
        Assert.Equal("bad", error["error"]);
        Assert.Equal(9L, page["head"]);
        var info = Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(page["page"]);
        Assert.Equal(2, info["nextOffset"]);
        Assert.Equal(5, info["total"]);
    }
}
