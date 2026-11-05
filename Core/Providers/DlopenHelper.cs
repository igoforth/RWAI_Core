using System.Resources;

namespace AICore.Providers;

// Gives llamafile a working dlopen() on Linux so its GPU backends can load. llamafile is a cosmopolitan binary; on
// Linux cosmopolitan's dlopen() bootstraps through a tiny helper executable that it compiles with the system cc on
// first use and caches under $TMPDIR/.cosmo. Players rarely have a compiler, in which case llamafile silently runs
// on the CPU. The prebuilt helper (built against glibc 2.17, so it runs on any current distro) and the exact source
// cosmopolitan expects ship as embedded resources and are placed where llamafile looks, with TMPDIR pointing there.
public static class DlopenHelper
{
    public const string Folder = ".cosmo";

    private static readonly (string Name, UnixFileMode Mode)[] Files =
    [
        ("dlopen-helper.c", UnixFileMode.UserRead | UnixFileMode.UserWrite),
        ("dlopen-helper", UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute),
    ];

    public static bool Applies => OperatingSystem.IsLinux() && System.Runtime.InteropServices.RuntimeInformation.OSArchitecture == System.Runtime.InteropServices.Architecture.X64;

    // Installs the helper under <tmp>/.cosmo and returns the environment llamafile is launched with; empty where the
    // helper does not apply.
    public static IReadOnlyDictionary<string, string> Prepare(string tmp)
    {
        ArgumentNullException.ThrowIfNull(tmp);
        if (!Applies) return new Dictionary<string, string>(StringComparer.Ordinal);
        Install(Path.Combine(tmp, Folder));
        return new Dictionary<string, string>(StringComparer.Ordinal) { ["TMPDIR"] = tmp };
    }

    // Writes both files when missing or different.
    public static void Install(string target)
    {
        _ = Directory.CreateDirectory(target);
        foreach (var (name, mode) in Files)
        {
            var data = Resource(name);
            var destination = Path.Combine(target, name);
            if (File.Exists(destination) && File.ReadAllBytes(destination).AsSpan().SequenceEqual(data)) continue;
            File.WriteAllBytes(destination, data);
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(destination, mode);
        }
    }

    internal static byte[] Resource(string name)
    {
        var assembly = typeof(DlopenHelper).Assembly;
        using var stream = assembly.GetManifestResourceStream("AICore.Resources." + name)
            ?? throw new MissingManifestResourceException($"{name} is not embedded in {assembly.GetName().Name}");
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }
}
