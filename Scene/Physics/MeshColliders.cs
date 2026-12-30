using System.Runtime.InteropServices;
using Toy3D.Assets;
using Toy3D.Core.Geometry;
using static Toy3D.Scenes.PhysX;

namespace Toy3D.Scenes;

public sealed partial class PhysicsWorld
{
    private readonly record struct MeshKey(Guid Asset, string Revision, ColliderShape Shape);
    private readonly Dictionary<MeshKey, (nint Handle, int References, Bounds Bounds)> _meshes = [];
    private AssetManager? _assets;
    public int CollisionMeshCount => _meshes.Count;

    private MeshKey? MeshFor(Collider collider)
    {
        if (collider.Shape is not (ColliderShape.TriangleMesh or ColliderShape.ConvexHull)) return null;
        var id = collider.Mesh;
        if (id == Guid.Empty && collider.Node.Get<MeshFilter>() is { Shape: Primitive.Imported } filter) id = filter.Mesh;
        if (id == Guid.Empty || _assets == null || !_assets.Catalog.TryGet(id, out var record) || record.Kind != AssetKind.Model)
            throw new InvalidDataException($"Missing collision mesh for '{collider.Node.Name}'.");
        return new(id, record.Revision, collider.Shape);
    }

    private nint AcquireMesh(MeshKey key)
    {
        if (_meshes.TryGetValue(key, out var existing))
        {
            existing.References++;
            _meshes[key] = existing;
            return existing.Handle;
        }
        using var lease = _assets!.AcquireMesh(key.Asset);
        var mesh = lease.Value;
        nint handle = pxCook(_native!, key.Shape, mesh.Vertices, mesh.Vertices.Length, Marshal.SizeOf<Vertex>(),
            mesh.Indices, mesh.Indices.Length);
        if (handle == 0) throw new InvalidDataException($"PhysX could not cook {key.Shape} for {key.Asset}.");
        // A convex hull can use unreferenced vertices, so include the entire position stream.
        var bounds = new Bounds(mesh.Vertices[0].Position, mesh.Vertices[0].Position);
        foreach (var vertex in mesh.Vertices) bounds = bounds.Include(vertex.Position);
        _meshes.Add(key, (handle, 1, bounds));
        return handle;
    }

    private void ReleaseMesh(MeshKey key)
    {
        var mesh = _meshes[key];
        if (--mesh.References > 0) _meshes[key] = mesh;
        else
        {
            _meshes.Remove(key);
            pxForgetMesh(_native!, mesh.Handle);
        }
    }
}
