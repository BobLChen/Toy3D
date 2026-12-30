using System.Diagnostics;
using System.Numerics;
using Toy3D;
using Toy3D.Assets;
using Toy3D.Rendering;
using Toy3D.Scenes;
using static Tests;
using F = Toy3D.Scenes.RenderFeature;

internal static class MeshStreamingCases
{
    public static void Run(SceneWorld scene, GameObject imported, SceneFrame frame, AssetManager assets,
        SceneRenderer device, FloatRenderTarget target)
    {
        var renderer = imported.Get<MeshRenderer>()!;
        var filter = imported.Get<MeshFilter>()!;
        var camera = scene.Settings.MainCamera!.Node.Transform;
        var coast = scene.Add<Coast>(scene.Create("Streaming"));
        scene.Add<CoastFilm>(coast.Node).Reconstruction = Reconstruction.Native;
        coast.MeshDistance = 8;
        coast.MeshCellSize = 16;
        coast.View = CoastView.Albedo;
        var model = filter.Mesh;
        renderer.StreamWithWorld = true;
        void Move(float x)
        {
            camera.Position = new(x, 0, 4);
            frame.Build(scene, 1);
        }

        void Settle(float x)
        {
            Move(x);
            var start = Stopwatch.GetTimestamp();
            while (frame.StreamStatus.Loading)
            {
                if (Stopwatch.GetElapsedTime(start).TotalSeconds > 10) throw new TimeoutException("Mesh loading stalled.");
                Thread.Sleep(1);
                Move(x);
            }
        }

        Vector4 Center() => target.DrawScene(frame)[64 * 128 + 64];

        Settle(200);
        Check(frame.StreamStatus == default && assets.ResidentCount == 0 && !frame.TryGetMesh(model, out _));
        coast.MeshPrefetchMB = 0;
        Move(28);
        Check(frame.StreamStatus == default && assets.ResidentCount == 0);
        coast.MeshPrefetchMB = 1;
        Move(28);
        Check(frame.StreamStatus is { Pending: 1, Active: 0 });
        Center();
        Check(device.Streaming && device.Accumulating);
        Settle(28);
        Check(frame.StreamStatus is { Active: 0, ResidentAssets: 2, Failed: 0 });
        Check(!frame.TryGetMesh(model, out _) && assets.ResidentCount == 2);
        long prefetched = assets.ResidentBytes;
        Move(20);
        Check(frame.StreamStatus is { Active: 1, Loading: false } && frame.TryGetMesh(model, out var mesh) && mesh.Parts.Length == 2);
        coast.SetFeature(F.WorldStreaming, false);
        Move(-200);
        Check(frame.StreamStatus.Active == 1 && frame.TryGetMesh(model, out _));
        coast.SetFeature(F.WorldStreaming, true);
        coast.SetFeature(F.WorldPartition, false);
        Move(20);
        Check(frame.StreamStatus is { Active: 0, ResidentAssets: 2 } && !frame.TryGetMesh(model, out _));
        filter.Submesh = 0;
        Move(0);
        Check(Center().Y > 0.99f && !device.Streaming && !device.Accumulating);
        Check(device.Landscape!.HistoryReset);
        Move(0);
        Center();
        Check(!device.Landscape.HistoryReset);
        Check(frame.Pick(new(0.5f)) == imported.Id);
        filter.Submesh = 1;
        Move(0);
        Check(Center().X > 0.99f && frame.StreamStatus.ResidentAssets == 1);
        coast.SetFeature(F.WorldPartition, true);
        coast.DebugFeature = F.WorldStreaming;
        Move(0);
        var green = Center();
        Check(Vector4.Distance(green, new(0.07f, 0.78f, 0.53f, 1)) < 0.002f);
        coast.SetFeature(F.WorldStreaming, false);
        Move(0);
        Check(Vector4.Distance(Center(), new(0.46f, 0.46f, 0.46f, 1)) < 0.002f);
        coast.SetFeature(F.WorldStreaming, true);
        coast.DebugFeature = F.WorldPartition;
        Move(0);
        var tile = Center();
        imported.Transform.Position = new(-0.01f, 0, 0);
        Move(0);
        Check(Vector4.Distance(Center(), tile) > 0.08f);
        Move(9);
        Check(frame.StreamStatus.Active == 0);
        Move(-24);
        Check(frame.StreamStatus.Active == 1);
        imported.Transform.Position = default;
        coast.DebugFeature = F.None;
        filter.Submesh = 0;
        Settle(-200);
        Check(assets.ResidentCount == 0 && !frame.TryGetMesh(model, out _));

        // Reverse direction before decoding can be adopted. Do not publish stale results.
        for (int i = 0; i < 128; i++)
        {
            Move(0);
            Move((i & 1) == 0 ? 200 : -200);
            Check(frame.StreamStatus.Active == 0 && frame.Batches.Count == 0 && !frame.TryGetMesh(model, out _));
        }
        Settle(0);
        Check(frame.StreamStatus is { Active: 1, ResidentAssets: 2, Failed: 0 } && Center().Y > 0.99f);
        assets.Reload();
        Settle(0);
        Check(frame.StreamStatus.Active == 1 && Center().Y > 0.99f);
        renderer.TextureOverride = Guid.NewGuid();
        Settle(0);
        Check(frame.StreamStatus is { Active: 0, Failed: 1 });
        Move(0);
        Check(frame.StreamStatus is { Failed: 1, Loading: false });
        renderer.TextureOverride = model;
        Settle(0);
        Check(frame.StreamStatus is { Active: 0, Failed: 1, ResidentAssets: 1 });
        renderer.TextureOverride = Guid.Empty;
        Settle(0);
        Check(frame.StreamStatus is { Active: 1, Failed: 0, ResidentAssets: 1 } && Center().X > 0.99f);
        renderer.TextureOverride = null;
        renderer.StreamWithWorld = false;
        Move(200);
        Check(frame.StreamStatus == default && frame.TryGetMesh(model, out _));
        imported.Active = false;
        Settle(0);
        Center();
        Check(assets.ResidentCount == 0 && assets.ResidentBytes == 0 && device.Statistics.Textures == 0);
        // Twenty-four independent revisions plus duplicates. Scene order puts the prefetch ring first.
        for (int i = 0; i < 48; i++)
        {
            var node = scene.CreateMesh(Primitive.Cube, renderer.Material);
            node.Transform.Position = new(i % 24 < 12 ? 16 : 0, 0, 0);
            var meshRenderer = node.Get<MeshRenderer>()!;
            meshRenderer.StreamWithWorld = true;
            meshRenderer.TextureOverride = assets.Catalog[$"stream-{i % 24}.png"].Id;
        }
        Move(0);
        Check(frame.StreamStatus is { Active: 0, Pending: 8, Queued: true });
        Settle(0);
        Check(frame.StreamStatus is { Active: 24, ResidentAssets: 24, Failed: 0 });
        Check(frame.Batches.Count == 12 && frame.Instances.Length == 24);
        Center();
        Check(device.Statistics.Textures == 12);
        coast.MeshPrefetchMB = 0;
        Settle(0);
        Check(frame.StreamStatus is { Active: 24, ResidentAssets: 12 });
        Settle(40);
        Check(frame.StreamStatus is { Active: 24, ResidentAssets: 12 });
        Settle(-200);
        Center();
        Check(assets.ResidentCount == 0 && assets.ResidentBytes == 0 && device.Statistics.Textures == 0);
        Console.WriteLine($"[Check] glTF and texture prefetch {prefetched} B, 128 reversals, final resident {assets.ResidentBytes} B");
    }
}
