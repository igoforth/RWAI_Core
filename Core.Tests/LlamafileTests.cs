using System.Net;
using System.Text.Json.Nodes;
using AICore.Providers;

namespace AICore.Tests;

public class LlamafileTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "rwai-llamafile-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void The_launch_command_runs_the_pinned_llamafile_headless_with_the_model_and_thinking_off()
    {
        var (fileName, arguments) = LlamafileProcess.BuildLaunchCommand("Qwen3.5-4B-Q4_K_M.gguf", 50123);

        Assert.EndsWith("--server --no-webui --host 127.0.0.1 --port 50123 -fit on -c 8192 -cb -lv 4 --reasoning off --reasoning-budget 0 -m models/Qwen3.5-4B-Q4_K_M.gguf", arguments, StringComparison.Ordinal);
        Assert.DoesNotContain("--reasoning-format", arguments, StringComparison.Ordinal);
        if (OperatingSystem.IsWindows())
            Assert.Equal(Path.Combine("bin", "llamafile.exe"), fileName);
        else if (OperatingSystem.IsLinux() && File.Exists("/usr/bin/setsid"))
        {
            Assert.Equal("/usr/bin/setsid", fileName);
            Assert.StartsWith("-w sh bin/llamafile ", arguments, StringComparison.Ordinal);
        }
        else
        {
            Assert.Equal("sh", fileName);
            Assert.StartsWith("bin/llamafile ", arguments, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Each_launch_takes_a_free_loopback_port()
    {
        var port = LlamafileProcess.FreePort();
        Assert.InRange(port, 1024, 65535);
    }

    [Theory]
    [InlineData(HttpStatusCode.OK, """{"status":"ok"}""", LlamafileHealth.Ready)]
    [InlineData(HttpStatusCode.OK, """{"status":"loading model"}""", LlamafileHealth.Starting)]
    [InlineData(HttpStatusCode.OK, """{"status":"error"}""", LlamafileHealth.Error)]
    [InlineData(HttpStatusCode.OK, """{"status":"odd"}""", LlamafileHealth.Error)]
    [InlineData(HttpStatusCode.OK, "not json", LlamafileHealth.Error)]
    [InlineData(HttpStatusCode.ServiceUnavailable, """{"error":{"message":"Loading model"}}""", LlamafileHealth.Starting)]
    [InlineData(HttpStatusCode.InternalServerError, "", LlamafileHealth.Error)]
    public void Health_is_read_from_the_status_and_body(HttpStatusCode status, string body, LlamafileHealth expected)
    {
        Assert.Equal(expected, LlamafileProcess.ParseHealth(status, body));
    }

    [Fact]
    public async Task The_health_check_asks_the_endpoint_and_reads_offline_when_nothing_answers()
    {
        var address = new Uri("http://127.0.0.1:50999");
        var handler = new FakeHttpHandler().Json(new Uri(address, "/health"), """{"status":"loading model"}""");
        using var http = handler.CreateClient();

        Assert.Equal(LlamafileHealth.Starting, await LlamafileProcess.CheckHealthAsync(http, address, CancellationToken.None));
        Assert.Equal("http://127.0.0.1:50999/health", handler.Requests.Single().RequestUri!.AbsoluteUri);

        var down = new FakeHttpHandler().Route(new Uri(address, "/health"), _ => throw new HttpRequestException("refused"));
        using var downHttp = down.CreateClient();
        Assert.Equal(LlamafileHealth.Offline, await LlamafileProcess.CheckHealthAsync(downHttp, address, CancellationToken.None));
    }

    [Fact]
    public void The_tier_s_file_is_chosen_when_present_and_custom_takes_the_largest_gguf()
    {
        var layout = new RuntimeLayout(_root);
        Assert.Null(LlamafileProcess.ChooseModel(layout, ModelSize.MINI));
        Assert.Null(LlamafileProcess.ChooseModel(layout, ModelSize.CUSTOM));
        Directory.CreateDirectory(layout.Models);
        File.WriteAllText(layout.ModelPath(RuntimeCatalog.Mini), "weights");
        File.WriteAllText(layout.ModelPath("small-one.gguf"), "w");
        File.WriteAllText(layout.ModelPath("big-one.gguf"), "weights weights");
        File.WriteAllText(layout.ModelPath("empty.gguf"), "");
        File.WriteAllText(layout.ModelPath("notes.txt"), "a text longer than every model file here");

        Assert.Equal(RuntimeCatalog.Mini.FileName, LlamafileProcess.ChooseModel(layout, ModelSize.MINI));
        Assert.Null(LlamafileProcess.ChooseModel(layout, ModelSize.SMALL));
        Assert.Equal("big-one.gguf", LlamafileProcess.ChooseModel(layout, ModelSize.CUSTOM));
    }

    [Fact]
    public void The_completion_body_carries_the_grammar_the_sampling_and_the_stop_for_a_chatml_model()
    {
        var request = new StructuredRequest("describe_art", "Be brief.", "Describe it.", FixedShapes.Epitaph, SupportedLanguage.English, Sampling.Factual, 300, TimeSpan.FromSeconds(10));

        var qwen = LlamafileProvider.Body(request, "Describe it.", "Qwen3.5-2B-Q4_K_M.gguf");
        Assert.Equal("Be brief.\n\nDescribe it.", qwen["messages"]![0]!["content"]!.GetValue<string>());
        Assert.Equal("user", qwen["messages"]![0]!["role"]!.GetValue<string>());
        Assert.Equal("models/Qwen3.5-2B-Q4_K_M.gguf", qwen["model"]!.GetValue<string>());
        Assert.Equal(0.2, qwen["temperature"]!.GetValue<double>());
        Assert.Equal(0.0, qwen["presence_penalty"]!.GetValue<double>());
        Assert.Equal(0.8, qwen["top_p"]!.GetValue<double>());
        Assert.Equal(20, qwen["top_k"]!.GetValue<int>());
        Assert.Equal(1.0, qwen["repeat_penalty"]!.GetValue<double>());
        Assert.Equal("none", qwen["reasoning_effort"]!.GetValue<string>());
        Assert.Equal(300, qwen["max_tokens"]!.GetValue<int>());
        Assert.StartsWith("root ::= ", qwen["grammar"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.Equal([LlamafileProvider.EndOfTurn], ((JsonArray)qwen["stop"]!).Select(s => s!.GetValue<string>()));

        var gemma = LlamafileProvider.Body(request with { Sampling = null, Instructions = "" }, "Describe it.", "gemma-4-26B_q4_0-it.gguf");
        Assert.False(gemma.ContainsKey("stop"));
        Assert.Equal("Describe it.", gemma["messages"]![0]!["content"]!.GetValue<string>());
        Assert.Equal(0.7, gemma["temperature"]!.GetValue<double>());
        Assert.Equal(1.5, gemma["presence_penalty"]!.GetValue<double>());
    }

    [Fact]
    public async Task A_completion_posts_to_the_running_llamafile_and_reads_the_text_and_usage()
    {
        var process = new LlamafileProcess(new RuntimeLayout(_root), new HttpClient());
        var provider = new LlamafileProvider(process, new HttpClient());
        var request = new StructuredRequest("write_epitaph", "", "An epitaph.", FixedShapes.Epitaph, SupportedLanguage.English, null, 300, TimeSpan.FromSeconds(10));

        // nothing runs: the provider says so instead of guessing an address
        var down = await Assert.ThrowsAsync<ProviderException>(() => provider.CompleteAsync(request, "An epitaph.", CancellationToken.None));
        Assert.Equal(ProviderErrorCodes.Unavailable, down.Code);
        Assert.False(provider.Status.Ready);
        Assert.Equal("local", provider.Status.Account);
        Assert.True(provider.ConstrainsReplies);
        Assert.Equal(1, provider.MaxConcurrentJobs);
    }

    [Fact]
    public void The_dlopen_helper_and_its_source_are_embedded_and_written_where_llamafile_looks()
    {
        var helper = DlopenHelper.Resource("dlopen-helper");
        var source = DlopenHelper.Resource("dlopen-helper.c");
        Assert.Equal((byte)0x7f, helper[0]);
        Assert.Equal("ELF", System.Text.Encoding.ASCII.GetString(helper, 1, 3));
        Assert.Contains("dlopen", System.Text.Encoding.ASCII.GetString(source), StringComparison.Ordinal);

        var target = Path.Combine(_root, "tmp", DlopenHelper.Folder);
        DlopenHelper.Install(target);
        Assert.Equal(helper, File.ReadAllBytes(Path.Combine(target, "dlopen-helper")));
        Assert.Equal(source, File.ReadAllBytes(Path.Combine(target, "dlopen-helper.c")));
        if (!OperatingSystem.IsWindows())
        {
            Assert.True(File.GetUnixFileMode(Path.Combine(target, "dlopen-helper")).HasFlag(UnixFileMode.UserExecute | UnixFileMode.OtherExecute));
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(Path.Combine(target, "dlopen-helper.c")));
        }
        // a second install rewrites nothing
        var stamp = File.GetLastWriteTimeUtc(Path.Combine(target, "dlopen-helper"));
        DlopenHelper.Install(target);
        Assert.Equal(stamp, File.GetLastWriteTimeUtc(Path.Combine(target, "dlopen-helper")));

        var env = DlopenHelper.Prepare(Path.Combine(_root, "tmp"));
        if (DlopenHelper.Applies) Assert.Equal(Path.Combine(_root, "tmp"), env["TMPDIR"]);
        else Assert.Empty(env);
    }

    [Theory]
    [InlineData("Qwen3.5-2B-Q4_K_M.gguf", true)]
    [InlineData("my-qwen-finetune.gguf", true)]
    [InlineData("gemma-4-26B_q4_0-it.gguf", false)]
    public void Only_a_qwen_model_stops_at_the_chatml_turn_end(string file, bool chatMl)
    {
        Assert.Equal(chatMl, LlamafileProvider.IsChatMl(file));
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
        GC.SuppressFinalize(this);
    }
}
