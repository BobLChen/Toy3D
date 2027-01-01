using System.Diagnostics;
using System.Numerics;
using Toy3D.Assets;
using Toy3D.Core.Geometry;
using Toy3D.Rendering;
using Toy3D.Scenes;
using static Tests;

internal static class BatchCases
{
    internal static void Run()
    {
        using var assets = new AssetManager();
        using var frame = new SceneFrame(assets);
        using var world = new SceneWorld();
        world.Add<Coast>(world.Create("Realtime"));
        var camera = new CameraView(Matrix4x4.Identity, 1, 0.01f, 300, 1);
        var textures = Enumerable.Range(0, 12).Select(i => new TextureData(1, 1, 1, false, [(byte)i, 0, 0, 255])).ToArray();
        MeshData[] meshes = [Primitives.Get(Primitive.Cube), Primitives.Get(Primitive.Sphere), Primitives.Get(Primitive.Quad)];
        const int count = 8192, iterations = 16;
        foreach (string mode in new[] { "single", "interleaved", "shadows" })
        {
            var surfaces = new ProceduralSurface[count];
            var random = new Random(348);
            for (int i = 0; i < count; ++i)
            {
                bool mixed = mode != "single", shadows = mode == "shadows";
                var mesh = meshes[mixed ? random.Next(meshes.Length) : 0];
                var image = textures[mixed ? random.Next(textures.Length) : 0];
                var model = Matrix4x4.CreateTranslation(i * 0.0001f, 0, shadows && i % 11 == 0 ? 10 : -10);
                var data = new InstanceData(model, new(i, 1, 1, 1), Vector2.One);
                surfaces[i] = new(mesh, 0, data, image, default, shadows && i % 7 == 0, shadows && i % 5 == 0);
            }
            for (int i = 0; i < 3; ++i) frame.BuildProcedural(world, camera, surfaces);
            long allocated = GC.GetAllocatedBytesForCurrentThread();
            long start = Stopwatch.GetTimestamp();
            for (int i = 0; i < iterations; ++i) frame.BuildProcedural(world, camera, surfaces);
            var elapsed = Stopwatch.GetElapsedTime(start);
            allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;
            Console.WriteLine($"[Batches] {mode}, {frame.OpaqueCount} instances, {frame.ShadowBatches.Count} batches, {elapsed.TotalMilliseconds / iterations:F3} ms/frame, {allocated} B for {iterations}");
            Check(frame.OpaqueCount == count && allocated == 0);
            Verify(frame, surfaces);
        }
        frame.BuildProcedural(world, camera, []);
        Check(frame.OpaqueCount == 0 && frame.ShadowBatches.Count == 0 && frame.UploadInstances.Length == 0);
    }

    private static void Verify(SceneFrame frame, ProceduralSurface[] surfaces)
    {
        // Reference order is camera before shadow-only, then first-use texture and draw group.
        // Preserve input order for equal keys, including metadata that varies within the same draw.
        var images = surfaces.Select(s => s.Albedo).Distinct().ToList();
        var keys = surfaces.Select(s => (s.Mesh, s.Albedo, s.SolidMeshShadow)).Distinct().ToList();
        var expected = surfaces.Select(s => new
        {
            Surface = s,
            Shadow = s.HiddenByPvs || s.Instance.Model.M43 > 0,
            Image = images.IndexOf(s.Albedo),
            Group = keys.IndexOf((s.Mesh, s.Albedo, s.SolidMeshShadow)),
        }).OrderBy(s => s.Shadow).ThenBy(s => s.Image).ThenBy(s => s.Group).ToArray();
        Check(frame.Instances.Length == expected.Count(s => !s.Shadow));
        Check(frame.Culled == expected.Length - frame.Instances.Length);
        int index = 0;
        foreach (var batch in frame.ShadowBatches)
        {
            Check(batch.FirstInstance == index && batch.Count > 0);
            int first = index;
            for (int i = 0; i < batch.Count; ++i, ++index)
            {
                var s = expected[index].Surface;
                Check(expected[first].Shadow == expected[index].Shadow && expected[first].Group == expected[index].Group);
                Check(batch.Texture == s.Albedo && batch.Mesh == s.Mesh && batch.Part == s.Part);
                Check(frame.UploadInstances[index] == s.Instance);
                Check(frame.HiddenByPvs(index) == s.HiddenByPvs && frame.SolidMeshShadow(index) == s.SolidMeshShadow);
                Check(frame.OpaqueBounds(index) == s.Mesh.Bounds[0].Transform(s.Instance.Model));
            }
            Check(index == expected.Length || expected[first].Group != expected[index].Group ||
                expected[first].Shadow != expected[index].Shadow);
        }
        Check(index == surfaces.Length);
    }
}
