using System.Numerics;
using Toy3D.Core;
using Toy3D.Core.Geometry;

namespace Toy3D.UI;

/// <summary>Shared projection for painting and picking. Screen coordinates are framebuffer pixels.</summary>
public readonly struct CanvasPlacement
{
    private readonly Matrix4x4 _inverse;
    private readonly Vector2 _viewport;
    private readonly Vector2 _size;
    public Matrix4x4 Transform { get; }
    public bool DepthTest { get; }

    private CanvasPlacement(Vector2 viewport, Vector2 size, Matrix4x4 transform, bool depthTest)
    {
        if (!(viewport.X > 0 && viewport.Y > 0 && size.X > 0 && size.Y > 0) ||
            !Matrix4x4.Invert(transform, out _inverse)) throw new ArgumentException("Invalid canvas placement.");
        _viewport = viewport;
        _size = size;
        Transform = transform;
        DepthTest = depthTest;
    }

    public static CanvasPlacement Screen(Vector2 viewport, Vector2 size, Vector2 topLeft, float scale = 1) =>
        new(viewport, size, Matrix4x4.CreateScale(2 * scale * size.X / viewport.X, 2 * scale * size.Y / viewport.Y, 1) *
            Matrix4x4.CreateTranslation(new Vector3(2 * topLeft / viewport - Vector2.One, 0)), false);

    /// <summary>Local XY plane, centered on pose. Positive local Y points upward.</summary>
    public static CanvasPlacement World(Vector2 viewport, Vector2 size, CameraView camera,
        Matrix4x4 pose, float width, bool depthTest = true) =>
        new(viewport, size, Matrix4x4.CreateTranslation(-0.5f, -0.5f, 0) *
            Matrix4x4.CreateScale(width, -width * size.Y / size.X, 1) * pose * camera.ViewProjection, depthTest);

    public CanvasLayer Layer(CanvasMesh mesh) =>
        new(mesh, Matrix4x4.CreateScale(1 / _size.X, 1 / _size.Y, 1) * Transform, DepthTest);

    public Vector2 Project(Vector2 local)
    {
        var point = Vector4.Transform(new Vector4(local / _size, 0, 1), Transform);
        return _viewport * 0.5f * (new Vector2(point.X, point.Y) / point.W + Vector2.One);
    }

    /// <summary>Returns coordinates outside the quad too, so that a captured drag can continue.</summary>
    public bool TryLocal(Vector2 screen, out Vector2 local) => TryLocal(screen, out local, out _);

    public bool TryLocal(Vector2 screen, out Vector2 local, out float depth)
    {
        // Solve z(local) = 0 in homogeneous coordinates. Reject points outside the camera depth range.
        var near = Vector4.Transform(new Vector4(2 * screen / _viewport - Vector2.One, 0, 1), _inverse);
        var direction = Vector4.Transform(Vector4.UnitZ, _inverse);
        depth = -near.Z / direction.Z;
        var p = near + direction * depth;
        local = new Vector2(p.X, p.Y) * _size / p.W;
        return depth is >= 0 and <= 1 && p.W > 0 && float.IsFinite(local.LengthSquared());
    }
}
