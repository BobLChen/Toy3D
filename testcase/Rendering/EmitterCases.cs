using System.Numerics;
using RuntimeProfiling;
using Toy3D;
using Toy3D.Assets;
using Toy3D.Core;
using Toy3D.Core.Geometry;
using Toy3D.Rendering;
using Toy3D.Scenes;
using VulkanMemory;
using static Tests;

internal static class EmitterCases
{
    public static void Run(string? output)
    {
        const int w = 900, h = 540;
        using var scene = new SceneWorld();
        using var assets = new AssetManager();
        using var frame = new SceneFrame(assets);
        using var device = SceneRenderer.CreateHeadless(new FrameProfiler(default), BufferAlgorithms.Tlsf);
        using var target = new FloatRenderTarget(device, w, h);
        var camera = scene.Settings.MainCamera = scene.Add<Camera>(scene.Create("Lens"));
        camera.Node.Transform.Local = Transform3.FromMatrix(Matrix4x4.CreateWorld(new(0, 2.6f, 4.2f), new(0, -2, -4.2f), Vector3.UnitY));
        camera.FieldOfViewDegrees = 37;
        var material = scene.CreateMaterial("Glow");
        material.Keywords = ["UNLIT"];
        var emitter = scene.Add<ParticleEmitter>(scene.CreateMesh(Primitive.Cube, material));
        emitter.Capacity = 4096;
        emitter.Rate = 2600;
        emitter.Burst = 240;
        emitter.Spread = 0.12f;
        emitter.StartSize = 0.043f;
        emitter.EndSize = 0.017f;
        emitter.StartColor = emitter.EndColor = new(0.5f, 0.5f, 0.7f, 1);
        emitter.Lifetime = 1.6f;
        emitter.LaunchVelocity = new(0, 1.35f, 0);
        emitter.Acceleration = new(0, -0.45f, 0);
        emitter.SetGraph(ParticleGraph.Halo());
        using var engine = new EngineHost();
        engine.Add(new SceneSimulation(scene));
        engine.Start();

        Vector4[] Draw(string name)
        {
            frame.Build(scene, (float)w / h);
            var pixels = target.DrawScene(frame).ToArray();
            if (output != null) VisibilityCases.Save(output, name, pixels, w, h);
            Check(pixels.All(p => float.IsFinite(p.LengthSquared())));
            return pixels;
        }
        var start = Draw("ring");
        Check(frame.Instances.Length == 240 && frame.Batches.Count == 1);
        for (int i = 0; i < 90; i++) engine.Tick(1.0 / 60);
        var live = Draw("halo");
        Check(frame.Instances.Length > 3200 && frame.Batches.Count == 1);
        int cyan = 0, magenta = 0;
        foreach (var p in live)
        {
            if (p.Y > 1 && p.Z > 1 && p.X < 0.6f) cyan++;
            if (p.X > 1 && p.Y < 0.75f && p.Z > 1) magenta++;
        }
        Console.WriteLine($"[Particle graph] {device.DeviceName}, {frame.Instances.Length} instances, {frame.Batches.Count} batch, cyan {cyan}, magenta {magenta}");
        Check(cyan > 1000 && magenta > 500);
        emitter.Enabled = false;
        engine.Tick(0);
        Draw("off");
        Check(frame.Instances.Length == 0 && frame.Batches.Count == 0 && emitter.GraphParticleBytes == 0);
        emitter.Enabled = true;
        engine.Tick(0);
        Check(Draw("restart").SequenceEqual(start));
    }
}
