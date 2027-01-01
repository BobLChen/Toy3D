using System.Reflection;
using Toy3D.Core.Objects;

namespace Toy3D.Core.Reflection;

[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class EngineTypeAttribute(string name, int version = 1) : Attribute
{
    public string Name { get; } = name;
    public int Version { get; } = version;
}

[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property, Inherited = false)]
public sealed class EnginePropertyAttribute : Attribute
{
    public string? Name { get; init; }
    public string? Label { get; init; }
    public string Group { get; init; } = "";
    public int Order { get; init; }
    public bool Hidden { get; init; }
    public bool ReadOnly { get; init; }
    public bool Transient { get; init; }
    public bool Required { get; init; }
    public double Minimum { get; init; } = double.NegativeInfinity;
    public double Maximum { get; init; } = double.PositiveInfinity;
    public double Step { get; init; } = 1;
}

/// <summary>Scoped to a document or host. No process-wide references to script assemblies.</summary>
public sealed class TypeRegistry
{
    private readonly Dictionary<Type, EngineTypeInfo> _byType;
    private readonly Dictionary<string, EngineTypeInfo> _byName;

    public TypeRegistry()
    {
        _byType = [];
        _byName = new(StringComparer.Ordinal);
    }

    /// <summary>Share immutable descriptors, keeping subsequent registrations local to each registry.</summary>
    public TypeRegistry(TypeRegistry source)
    {
        ArgumentNullException.ThrowIfNull(source);
        _byType = new(source._byType);
        _byName = new(source._byName, StringComparer.Ordinal);
    }

    public int Count => _byType.Count;
    public EngineTypeInfo Get<T>() where T : EngineObject => Get(typeof(T));
    public EngineTypeInfo Get(Type type) => _byType.TryGetValue(type, out var entry)
        ? entry : throw new InvalidOperationException($"Unregistered engine type '{type.Name}'.");
    public EngineTypeInfo Get(string name) => _byName.TryGetValue(name, out var entry)
        ? entry : throw new InvalidDataException($"Unknown object type '{name}'.");

    public EngineTypeInfo Register<T>() where T : EngineObject, new()
    {
        if (_byType.TryGetValue(typeof(T), out var existing)) return existing;
        var entry = new EngineTypeInfo(typeof(T), static () => new T());
        if (!_byName.TryAdd(entry.Name, entry))
            throw new InvalidOperationException($"Duplicate engine type name '{entry.Name}'.");
        _byType.Add(typeof(T), entry);
        return entry;
    }
}

public sealed class EngineTypeInfo
{
    private readonly Dictionary<string, EnginePropertyInfo> _properties = new(StringComparer.Ordinal);
    private readonly EnginePropertyInfo[] _stored;
    internal ReadOnlySpan<EnginePropertyInfo> StoredProperties => _stored;
    internal Func<EngineObject> Factory { get; }
    public Type Type { get; }
    public string Name { get; }
    public int Version { get; }
    public IReadOnlyList<EnginePropertyInfo> Properties { get; }
    public IReadOnlyList<EnginePropertyInfo> InspectorProperties { get; }
    public EnginePropertyInfo this[string name] => _properties[name];
    public bool TryGet(string name, out EnginePropertyInfo? property) => _properties.TryGetValue(name, out property);

    internal EngineTypeInfo(Type type, Func<EngineObject> factory)
    {
        var metadata = type.GetCustomAttribute<EngineTypeAttribute>() ??
            throw new InvalidOperationException($"Missing EngineType on {type.Name}.");
        if (string.IsNullOrWhiteSpace(metadata.Name) || metadata.Version < 1)
            throw new InvalidOperationException($"Invalid engine type declaration on {type.Name}.");
        Type = type;
        Name = metadata.Name;
        Version = metadata.Version;
        Factory = factory;
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public |
            BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        var nullability = new NullabilityInfoContext();
        for (var current = type; current != typeof(EngineObject); current = current!.BaseType)
        {
            foreach (var member in current!.GetMembers(flags))
            {
                if (member.GetCustomAttribute<EnginePropertyAttribute>() is not { } attribute) continue;
                var property = new EnginePropertyInfo(member, attribute, nullability);
                if (!_properties.TryAdd(property.Name, property))
                    throw new InvalidOperationException($"Duplicate property '{property.Name}' on {Name}.");
            }
        }
        var ordered = _properties.Values.OrderBy(p => p.Order).ThenBy(p => p.Name, StringComparer.Ordinal).ToArray();
        _stored = ordered.Any(p => p.Transient) ? ordered.Where(p => !p.Transient).ToArray() : ordered;
        Properties = Array.AsReadOnly(ordered);
        InspectorProperties = Array.AsReadOnly(ordered.Where(p => !p.Hidden).ToArray());
    }
}
