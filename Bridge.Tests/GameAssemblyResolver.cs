using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;

namespace AICore.Bridge.Tests;

// The mod compiles against the game's assemblies but never ships them. Outside the game the test host
// has to find Assembly-CSharp, UnityStubs, Waylith and their dependencies in the install directory.
internal static class GameAssemblyResolver
{
    [ModuleInitializer]
    internal static void Install()
    {
        var dir = Environment.GetEnvironmentVariable("RIMWORLD_ASSEMBLY_DIR");
        if (string.IsNullOrEmpty(dir))
        {
            dir = typeof(GameAssemblyResolver).Assembly
                .GetCustomAttributes<AssemblyMetadataAttribute>()
                .FirstOrDefault(a => a.Key == "RimWorldAssemblyDir")?.Value;
        }
        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return;

        AssemblyLoadContext.Default.Resolving += (context, name) =>
        {
            if (name.Name is null) return null;
            var candidate = Path.Combine(dir, name.Name + ".dll");
            return File.Exists(candidate) ? context.LoadFromAssemblyPath(candidate) : null;
        };
    }
}
