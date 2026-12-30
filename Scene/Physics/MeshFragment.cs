using System.Numerics;
using Toy3D.Assets;
using Toy3D.Core.Reflection;

namespace Toy3D.Scenes;

// Save the oriented cuts instead of vertex streams. Replaying a path never needs the other shards.
[EngineType("MeshFragment")]
internal sealed class MeshFragment : Component
{
    [EngineProperty(Hidden = true)] public Vector4[] Cuts { get; set; } = [];
    [EngineProperty(Hidden = true)] public Vector4 Interior { get; set; }

    public MeshData Resolve(AssetManager assets)
    {
        if (Node.Get<MeshFilter>() is not { Shape: Primitive.Imported, Submesh: -1 } filter ||
            Node.Get<Cloth>() != null || filter.Skin != null)
            throw new InvalidDataException("A rigid fragment requires one static mesh.");
        if (filter.Deformed != null) return filter.Deformed;
        using var lease = assets.AcquireMesh(filter.Mesh);
        return filter.Deformed = MeshSlicer.Replay(lease.Value, Cuts, Interior);
    }
}
