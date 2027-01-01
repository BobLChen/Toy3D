using System.Numerics;
using Toy3D.Core.Geometry;
using static Verify;

internal static class GeometryCases
{
    public static void Run()
    {
        var random = new Random(311);
        for (int i = 0; i < 1024; i++)
        {
            float Sample() => random.NextSingle() * 2 - 1;
            var local = new Transform3(new(Sample(), Sample(), Sample()), new(Sample(), Sample(), Sample(), Sample()),
                new(Sample(), Sample(), Sample()));
            var expected = Matrix4x4.CreateScale(local.Scale) *
                Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(local.Rotation)) * Matrix4x4.CreateTranslation(local.Position);
            Check(expected == local.Matrix);
        }
        var axisAligned = new Transform3(new(2, -3, 4), Quaternion.Identity, new(-2, 0.5f, 7));
        Check(axisAligned.Matrix == Matrix4x4.CreateScale(axisAligned.Scale) * Matrix4x4.CreateTranslation(axisAligned.Position));
        Throws<ArgumentException>(() => _ = (axisAligned with { Scale = Vector3.Zero }).Matrix);
        Throws<ArgumentException>(() => _ = (axisAligned with { Position = new(float.NaN, 0, 0) }).Matrix);
        var box = new Bounds(-Vector3.One, Vector3.One);
        var rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2);
        var pose = new Transform3(new(1, 2, 3), rotation, new(-2, 1, 3));
        var matrix = pose.Matrix;
        Check(Close(Vector3.Transform(Vector3.UnitX, matrix), new(1, 0, 3)));
        Check(Close(Vector3.Transform(Vector3.UnitY, Transform3.FromMatrix(matrix).Matrix), new(0, 2, 3)));
        Check(Close(box.Transform(matrix).Min, Vector3.Zero));
        Check(Close(box.Transform(matrix).Max, new(2, 4, 6)));
        Throws<ArgumentException>(() => Transform3.FromMatrix(Matrix4x4.Identity with { M12 = 0.75f }));
        Throws<ArgumentException>(() => _ = default(Transform3).Matrix);
        Throws<ArgumentException>(() => _ = Transform3.Inverse(default));
        Throws<ArgumentException>(() => new Bounds(Vector3.One, Vector3.Zero));
        Throws<ArgumentException>(() => new Ray3(default, default));
        var ray = new Ray3(new(0, 0, 3), -Vector3.UnitZ);
        Check(ray.Intersect(box, out float distance) && distance == 2);
        Check(new Ray3(default, Vector3.UnitX).Intersect(box, out distance) && distance == 0);
        Check(!new Ray3(new(2, 0, 3), -Vector3.UnitZ).Intersect(box, out _));
        Check(!new Ray3(new(0, 0, 3), Vector3.UnitZ).Intersect(box, out _));
        Vector3 a = new(-1, 1, 0), b = new(1, 1, 0), c = new(0, -1, 0);
        Check(ray.Intersect(a, b, c, out distance) && distance == 3);
        Check(ray.Intersect(c, b, a, out _));
        Check(!ray.Intersect(a, a, c, out _));
        Check(!new Ray3(new(0.9f, -0.9f, 3), -Vector3.UnitZ).Intersect(a, b, c, out _));
        foreach (float scale in new[] { .001f, 1, 65536 })
        foreach (float slope in new[] { 0f, 5e-8f, 1e-7f, 2e-7f, .5f })
        {
            var grazing = new Ray3(new Vector3(0, .25f, slope * .25f) * scale, new(1, 0, -slope));
            bool hit = grazing.Intersect(default, Vector3.UnitX * scale, Vector3.UnitY * scale, out distance);
            Check(hit == (slope > 1e-7f));
            if (hit) Check(MathF.Abs(distance / scale - .25f * MathF.Sqrt(1 + slope * slope)) < 1e-6f);
            else Check(distance == 0);
        }
        foreach (bool ortho in new[] { false, true })
        foreach (float aspect in new[] { 0.6f, 1, 1.777f, 3 })
        {
            var view = new CameraView(Matrix4x4.CreateTranslation(0, 0, 4), aspect, 0.25f, 24, ortho ? 6 : 1, ortho);
            Check(view.Frustum.Intersects(box));
            Check(!view.Frustum.Intersects(box.Transform(Matrix4x4.CreateTranslation(0, 0, 6))));
            Check(!view.Frustum.Intersects(box.Transform(Matrix4x4.CreateTranslation(0, 0, -22))));
            Check(!view.Frustum.Intersects(box.Transform(Matrix4x4.CreateTranslation(30, 0, 0))));
            Check(!view.Frustum.Intersects(box.Transform(Matrix4x4.CreateTranslation(0, -30, 0))));
            Check(Close(view.Project(new(0, 0, 3.75f)), new(0.5f, 0.5f, 0)));
            Check(Close(view.Project(new(0, 0, -20)), new(0.5f, 0.5f, 1)));
            Check(view.Project(Vector3.UnitY).Y < 0.5f);
            Check(Close(view.Ray(new(0.5f)).Direction, -Vector3.UnitZ));
            for (int i = 0; i < 100; i++)
            {
                var point = new Vector3(i / 99f, (i % 7) / 7f, i / 100f);
                if (!Close(view.Project(view.Unproject(point)), point)) throw new Exception($"Projection mismatch at {point}");
            }
        }
        Throws<ArgumentException>(() => new CameraView(default, 1, 1, 2, 1));
        Throws<ArgumentOutOfRangeException>(() => new CameraView(Matrix4x4.Identity, 1, 2, 1, 1));
    }

    private static bool Close(Vector3 a, Vector3 b) => Vector3.Distance(a, b) < 0.0001f;
}
