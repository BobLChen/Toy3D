using System.Numerics;
using Toy3D.Core.Geometry;
using static Toy3D.Scenes.PhysX;

namespace Toy3D.Scenes;

public sealed partial class PhysicsWorld
{
    // Actor ids change when shape, layer, scale or mesh revision changes. Retain the actual pose as well:
    // a rotation can change walkability without changing the world-space bounding box.
    internal readonly record struct NavigationGeometry(Pose Pose, Bounds Bounds);

    internal void CaptureGeometry(int layers, Dictionary<uint, NavigationGeometry> snapshot)
    {
        snapshot.Clear();
        if (_native == null) return;
        CheckThread();
        foreach (var actor in _actors.Values)
        {
            var shape = actor.Definition;
            if ((shape.Layer & (uint)layers) == 0 || (shape.Flags & Options.Trigger) != 0 ||
                !Available(actor.Collider) || actor.Collider.IsTrigger) continue;
            var pose = actor.Last.Pose;
            var d = shape.Dimensions;
            Bounds local;
            if (actor.Mesh is { } key)
            {
                var box = _meshes[key].Bounds;
                local = new(box.Min * d, box.Max * d);
            }
            else
            {
                var extent = shape.Shape switch
                {
                    ColliderShape.Sphere => new Vector3(d.X),
                    ColliderShape.Capsule => new Vector3(d.X, d.X + d.Y, d.X),
                    _ => d,
                };
                local = new(-extent, extent);
            }
            var matrix = Matrix4x4.CreateFromQuaternion(pose.Rotation);
            matrix.Translation = Vector3.Transform(shape.Center, pose.Rotation) + pose.Position;
            snapshot.Add(actor.Id, new(pose, local.Transform(matrix)));
        }
    }
}
