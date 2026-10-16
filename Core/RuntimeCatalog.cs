using System.Text.RegularExpressions;

namespace AICore;

// A file published as a GitHub release asset. NamePattern is matched against asset names from the
// start, like Python's re.match, and the first matching asset of the latest release wins.
public sealed record ReleaseAsset(string Repo, Regex NamePattern, string FileName, long ExpectedBytes);

public enum ModelHub
{
    HuggingFace,
    ModelScope,
}

// A GGUF published under the same repo and file name on HuggingFace and on ModelScope; Hub picks which
// one Url points at. Every pick is a vision model, so the mmproj-*.gguf sidecars are never downloaded.
public sealed record ModelSpec(string Repo, string FileName, ModelSize Size, long ExpectedBytes, ModelHub Hub = ModelHub.HuggingFace)
{
    public Uri HuggingFaceUrl => new($"https://huggingface.co/{Repo}/resolve/main/{FileName}");
    public Uri ModelScopeUrl => new($"https://modelscope.cn/api/v1/models/{Repo}/repo?Revision=master&FilePath={FileName}");
    public Uri Url => Hub == ModelHub.ModelScope ? ModelScopeUrl : HuggingFaceUrl;
}

// Everything the mod downloads into the RWAI runtime directory, with the sizes used for progress
// estimates until Content-Length is known.
public static class RuntimeCatalog
{
    public const string UserAgent = "igoforth/RWAILib";
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(1);
    public const string ServerRepo = "igoforth/RWAILib";
    public const string LlamafileRepo = "mozilla-ai/llamafile"; // Mozilla-Ocho/llamafile redirects here since 2026

    public static readonly Uri PythonUrl = new("https://cosmo.zip/pub/cosmos/v/3.9.2/bin/python");
    public const long PythonExpectedBytes = 30_000_000;

    public static string PythonFileName => OperatingSystem.IsWindows() ? "python.exe" : "python";

    public static readonly ReleaseAsset Llamafile = new(
        LlamafileRepo,
        new Regex(@"^llamafile-\d+\.\d+\.\d+$", RegexOptions.CultureInvariant, RegexTimeout),
        OperatingSystem.IsWindows() ? "llamafile.exe" : "llamafile",
        370_000_000);

    public static readonly ReleaseAsset Server = new(
        ServerRepo,
        new Regex(@"^AIServer\.pyz", RegexOptions.CultureInvariant, RegexTimeout),
        "AIServer.pyz",
        103_300_000);

    public const string VersionFileName = ".version";

    // Tiers by the GPU memory they need at an 8k context: file size plus KV cache plus about half a
    // gigabyte. Qwen3.5 covers 100+ languages; the large tier is a mixture-of-experts Gemma 4 with
    // 3.8B active parameters, so it runs faster than its file size suggests.
    public static readonly ModelSpec Mini = new(
        "unsloth/Qwen3.5-2B-GGUF",
        "Qwen3.5-2B-Q4_K_M.gguf",
        ModelSize.MINI,
        1_280_835_840);

    public static readonly ModelSpec Small = new(
        "unsloth/Qwen3.5-4B-GGUF",
        "Qwen3.5-4B-Q4_K_M.gguf",
        ModelSize.SMALL,
        2_740_937_888);

    public static readonly ModelSpec Medium = new(
        "unsloth/Qwen3.5-9B-GGUF",
        "Qwen3.5-9B-Q4_K_M.gguf",
        ModelSize.MEDIUM,
        5_680_522_464);

    public static readonly ModelSpec Large = new(
        "google/gemma-4-26B-A4B-it-qat-q4_0-gguf",
        "gemma-4-26B_q4_0-it.gguf",
        ModelSize.LARGE,
        14_439_363_584);

    public static bool UsesChineseDomains(SupportedLanguage language) =>
        language is SupportedLanguage.ChineseSimplified or SupportedLanguage.ChineseTraditional;

    // HuggingFace is unreachable from mainland China, so Chinese UI languages download the same file from
    // ModelScope. CUSTOM downloads the mini model so a working runtime exists until a custom file is dropped in.
    public static ModelSpec SelectModel(ModelSize size, bool useChineseDomains)
    {
        var model = size switch
        {
            ModelSize.LARGE => Large,
            ModelSize.MEDIUM => Medium,
            ModelSize.SMALL => Small,
            _ => Mini,
        };
        return useChineseDomains ? model with { Hub = ModelHub.ModelScope } : model;
    }

    // Claude Code's native release for one platform, which the server installs for a player who has no copy it can
    // run (2.1.292 on linux-x64; the builds for the other platforms are within a few MB).
    public const long ClaudeCodeExpectedBytes = 251_456_696L;

    // What an install downloads as the catalog estimates it: the runtime files every provider needs (python,
    // llamafile, the server), plus the tier's model for this computer (none for a hosted provider). The welcome
    // quotes these as rounded estimates before the player consents to any download; the sizes that count
    // afterwards are the servers' (installed.json), never these.
    public static long RuntimeFilesBytes => PythonExpectedBytes + Llamafile.ExpectedBytes + Server.ExpectedBytes;

    public static long DownloadBytes(ModelSize? size) =>
        RuntimeFilesBytes + (size is { } tier ? SelectModel(tier, useChineseDomains: false).ExpectedBytes : 0L);

    // The file the server loads for a tier. CUSTOM returns null: the server then takes the largest .gguf
    // under models/, which is whatever the player dropped in.
    public static string? ModelFileFor(ModelSize size) =>
        size == ModelSize.CUSTOM ? null : SelectModel(size, useChineseDomains: false).FileName;
}
