using System.Diagnostics;
using System.Numerics;
using Toy3D.Core.Geometry;
using Toy3D.Scenes;
using static Tests;

internal static class TransformCases
{
    internal static void Run()
    {
        using var world = new SceneWorld();
        var parent = world.Create("Head");
        var other = world.Create("Alternative");
        var child = world.Create("Child", parent);
        var leaf = world.Create("Leaf", child);
        parent.Transform.Local = new(new(1, 2, 3), Quaternion.CreateFromYawPitchRoll(.2f, .3f, -.5f), new(1, 2, -1));
        other.Transform.Position = new(75, 6, 8);
        child.Transform.Position = Vector3.One;
        leaf.Transform.Rotation = Quaternion.CreateFromYawPitchRoll(.6f, -.4f, .2f);
        leaf.Transform.Position = new(8, 1, -3);
        AssertWorld(leaf);
        var rng = new Random(317);
        for (int i = 0; i < 320; i++)
        {
            var selected = (i % 4) switch { 0 => parent, 1 => child, 2 => leaf, _ => other };
            float x = rng.NextSingle();
            selected.Transform.Position = new(x, -x, 3 * x);
            if ((i & 1) != 0) selected.Transform.Rotation = Quaternion.CreateFromYawPitchRoll(x, -x, x * .5f);
            if (i % 3 == 0) selected.Transform.Scale = new(1 + x, -2 + x, .25f + x);
            if (i % 5 == 0) world.Reparent(child, child.Parent == parent ? other : parent, false);
            if (i % 2 == 0) AssertWorld(child);
            AssertWorld(leaf);
            AssertWorld(leaf);
        }
        var root = child.Parent!;
        var saved = root.Transform.Local;
        foreach (var invalid in new[]
        {
            saved with { Scale = new(1, 0, 1) },
            saved with { Scale = new(1, 1, float.NegativeInfinity) },
            saved with { Position = new(float.NaN, 1, 2) },
            saved with { Rotation = new(0, 0, 0, 1e-8f) },
            saved with { Rotation = new(float.MaxValue, 0, 0, 1) },
        })
        {
            Reject<ArgumentException>(() => root.Transform.Local = invalid);
            Reject<ArgumentException>(() => _ = invalid.Matrix);
            Check(root.Transform.Local == saved);
        }
        root.Transform.Scale = Vector3.Zero;
        Reject<ArgumentException>(() => _ = leaf.World);
        Reject<ArgumentException>(() => _ = child.World);
        root.Transform.Local = saved;
        AssertWorld(leaf);
        root.Transform.Rotation = new(float.NaN, 0, 0, 1);
        Reject<ArgumentException>(() => _ = leaf.World);
        root.Transform.Local = saved;
        AssertWorld(leaf);

        var offset = world.Create("Offset", leaf);
        for (int i = 0; i < 256; i++)
        {
            offset.Transform.Position = new(rng.NextSingle() * 10, rng.NextSingle() * 10, rng.NextSingle() * -10);
            if (i % 3 == 0) leaf.Transform.Rotation = Quaternion.CreateFromYawPitchRoll(i, i * .4f, -.2f);
            Check(offset.World == offset.Transform.Local.Matrix * leaf.World);
            offset.Transform.Scale = new(-1, .125f, 3);
            Check(offset.World == offset.Transform.Local.Matrix * leaf.World);
            offset.Transform.Scale = Vector3.One;
        }
        offset.Transform.Position = new(float.PositiveInfinity, 1, 2);
        Reject<ArgumentException>(() => _ = offset.World);
        offset.Transform.Position = default;
        Check(offset.World == leaf.World);
        var target = new Vector3(1.25f, 7, -9);
        offset.Transform.Local = new(Vector3.Zero, Quaternion.CreateFromYawPitchRoll(.3f, -.4f, .1f), new(2, -1, .5f));
        var basis = offset.Transform.Local;
        world.SetWorldPosition(offset, target);
        Check(Vector3.Distance(offset.World.Translation, target) < 1e-4f);
        Check(offset.Transform.Rotation == basis.Rotation && offset.Transform.Scale == basis.Scale);
        var moved = offset.Transform.Local;
        Reject<ArgumentException>(() => world.SetWorldPosition(offset, new(1, float.NaN, 1)));
        Reject<ArgumentException>(() => world.SetWorldPosition(offset, new(float.PositiveInfinity, 0, 0)));
        Check(moved == offset.Transform.Local);
        world.Delete(offset);
        Reject<ArgumentException>(() => world.SetWorldPosition(offset, target));

        var copy = world.Duplicate(child);
        var second = world.Nodes.Single(n => n.Parent == copy);
        AssertWorld(second);
        var original = leaf.World;
        copy.Transform.Position += Vector3.One;
        AssertWorld(second);
        Check(leaf.World == original);
        root.Transform.Position -= Vector3.UnitX;
        AssertWorld(leaf);
        AssertWorld(second);
        var bytes = world.Serialize();
        using var reopened = SceneWorld.Deserialize(bytes);
        var restored = reopened.Find<GameObject>(second.Id)!;
        AssertWorld(restored);
        reopened.Find<GameObject>(root.Id)!.Transform.Position += Vector3.One;
        AssertWorld(restored);
        AssertWorld(second);

        var deep = root;
        for (int i = 1; i < 128; i++) deep = world.Create("Branch", deep);
        AssertWorld(deep);
        root.Transform.Position = new(10, 20, 30);
        AssertWorld(deep);
        Benchmark();
    }

    private static void AssertWorld(GameObject node)
    {
        Matrix4x4 expected = Matrix4x4.Identity;
        for (var current = node; current != null; current = current.Parent)
        {
            var tr = current.Transform;
            var local = Matrix4x4.CreateScale(tr.Scale) * Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(tr.Rotation)) *
                Matrix4x4.CreateTranslation(tr.Position);
            expected *= local;
        }
        var actual = node.World;
        for (int row = 0; row < 4; row++)
        for (int col = 0; col < 4; col++)
            Check(Math.Abs(expected[row, col] - actual[row, col]) <= .00002f * Math.Max(1, Math.Abs(expected[row, col])));
    }

    private static void Benchmark()
    {
        using var world = new SceneWorld();
        var nodes = new GameObject[4095];
        for (int i = 0; i < nodes.Length; i++)
        {
            nodes[i] = world.Create("Node", i == 0 ? null : nodes[(i - 1) / 2]);
            nodes[i].Transform.Position = new(1, i % 7, .125f);
        }
        var poses = new Transform3[nodes.Length];
        for (int i = 0; i < poses.Length; i++)
            poses[i] = new(new(i, i % 3, -i), Quaternion.CreateFromYawPitchRoll(i * .1f, .5f, .32f) * 2, new(-1, 1, 1));
        void Animate(int frame)
        {
            for (int i = 0; i < nodes.Length; i++) nodes[i].Transform.Local = poses[(i + frame) % poses.Length];
        }
        for (int i = 0; i < 64; i++) Animate(i);
        for (int sample = 0; sample < 3; sample++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            long start = Stopwatch.GetTimestamp();
            for (int frame = 0; frame < 128; ++frame) Animate(frame);
            long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
            Console.WriteLine($"[Local poses] {nodes.Length * 128} writes, {Stopwatch.GetElapsedTime(start).TotalMilliseconds:F3} ms, {bytes} B");
            Check(bytes == 0);
        }
        for (int i = 0; i < nodes.Length; i++)
        {
            var pose = poses[(i + 127) % poses.Length];
            Check(nodes[i].Transform.Local == (pose with { Rotation = Quaternion.Normalize(pose.Rotation) }));
            nodes[i].Transform.Local = new(new(1, i % 7, .125f), Quaternion.Identity, Vector3.One);
        }

        foreach (string mode in new[] { "static", "root", "leaf", "rotated" })
        {
            if (mode == "rotated")
                for (int i = 1; i < nodes.Length; ++i) nodes[i].Transform.Rotation = poses[i].Rotation;
            float Step(int frame)
            {
                if (mode is "root" or "rotated") nodes[0].Transform.Position = new(frame, 1, 2);
                if (mode == "leaf") nodes[^1].Transform.Position = new(frame, 1, 2);
                float result = 0;
                for (int i = nodes.Length - 1; i >= 0; i--) result += nodes[i].World.M41;
                return result;
            }
            for (int i = 0; i < 4; i++) Step(i);
            long bytes = GC.GetAllocatedBytesForCurrentThread();
            long start = Stopwatch.GetTimestamp();
            float sum = 0;
            for (int i = 0; i < 48; i++) sum += Step(i);
            double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            bytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
            Check(sum > 0 && bytes == 0);
            Console.WriteLine($"[transforms] {mode} {nodes.Length} reads, {ms / 48:F4} ms/step, {bytes} B, sum {sum}");
        }
    }
}
