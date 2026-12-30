using System.Numerics;

namespace Toy3D.Core.Geometry;

public readonly record struct CameraView
{
    public Matrix4x4 World { get; }
    public Matrix4x4 View { get; }
    public Matrix4x4 Projection { get; }
    public Matrix4x4 ViewProjection { get; }
    public Matrix4x4 InverseViewProjection { get; }
    public Frustum Frustum { get; }

    public CameraView(Matrix4x4 world, float aspect, float near, float far, float vertical, bool orthographic = false)
    {
        if (!(aspect > 0 && near > 0 && far > near && vertical > 0) ||
            !float.IsFinite(aspect + near + far + vertical))
            throw new ArgumentOutOfRangeException(nameof(aspect), "Invalid camera lens.");
        World = world;
        View = Transform3.Inverse(world);
        var projection = orthographic
            ? Matrix4x4.CreateOrthographic(aspect * vertical, vertical, near, far)
            : Matrix4x4.CreatePerspectiveFieldOfView(vertical, aspect, near, far);
        projection.M22 *= -1;
        Projection = projection;
        ViewProjection = View * Projection;
        InverseViewProjection = Transform3.Inverse(Projection) * world;
        Frustum = new(ViewProjection);
    }

    public Matrix4x4 ViewRelativeTo(Vector3 origin)
    {
        var pose = World;
        pose.Translation -= origin;
        return Transform3.Inverse(pose);
    }

    public Vector3 Project(Vector3 world)
    {
        var ndc = Divide(Vector4.Transform(new Vector4(world, 1), ViewProjection));
        return new(ndc.X * 0.5f + 0.5f, ndc.Y * 0.5f + 0.5f, ndc.Z);
    }

    public Vector3 Unproject(Vector3 screen) => Divide(Vector4.Transform(
        new Vector4(screen.X * 2 - 1, screen.Y * 2 - 1, screen.Z, 1), InverseViewProjection));

    public Ray3 Ray(Vector2 screen)
    {
        var start = Unproject(new(screen, 0));
        return new(start, Unproject(new(screen, 0.5f)) - start);
    }

    private static Vector3 Divide(Vector4 value)
    {
        var point = new Vector3(value.X, value.Y, value.Z) / value.W;
        return Transform3.Finite(point) ? point : throw new ArgumentException("Point at infinity.");
    }
}

public readonly struct Frustum
{
    private readonly Plane _left, _right, _bottom, _top, _near, _far;

    public Frustum(Matrix4x4 vp)
    {
        var x = new Vector4(vp.M11, vp.M21, vp.M31, vp.M41);
        var y = new Vector4(vp.M12, vp.M22, vp.M32, vp.M42);
        var z = new Vector4(vp.M13, vp.M23, vp.M33, vp.M43);
        var w = new Vector4(vp.M14, vp.M24, vp.M34, vp.M44);
        _left = new(w + x);
        _right = new(w - x);
        _bottom = new(w + y);
        _top = new(w - y);
        _near = new(z);
        _far = new(w - z);
    }

    public bool Intersects(Bounds bounds)
    {
        var center = bounds.Center;
        var extent = bounds.Extents;
        return Inside(_left) && Inside(_right) && Inside(_bottom) && Inside(_top) && Inside(_near) && Inside(_far);

        bool Inside(Plane plane) => Plane.DotCoordinate(plane, center) + Vector3.Dot(Vector3.Abs(plane.Normal), extent) >= 0;
    }
}
