using System.Numerics;
using Toy3D.Assets;
using Toy3D.Assets.Build;
using Toy3D.Scenes;
using static Tests;

internal static class RetargetCases
{
    public static void Run()
    {
        using var temp = new TestDirectory();
        var random = new Random(482);
        Quaternion Rotation() => Quaternion.Normalize(new Quaternion(
            random.NextSingle() - 0.5f, random.NextSingle() - 0.5f,
            random.NextSingle() - 0.5f, random.NextSingle() - 0.5f));
        static ModelSceneData Rig(string prefix, Quaternion parent, Quaternion child, float size)
        {
            return new(7500, 30,
                [new(1, -1, new(4, 0, 7), parent, new(size), true, default, [], default, default, default),
                 new(0, 0, new(0, size, 0), child, Vector3.One, true, default, [], default, default, default)],
                [new(ModelElementType.Node, prefix + ":hip", default), new(ModelElementType.Node, "Base", default)], []);
        }
        static Vector4 Pack(Quaternion q) => new(q.X, q.Y, q.Z, q.W);
        static Quaternion Unpack(Vector4 v) => new(v.X, v.Y, v.Z, v.W);

        for (int i = 0; i < 128; i++)
        {
            var a = Rotation();
            var b = Rotation();
            var ra = Rotation();
            var rb = Rotation();
            var end = Rotation();
            var source = Rig("one", a, ra, 2);
            var target = Rig("two", b, rb, 3);
            var clip = new ModelAnimation(2, 3,
                [new(0, TrackType.Rotation, "", [new(2, Pack(ra), 0), new(3, Pack(end), 1)]),
                 new(0, TrackType.Position, "", [new(2, new(0, 2, 0, 0), 0), new(3, new(1, 2, 0, 0), 0)]),
                 new(0, TrackType.Scale, "", [new(2, new(2), 0)]),
                 new(2, TrackType.Property, "DeformPercent", [new(2, new(45), 0)])])
                { Events = [new(2.25, "heel")] };
            var map = AnimationRetargeter.Match(source, target, clip);
            Check(map.Count == 1 && map[0] == 0);
            var fixedRoot = AnimationRetargeter.Bake(source, target, clip, map);
            Check(fixedRoot.Tracks is [{ Type: TrackType.Rotation }] && fixedRoot.Events.SequenceEqual(clip.Events));
            var baked = AnimationRetargeter.Bake(source, target, clip, map, 0, 1.5f);
            Check(baked.Tracks.Length == 2 && baked.Start == 2 && baked.End == 3 && baked.Tracks[0].Keys[1].Flags == 1);
            for (int j = 0; j <= 8; j++)
            {
                double t = 2 + j / 8.0;
                var qa = Unpack(ModelAnimation.Sample(clip.Tracks[0], t));
                var qb = Unpack(ModelAnimation.Sample(baked.Tracks[0], t));
                var deltaA = a * qa * Quaternion.Inverse(a * ra);
                var deltaB = b * qb * Quaternion.Inverse(b * rb);
                Check(Math.Abs(Quaternion.Dot(deltaA, deltaB)) > 0.99999f && Math.Abs(qb.Length() - 1) < 1e-5f);
                var v = ModelAnimation.Sample(baked.Tracks[1], t);
                var actual = Vector3.Transform(new Vector3(v.X, v.Y - 3, v.Z) * 3, b);
                Check(Vector3.Distance(actual, Vector3.Transform(Vector3.UnitX * (3 * j / 8f), a)) < 1e-5f);
            }
            if (i != 0) continue;
            Reject<InvalidDataException>(() => AnimationRetargeter.Bake(source, target, clip, map, 0, float.NaN));
            Reject<InvalidDataException>(() => AnimationRetargeter.Bake(source, target, clip, map, 1));
            Reject<InvalidDataException>(() => AnimationRetargeter.Bake(source, target, clip, new Dictionary<int, int> { [0] = 0, [1] = 0 }));
            Reject<InvalidDataException>(() => AnimationRetargeter.Bake(source, target, clip, new Dictionary<int, int> { [0] = 1, [1] = 0 }));
            target.Elements[1] = target.Elements[0];
            Check(AnimationRetargeter.Match(source, target, clip).Count == 0);
        }

        var project = Create(temp.Root);
        var output = AnimationRetargeter.Export(project, "Scout.fbx", "Move", "Guard.fbx", "Baked/Run.anim", "Upper", 0.5f);
        using var assets = new AssetManager(project, 0);
        using var lease = assets.AcquireAnimation(output.Id);
        var track = lease.Value.Tracks.Single(t => t.Type == TrackType.Position);
        Check(Math.Abs(ModelAnimation.Sample(track, 1).X - 1) < 0.001f);
        Check(lease.Value.Tracks.All(t => t.Element == track.Element) && output.Dependencies.Length == 0);
        Reject<IOException>(() => AnimationRetargeter.Save(project, lease.Value, "Baked/Run.anim"));
        Reject<InvalidDataException>(() => AnimationRetargeter.Save(project, lease.Value, "../Run.anim"));
        Reject<InvalidDataException>(() => AnimationRetargeter.Save(project, lease.Value, "Run.toy3d"));
        Console.WriteLine($"[Retarget] {output.Path} · {lease.Value.Tracks.Length} tracks · independent asset");
    }

    public static ProjectPaths Create(string directory)
    {
        string folder = Path.Combine(directory, "Models");
        var project = ProjectPaths.Create(Path.Combine(directory, "Game"), "Rig transfer");
        var builder = new ProjectBuilder(project);
        var source = ModelFixture.Create(folder);
        File.WriteAllText(source, File.ReadAllText(source).Replace("Model::Other", "Model::Upper"));
        builder.Import(source, "Scout.fbx");
        builder.Import(ModelFixture.Rig(folder), "Guard.fbx");
        using var scene = new SceneWorld();
        scene.Settings.Name = "Rig transfer";
        scene.CreateMesh(Primitive.Sphere);
        scene.Save(Path.Combine(project.Sources, "Test.toy3d"));
        project.Configure(project.Settings with { StartupScene = "Test.toy3d" });
        builder.Build();
        return project;
    }
}
