using System.Diagnostics;
using System.Numerics;
using Toy3D.Core;
using Toy3D.Scenes;
using static Tests;

internal static class FabricContactCases
{
    public static void Run()
    {
        const double dt = 1.0 / 60;
        using var scene = new SceneWorld();
        var node = scene.CreateMesh(Primitive.Quad);
        node.Transform.Scale = new(2, 3, 1);
        var cloth = scene.Add<Cloth>(node);
        cloth.Rows = 24;
        cloth.Columns = 16;
        cloth.Wind = default;
        cloth.GravityScale = 0;
        cloth.Damping = 1;
        cloth.CollisionLayers = 0;
        cloth.BendCompliance = cloth.Compliance = 1;
        cloth.SelfDistance = 0.04f;
        using var copy = SceneWorld.Deserialize(scene.Serialize());
        Check(copy.Find<Cloth>(cloth.Id)!.SelfDistance == 0.04f);
        using var engine = new EngineHost();
        engine.Add(new SceneSimulation(scene));
        engine.Start();
        const int width = 17;
        var pinned = cloth.Positions[..width].ToArray();
        Reject<InvalidOperationException>(() => cloth.SetParticlePosition(0, default));
        Reject<ArgumentOutOfRangeException>(() => cloth.SetParticlePosition(-1, default));
        Reject<ArgumentOutOfRangeException>(() => cloth.SetParticlePosition(100, new(float.NaN)));
        engine.Tick(dt);
        Check(cloth.SelfContacts == 0 && cloth.SelfCandidates == 0 && cloth.LayerSpacing == 0.04f);

        // The moving layer is staggered by a fraction of a grid step. Vertex pairs alone
        // cannot catch it. Its vertices project inside the triangles of the other layer.
        float Fold(float distance, float sign)
        {
            cloth.Reset();
            cloth.SelfDistance = distance;
            for (int y = 13; y <= 24; y++)
            for (int x = 0; x < width; x++)
            {
                var point = cloth.Positions[(24 - y) * width + x];
                cloth.SetParticlePosition(y * width + x, point + new Vector3(0.042f, -0.047f, 0.005f * sign));
            }
            engine.Tick(dt);
            int first = cloth.SelfContacts;
            if (distance > 0) Check(first > 100 && cloth.SelfCandidates < 12000);
            else Check(first == 0 && cloth.SelfCandidates == 0);
            for (int i = 0; i < 5; i++) engine.Tick(dt);
            float sum = 0;
            int count = 0;
            for (int y = 15; y <= 22; y++)
            for (int x = 1; x < width - 2; x++)
            {
                int i = (24 - y) * width + x;
                float surface = cloth.Positions[i].Z * (1 - 0.336f - 0.376f) + 0.336f * cloth.Positions[i + 1].Z +
                    0.376f * cloth.Positions[i + width].Z;
                float gap = sign * (cloth.Positions[y * width + x].Z - surface);
                Check(float.IsFinite(gap) && gap > 0);
                sum += gap;
                count++;
            }
            Check(cloth.Positions[..width].SequenceEqual(pinned));
            Console.WriteLine($"[Fold] {distance:F3} m spacing, sign {sign}, mean {sum / count:F5} m, {first} projections");
            return sum / count;
        }
        Check(Fold(0, 1) < 0.006f);
        Check(Fold(0.04f, 1) is >= 0.038f and <= 0.055f);
        Check(Fold(0.04f, -1) is >= 0.038f and <= 0.055f);
        cloth.Reset();
        cloth.SelfDistance = 1;
        Check(cloth.LayerSpacing < 0.06f);
        cloth.SetParticlePosition(20 * width + 5, cloth.Positions[width + 5]);
        engine.Tick(dt);
        Check(cloth.SelfContacts > 0 && cloth.Positions.ToArray().All(p => float.IsFinite(p.LengthSquared())));
        cloth.SetParticlePosition(20 * width + 5, new(250, 20, 0));
        engine.Tick(dt);
        Check(cloth.Positions.ToArray().All(p => float.IsFinite(p.LengthSquared())));

        Check(cloth.DenseContactCells == 0);
        var time = new FrameTime(0, dt, 0, 0, dt);
        var sparse = copy.Find<Cloth>(cloth.Id)!;
        sparse.DenseContactLimit = 0;
        cloth.SelfDistance = sparse.SelfDistance;
        var random = new Random(717);
        int denseSteps = 0, sparseSteps = 0, contacts = 0;
        for (int trial = 0; trial < 16; trial++)
        {
            cloth.Reset();
            sparse.Reset();
            for (int y = 13; y <= 24; y++)
            for (int x = 0; x < width; x++)
            {
                var point = cloth.Positions[(24 - y) * width + x];
                point += new Vector3(0.039f, -0.04f, 0.03f * random.NextSingle() - 0.015f);
                if (trial % 4 == 3 && x == 0 && y == 24) point += new Vector3(150, -100, 350);
                cloth.SetParticlePosition(y * width + x, point);
                sparse.SetParticlePosition(y * width + x, point);
            }
            for (int step = 0; step < 6; step++)
            {
                cloth.FixedUpdate(time);
                sparse.FixedUpdate(time);
                Check(sparse.DenseContactCells == 0 && cloth.DenseContactCells <= 6 * cloth.Positions.Length);
                Check(cloth.Positions.SequenceEqual(sparse.Positions));
                Check(cloth.SelfCandidates == sparse.SelfCandidates && cloth.SelfContacts == sparse.SelfContacts);
                if (cloth.DenseContactCells > 0) denseSteps++;
                else sparseSteps++;
                contacts += cloth.SelfContacts;
            }
        }
        Console.WriteLine($"[Fold] {denseSteps} dense, {sparseSteps} sparse steps, {contacts} contacts matched");
        Check(denseSteps > 0 && sparseSteps > 0 && contacts > 0);

        cloth.Columns = cloth.Rows = 48;
        cloth.BendCompliance = 0.005f;
        cloth.Compliance = 1e-5f;
        cloth.SelfDistance = 0.015f;
        cloth.Reset();
        foreach (float distance in new[] { 0f, 0.015f })
        {
            cloth.SelfDistance = distance;
            for (int i = 0; i < 12; ++i) cloth.FixedUpdate(time);
            long begin = Stopwatch.GetTimestamp();
            long bytes = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 64; ++i) cloth.FixedUpdate(time);
            bytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
            Console.WriteLine($"[Fold] 48x48 flat grid, spacing {distance:F3} m, 64 fixed steps, " +
                $"{Stopwatch.GetElapsedTime(begin).TotalMilliseconds / 64:F3} ms/step, {bytes} B allocated");
            Check(bytes == 0 && cloth.SelfCandidates == 0 && cloth.SelfContacts == 0);
        }
        cloth.Wind = new(4, 2, 5);
        cloth.GravityScale = 1;
        for (int i = 0; i < 48; i++)
        {
            engine.Tick(dt);
            Check(cloth.Positions.ToArray().All(p => float.IsFinite(p.LengthSquared())));
        }
        cloth.SelfDistance = 0;
        engine.Tick(dt);
        Check(cloth.SelfCandidates == 0 && cloth.SelfContacts == 0 && cloth.DenseContactCells == 0);
        cloth.Enabled = false;
        engine.Tick(dt);
        Check(cloth.Positions.IsEmpty && cloth.LayerSpacing == 0);
        cloth.SelfDistance = float.PositiveInfinity;
        Reject<InvalidDataException>(cloth.Reset);
    }
}
