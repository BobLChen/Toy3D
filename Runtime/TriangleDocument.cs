using Toy3D.Assets;
using Toy3D.Core.Objects;
using Toy3D.Core.Reflection;
using Toy3D.Core.Serialization;
using Toy3D.Shaders;

namespace Toy3D;

[EngineType("Toy3D.Triangle")]
public sealed class TriangleObject : EngineObject
{
    [EngineProperty(Group = "Transform", Label = "Position", Order = 0, Minimum = -2, Maximum = 2, Step = 0.05)]
    public decimal X { get; set; }
    [EngineProperty(Group = "Transform", Label = "Position", Order = 1, Minimum = -2, Maximum = 2, Step = 0.05)]
    public decimal Y { get; set; }
    [EngineProperty(Group = "Transform", Order = 2, Minimum = -360, Maximum = 360, Step = 5)]
    public decimal Rotation { get; set; }
    [EngineProperty(Group = "Transform", Order = 3, Minimum = 0.01, Maximum = 10, Step = 0.05)]
    public decimal Scale { get; set; } = 1;
    [EngineProperty] public bool Visible { get; set; } = true;
    [EngineProperty(Hidden = true)] public string[] Keywords { get; internal set; } = [];

    public TriangleTransform Transform(float zoom = 1) =>
        new((float)X * zoom, (float)Y * zoom, (float)Scale * zoom, (float)Rotation);
}

/// <summary>The current sample has one triangle. Both hosts use the same document and shader selection.</summary>
public sealed class TriangleDocument : IDisposable
{
    private readonly ObjectSerializer _serializer;
    private ObjectStore _objects = new();
    private readonly AssetManager _assets = new();
    private AssetLease<ShaderVariant>? _variant;
    public EngineTypeInfo Schema { get; }
    public TriangleObject Triangle { get; private set; }
    public ShaderVariant Variant => (_variant ??= _assets.BuiltInShader("triangle")).Value;

    public TriangleDocument()
    {
        var types = new TypeRegistry();
        Schema = types.Register<TriangleObject>();
        _serializer = new ObjectSerializer(types, maxBytes: 64 * 1024, maxObjects: 1, maxElements: 1024);
        Triangle = _objects.Create<TriangleObject>("Triangle");
    }

    public void SelectVariant(ShaderVariant variant) => SelectKeywords(variant.Interface.Definition.EnabledKeywords);

    public ShaderVariant SelectKeywords(IReadOnlyCollection<string>? keywords = null)
    {
        var next = _assets.BuiltInShader("triangle", keywords);
        _variant?.Dispose();
        _variant = next;
        Triangle.Keywords = next.Value.Interface.Definition.EnabledKeywords;
        return next.Value;
    }

    public void Save(string path)
    {
        Triangle.Keywords = Variant.Interface.Definition.EnabledKeywords;
        _serializer.Save(path, _objects);
    }

    public void Load(string path)
    {
        ObjectDisposedException.ThrowIf(!Triangle.IsAlive, this);
        var candidate = _serializer.Load(path);
        try
        {
            if (candidate.Objects.SingleOrDefault() is not TriangleObject triangle)
                throw new InvalidDataException("Expected one triangle.");
            // Resolve persisted keyword names before replacing any live state.
            var variant = _assets.BuiltInShader("triangle", triangle.Keywords);
            _variant?.Dispose();
            _objects.Dispose();
            _objects = candidate;
            Triangle = triangle;
            _variant = variant;
        }
        catch
        {
            candidate.Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        _variant?.Dispose();
        _assets.Dispose();
        _objects.Dispose();
    }
}
