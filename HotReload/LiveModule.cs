using System.Reflection;

namespace Toy3D.HotReload;

public static class ScriptSources
{
    // Exactly one owner of each edit. The CLI or VS manages its own metadata/IL/PDB deltas.
    public static bool Native { get; } = Environment.GetEnvironmentVariable("DOTNET_WATCH") == "1" ||
        Environment.GetEnvironmentVariable("TOY3D_HOT_RELOAD") != "scripts";

    public static string Root { get; } = typeof(ScriptSources).Assembly
        .GetCustomAttributes<AssemblyMetadataAttribute>().Single(a => a.Key == "ScriptsRoot").Value!;
}

public sealed class LiveModule<T> : IDisposable where T : Delegate
{
    private readonly LiveAssembly _assembly;

    public LiveModule(string directory, string type, string method, Action<Action> post,
        Action<T> install, Action<string, bool> report)
    {
        _assembly = new LiveAssembly(directory, type, post, (assembly, _) =>
        {
            var entry = assembly.GetType(type, throwOnError: true)!;
            var target = entry.GetMethod(method, BindingFlags.Public | BindingFlags.Static)
                ?? throw new MissingMethodException(type, method);
            install(target.CreateDelegate<T>());
        }, report);
    }

    public void Dispose() => _assembly.Dispose();
}
