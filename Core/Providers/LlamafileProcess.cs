using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AICore.Diagnostics;

namespace AICore.Providers;

// What llamafile's /health says.
public enum LlamafileHealth
{
    // nothing is listening yet
    Offline,
    Starting,
    Ready,
    Error,
}

// One llamafile server from launch to exit: launched on a free loopback port with the tier's model, watched until
// its health check says the model is loaded, warmed up with one tiny completion, then held until it exits or the
// stop is asked for (SIGINT, then the whole process tree, each wait bounded). While it runs, BaseAddress and ModelFile
// tell the provider where to send completions. stderr goes to RWAI/llamafile.log.
public sealed class LlamafileProcess(RuntimeLayout layout, HttpClient http) : IModelHost
{
    public static readonly TimeSpan HealthInterval = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan HealthTimeout = TimeSpan.FromSeconds(5);
    public const int HealthTries = 36;
    private static readonly TimeSpan WarmUpTimeout = TimeSpan.FromSeconds(180);
    private static readonly TimeSpan StopGrace = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan OrphanTimeout = TimeSpan.FromSeconds(5);
    public const string LogFileName = "llamafile.log";

    // Where the running llamafile listens; null between runs.
    public Uri? BaseAddress { get; private set; }

    // The model file the running llamafile loaded; empty between runs.
    public string ModelFile { get; private set; } = "";

    // True once the health check says the model is loaded and the warm-up answered.
    public bool Ready { get; private set; }

    public async Task<HostExit> RunAsync(ModelSize size, Action<bool> onReady, CancellationToken stopToken)
    {
        ArgumentNullException.ThrowIfNull(onReady);
        var model = ChooseModel(layout, size);
        if (model is null)
        {
            LogTool.Error($"No model file for the {size} tier under {layout.Models}.");
            return HostExit.Failed;
        }
        var port = FreePort();
        var (fileName, arguments) = BuildLaunchCommand(model, port);
        var address = new Uri(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"http://127.0.0.1:{port}"));
        LogTool.Debug($"llamafile launch: {fileName} {arguments}");

        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(stopToken);
        var launch = DevLog.Process.Operation($"{size} {model} :{port}");
        try
        {
            _ = Directory.CreateDirectory(layout.Tmp);
            var log = OpenLog(Path.Combine(layout.Root, LogFileName));
            await using var logLifetime = log.ConfigureAwait(false);
            using var process = new Process { StartInfo = BuildStartInfo(fileName, arguments, layout.Root, DlopenHelper.Prepare(layout.Tmp)) };
            var sink = log;
            process.ErrorDataReceived += (_, args) =>
            {
                if (args.Data is { } line) WriteLine(sink, line);
            };
            process.OutputDataReceived += (_, args) =>
            {
                if (args.Data is { } line) WriteLine(sink, line);
            };
            _ = process.Start();
            process.BeginErrorReadLine();
            process.BeginOutputReadLine();
            _ = launch.Return(process.Id);
            BaseAddress = address;
            ModelFile = model;

            var exited = process.WaitForExitAsync(lifetime.Token);
            try
            {
                var healthy = await WaitForHealthAsync(address, exited, lifetime.Token).ConfigureAwait(false);
                if (healthy)
                {
                    await WarmUpAsync(address, lifetime.Token).ConfigureAwait(false);
                    Ready = true;
                    onReady(true);
                    await exited.ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (stopToken.IsCancellationRequested)
            {
                await StopAsync(process).ConfigureAwait(false);
            }

            if (stopToken.IsCancellationRequested)
            {
                LogTool.Message("llamafile stopped.");
                return HostExit.Stopped;
            }
            if (process.HasExited && process.ExitCode != 0) LogTool.Warning($"llamafile exited with code {process.ExitCode}; see {LogFileName}.");
            else LogTool.Warning("llamafile stopped on its own.");
            return HostExit.Failed;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or PlatformNotSupportedException or IOException)
        {
            _ = launch.Fail(ex);
            LogTool.Error($"Could not start llamafile: {ex}");
            return HostExit.Failed;
        }
        finally
        {
            launch.Dispose();
            Ready = false;
            onReady(false);
            BaseAddress = null;
            ModelFile = "";
        }
    }

    private static StreamWriter OpenLog(string path) => new(path, append: true, Encoding.UTF8) { AutoFlush = true };

    private readonly Lock logGate = new();

    private void WriteLine(StreamWriter log, string line)
    {
        try
        {
            lock (logGate) log.WriteLine(line);
        }
        catch (ObjectDisposedException)
        {
            // the run ended while the process still wrote
        }
    }

    // Polls /health until the model is loaded; false when it reports an error, the process exits or the tries run out.
    private async Task<bool> WaitForHealthAsync(Uri address, Task exited, CancellationToken token)
    {
        for (var attempt = 0; attempt < HealthTries; attempt++)
        {
            if (exited.IsCompleted) return false;
            var health = await CheckHealthAsync(http, address, token).ConfigureAwait(false);
            DevLog.Process.Debug($"health {health}");
            switch (health)
            {
                case LlamafileHealth.Ready:
                    return true;
                case LlamafileHealth.Error:
                    LogTool.Error("llamafile could not load the model; see llamafile.log.");
                    return false;
                default:
                    await Task.WhenAny(exited, Task.Delay(HealthInterval, token)).ConfigureAwait(false);
                    token.ThrowIfCancellationRequested();
                    break;
            }
        }
        LogTool.Error($"llamafile did not become healthy within {HealthTries * HealthInterval.TotalSeconds:0}s.");
        return false;
    }

    // One GET /health, bounded by HealthTimeout.
    public static async Task<LlamafileHealth> CheckHealthAsync(HttpClient http, Uri address, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(address);
        try
        {
            using var bounded = CancellationTokenSource.CreateLinkedTokenSource(token);
            bounded.CancelAfter(HealthTimeout);
            using var response = await http.GetAsync(new Uri(address, "/health"), bounded.Token).ConfigureAwait(false);
            var body = await response.Content.ReadAsStringAsync(bounded.Token).ConfigureAwait(false);
            return ParseHealth(response.StatusCode, body);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            return LlamafileHealth.Offline;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or SocketException)
        {
            return LlamafileHealth.Offline;
        }
    }

    // 200 {"status": "loading model"|"error"|"ok"}; 503 while the weights are still loading; anything else is an error.
    public static LlamafileHealth ParseHealth(HttpStatusCode status, string body)
    {
        ArgumentNullException.ThrowIfNull(body);
        if (status == HttpStatusCode.ServiceUnavailable) return LlamafileHealth.Starting;
        if (status != HttpStatusCode.OK) return LlamafileHealth.Error;
        string? word;
        try
        {
            word = (JsonNode.Parse(body) as JsonObject)?["status"]?.ToString();
        }
        catch (JsonException)
        {
            return LlamafileHealth.Error;
        }
        return word switch
        {
            "ok" => LlamafileHealth.Ready,
            "loading model" => LlamafileHealth.Starting,
            "error" => LlamafileHealth.Error,
            _ => LlamafileHealth.Error,
        };
    }

    // Pays the first-request cost (kernel and graph setup, tens of seconds on a small GPU) before reporting ready.
    private async Task WarmUpAsync(Uri address, CancellationToken token)
    {
        try
        {
            using var bounded = CancellationTokenSource.CreateLinkedTokenSource(token);
            bounded.CancelAfter(WarmUpTimeout);
            var body = new JsonObject { ["messages"] = new JsonArray(new JsonObject { ["role"] = "user", ["content"] = "Hi" }), ["max_tokens"] = 1 };
            using var content = OpenAiChat.Body(body);
            using var response = await http.PostAsync(new Uri(address, OpenAiChat.Completions), content, bounded.Token).ConfigureAwait(false);
            DevLog.Process.Debug($"warm-up answered {(int)response.StatusCode}");
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            LogTool.Warning("llamafile's warm-up request timed out.");
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            LogTool.Warning($"llamafile's warm-up request failed: {ex.Message}");
        }
    }

    private static async Task StopAsync(Process process)
    {
        using var span = DevLog.Process.Operation($"pid {process.Id}");
        try
        {
            if (process.HasExited) return;
            if (ProcessInterruptHelper.SendSigINT(process))
            {
                using var grace = new CancellationTokenSource(StopGrace);
                try
                {
                    await process.WaitForExitAsync(grace.Token).ConfigureAwait(false);
                    _ = span.Return("exited on SIGINT");
                    return;
                }
                catch (OperationCanceledException)
                {
                    LogTool.Warning($"llamafile did not exit after SIGINT within {StopGrace.TotalSeconds:0}s");
                }
            }
            process.Kill(entireProcessTree: true);
            using var orphan = new CancellationTokenSource(OrphanTimeout);
            try
            {
                await process.WaitForExitAsync(orphan.Token).ConfigureAwait(false);
                _ = span.Return("killed");
            }
            catch (OperationCanceledException)
            {
                _ = span.Return("killed, output still open");
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            _ = span.Fail(ex);
            LogTool.Error($"Error stopping llamafile: {ex}");
        }
    }

    // The tier's file, or for CUSTOM the largest .gguf under models/; null when none is there.
    public static string? ChooseModel(RuntimeLayout layout, ModelSize size)
    {
        ArgumentNullException.ThrowIfNull(layout);
        if (RuntimeCatalog.ModelFileFor(size) is { } file) return File.Exists(layout.ModelPath(file)) ? file : null;
        if (!Directory.Exists(layout.Models)) return null;
        return Directory.EnumerateFiles(layout.Models, "*.gguf")
            .Select(path => new FileInfo(path))
            .Where(info => info.Length > 0)
            .OrderByDescending(info => info.Length)
            .Select(info => info.Name)
            .FirstOrDefault();
    }

    // llamafile is upstream llama-server: headless with --server, --no-webui drops the bundled UI, and the chat
    // template comes from the GGUF metadata. Thinking is disabled at launch and again per request, because a grammar
    // is not applied while a thought block is open. -fit on offloads fewer layers when VRAM is short instead of
    // failing to load. Log verbosity 4 records the device list and the layer offload, which is what llamafile.log is
    // for. The binary is a cosmopolitan APE: on Unix it goes through sh, with setsid on Linux so llamafile and
    // anything it spawns form one process group that a single signal reaches.
    public static (string FileName, string Arguments) BuildLaunchCommand(string modelFile, int port)
    {
        ArgumentNullException.ThrowIfNull(modelFile);
        var flags = string.Create(System.Globalization.CultureInfo.InvariantCulture,
            $"--server --no-webui --host 127.0.0.1 --port {port} -fit on -c 8192 -cb -lv 4 --reasoning off --reasoning-budget 0 -m models/{modelFile}");
        if (OperatingSystem.IsWindows()) return (Path.Combine("bin", RuntimeCatalog.Llamafile.FileName), flags);
        var command = "bin/" + RuntimeCatalog.Llamafile.FileName + " " + flags;
        if (OperatingSystem.IsLinux() && File.Exists("/usr/bin/setsid")) return ("/usr/bin/setsid", "-w sh " + command);
        return ("sh", command);
    }

    internal static ProcessStartInfo BuildStartInfo(string fileName, string arguments, string workingDirectory, IReadOnlyDictionary<string, string> environment)
    {
        var info = new ProcessStartInfo
        {
            FileName = fileName,
            Arguments = arguments,
            WorkingDirectory = workingDirectory,
            RedirectStandardInput = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var (key, value) in environment) info.Environment[key] = value;
        return info;
    }

    public static int FreePort()
    {
        using var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return port;
    }
}
