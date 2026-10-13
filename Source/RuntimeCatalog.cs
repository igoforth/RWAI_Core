using System.Text.RegularExpressions;

namespace AICore;

// A file published as a GitHub release asset. NamePattern is matched against asset names from the
// start, like Python's re.match, and the first matching asset of the latest release wins.
public sealed record ReleaseAsset(string Repo, Regex NamePattern, string FileName, long ExpectedBytes);

public sealed record ModelSpec(Uri Url, string FileName, AICoreSettings.ModelSize Size, long ExpectedBytes);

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
        new Regex(@"^llamafile-\d+\.\d+\.\d+", RegexOptions.CultureInvariant, RegexTimeout),
        OperatingSystem.IsWindows() ? "llamafile.exe" : "llamafile",
        370_000_000);

    public static readonly ReleaseAsset Server = new(
        ServerRepo,
        new Regex(@"^AIServer\.pyz", RegexOptions.CultureInvariant, RegexTimeout),
        "AIServer.pyz",
        103_300_000);

    public const string VersionFileName = ".version";

    public static readonly ModelSpec Mini = new(
        new Uri("https://huggingface.co/bartowski/Phi-3-mini-4k-instruct-v0.3-GGUF/resolve/main/Phi-3-mini-4k-instruct-v0.3-Q4_K_M.gguf"),
        "Phi-3-mini-4k-instruct-v0.3-Q4_K_M.gguf",
        AICoreSettings.ModelSize.MINI,
        2_390_000_000);

    // HuggingFace is unreachable from mainland China; ModelScope mirrors the mini model only.
    public static readonly ModelSpec MiniChina = new(
        new Uri("https://modelscope.cn/api/v1/models/OllmOne/Phi-3-mini-4k-instruct-gguf/repo?Revision=master&FilePath=Phi-3-mini-4k-instruct-q4.gguf"),
        "Phi-3-mini-4k-instruct-q4.gguf",
        AICoreSettings.ModelSize.MINI,
        2_320_000_000);

    // There is no Phi-3-small GGUF, so the small tier is a heavily quantized medium.
    public static readonly ModelSpec Small = new(
        new Uri("https://huggingface.co/bartowski/Phi-3-medium-128k-instruct-GGUF/resolve/main/Phi-3-medium-128k-instruct-IQ2_XS.gguf"),
        "Phi-3-medium-128k-instruct-IQ2_XS.gguf",
        AICoreSettings.ModelSize.SMALL,
        4_130_000_000);

    public static readonly ModelSpec Medium = new(
        new Uri("https://huggingface.co/bartowski/Phi-3-medium-128k-instruct-GGUF/resolve/main/Phi-3-medium-128k-instruct-Q4_K_M.gguf"),
        "Phi-3-medium-128k-instruct-Q4_K_M.gguf",
        AICoreSettings.ModelSize.MEDIUM,
        8_570_000_000);

    public static bool UsesChineseDomains(SupportedLanguage language) =>
        language is SupportedLanguage.ChineseSimplified or SupportedLanguage.ChineseTraditional;

    // Chinese-language players always get the ModelScope mini model; everyone else gets the tier they
    // chose. CUSTOM downloads the mini model so a working runtime exists until a custom file is dropped in.
    public static ModelSpec SelectModel(AICoreSettings.ModelSize size, bool useChineseDomains)
    {
        if (useChineseDomains) return MiniChina;
        return size switch
        {
            AICoreSettings.ModelSize.MEDIUM => Medium,
            AICoreSettings.ModelSize.SMALL => Small,
            _ => Mini,
        };
    }
}
