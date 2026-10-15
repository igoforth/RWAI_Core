using System.Runtime.InteropServices;
using SQLitePCL;

namespace AICore.Ledger;

// Loads the SQLite native library from an explicit path and installs it as SQLitePCLRaw's provider, once per process.
// The mod ships one library per platform under <ModRoot>/1.7/Native/<rid>/; tests point at the NuGet runtimes folder.
// With the dynamic_cdecl provider nothing in the merged assembly carries a DllImport, so neither the game's working
// directory nor the system search path takes part. A failure is remembered and reported, never thrown at callers:
// the ledger is then unavailable and the mod runs without it.
public static class SqliteNative
{
    private static readonly Lock gate = new();
    private static bool attempted;
    private static string? failure;

    public static bool Available
    {
        get
        {
            lock (gate) return attempted && failure is null;
        }
    }

    // Why the load failed, or null while it has not been attempted or succeeded.
    public static string? Failure
    {
        get
        {
            lock (gate) return failure;
        }
    }

    public static string RuntimeIdentifier => (OperatingSystem.IsWindows(), OperatingSystem.IsMacOS(), RuntimeInformation.ProcessArchitecture) switch
    {
        (true, _, Architecture.X64) => "win-x64",
        (_, true, Architecture.Arm64) => "osx-arm64",
        (_, true, Architecture.X64) => "osx-x64",
        (false, false, Architecture.X64) => "linux-x64",
        _ => throw new PlatformNotSupportedException(RuntimeInformation.RuntimeIdentifier),
    };

    public static string LibraryFileName => OperatingSystem.IsWindows() ? "e_sqlite3.dll"
        : OperatingSystem.IsMacOS() ? "libe_sqlite3.dylib"
        : "libe_sqlite3.so";

    // The shipped layout: <modRoot>/1.7/Native/<rid>/<library>.
    public static string ModLibraryPath(string modRoot)
    {
        ArgumentNullException.ThrowIfNull(modRoot);
        return Path.Combine(modRoot, "1.7", "Native", RuntimeIdentifier, LibraryFileName);
    }

    // Loads the library at the path and installs the provider. The first call decides for the process; later calls
    // return the same answer whatever path they pass, because SQLitePCLRaw accepts one provider per process.
    public static bool Initialize(string libraryPath)
    {
        ArgumentNullException.ThrowIfNull(libraryPath);
        lock (gate)
        {
            if (attempted) return failure is null;
            attempted = true;
            try
            {
                var adapter = new NativeLibraryAdapter(libraryPath);
                SQLite3Provider_dynamic_cdecl.Setup("e_sqlite3", adapter);
                raw.SetProvider(new SQLite3Provider_dynamic_cdecl());
                raw.FreezeProvider();
                LogTool.Message($"SQLite {raw.sqlite3_libversion().utf8_to_string()} loaded from {libraryPath}");
                return true;
            }
            catch (Exception ex)
            {
                failure = $"{ex.GetType().Name}: {ex.Message} ({libraryPath})";
                LogTool.Error($"SQLite native library could not be loaded; the ledger is unavailable. {failure}");
                return false;
            }
        }
    }

    private sealed class NativeLibraryAdapter(string path) : IGetFunctionPointer
    {
        private readonly nint library = NativeLibrary.Load(path);

        public nint GetFunctionPointer(string name) => NativeLibrary.TryGetExport(library, name, out var address) ? address : 0;
    }
}
