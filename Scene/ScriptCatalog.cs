using System.Reflection;
using Toy3D.Core.Reflection;

namespace Toy3D.Scenes;

/// <summary>Only compiled, explicitly attributed components in the scene assembly can be instantiated by a scene.</summary>
public sealed class ScriptEntry
{
    public Type Type { get; }
    internal Action<TypeRegistry> Register { get; }
    private readonly Func<SceneWorld, GameObject, ScriptComponent> _attach;

    private ScriptEntry(Type type, Action<TypeRegistry> register, Func<SceneWorld, GameObject, ScriptComponent> attach)
        => (Type, Register, _attach) = (type, register, attach);

    public bool AttachedTo(GameObject node) => node.Components.Any(c => c.GetType() == Type);
    public ScriptComponent Attach(GameObject node) => _attach(node.Scene, node);

    private static ScriptEntry Describe<T>() where T : ScriptComponent, new() =>
        new(typeof(T), static registry => registry.Register<T>(), static (scene, node) => scene.Add<T>(node));

    internal static IReadOnlyList<ScriptEntry> Discover()
    {
        var factory = typeof(ScriptEntry).GetMethod(nameof(Describe), BindingFlags.Static | BindingFlags.NonPublic)!;
        var types = typeof(SceneSchema).Assembly.GetExportedTypes().Where(t =>
            !t.IsAbstract && !t.ContainsGenericParameters && t.IsSubclassOf(typeof(ScriptComponent)) &&
            t.IsDefined(typeof(EngineTypeAttribute), false)).OrderBy(t => t.FullName, StringComparer.Ordinal);
        return Array.AsReadOnly(types.Select(t =>
        {
            if (t.GetConstructor(Type.EmptyTypes) == null)
                throw new InvalidOperationException($"Gameplay script '{t.FullName}' needs a public default constructor.");
            return (ScriptEntry)factory.MakeGenericMethod(t).Invoke(null, null)!;
        }).ToArray());
    }
}

/// <summary>Presentation scripts may run locally when authoritative gameplay is simulated on a remote machine.</summary>
public abstract class PresentationScript : ScriptComponent
{
}
