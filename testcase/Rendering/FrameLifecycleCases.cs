using System.Numerics;
using Toy3D.Assets;
using Toy3D.Rendering;
using Toy3D.Scenes;
using static Tests;

internal static class FrameLifecycleCases
{
    internal static void Run()
    {
        using var assets = new AssetManager(budgetBytes: 0);
        using var world = new SceneWorld();
        world.Settings.MainCamera = world.Add<Camera>(world.Create("Main"));
        world.Add<Coast>(world.Create("Realtime"));
        world.Add<LocalLight>(world.Create("Lamp")).Node.Transform.Position = new(0, 0, -3);
        var first = world.CreateMesh(Primitive.Cube);
        first.Transform.Position = new(0, 0, -4);
        var last = world.CreateMesh(Primitive.Cube);
        last.Transform.Position = new(0, 0, -6);
        var pipeline = new Faults();
        using var frame = new SceneFrame(assets, pipeline);
        void Build() => frame.Build(world, 1);
        void Empty()
        {
            Check(frame.Instances.IsEmpty && frame.UploadInstances.IsEmpty && frame.UploadBatches.Count == 0);
            Check(frame.OpaqueCount == 0 && frame.Triangles == 0 && frame.LocalLightCount == 0);
            Check(frame.TraceObjects.Count == 0 && frame.Coast == null && frame.ViewCount == 1);
            Check(frame.InstanceQueueBytes == 0 && assets.ResidentCount == 0);
        }

        Build();
        Check(frame.Instances.Length == 2 && frame.LocalLightCount == 1 && assets.ResidentCount != 0);
        long capacity = frame.InstanceQueueBytes;
        first.Transform.Position += Vector3.UnitX;
        last.Get<MeshFilter>()!.Submesh = 10;
        Reject<InvalidDataException>(Build);
        Empty();
        last.Get<MeshFilter>()!.Submesh = 0;
        first.Transform.Position -= Vector3.UnitX;
        Build();
        Check(frame.Instances[0].Previous == first.World && frame.InstanceQueueBytes == capacity);

        var camera = frame.Camera;
        var draw = frame.Batches[0];
        var generated = new ProceduralSurface(draw.Mesh, 0, frame.Instances[0], draw.Texture, draw.Sampler);
        Reject<ArgumentException>(() => frame.BuildProcedural(world, camera, [generated, generated with { Part = -1 }]));
        Empty();
        Reject<ArgumentException>(() => frame.BuildProcedural(world, camera, [default]));
        Empty();
        Build();
        Check(frame.Instances.Length == 2 && frame.InstanceQueueBytes == capacity);

        var a = world.Add<CharacterMotor>(world.Create("One"));
        var b = world.Add<CharacterMotor>(world.Create("Two"));
        a.InputPlayer = 1;
        b.InputPlayer = 2;
        frame.SplitOverride = SplitLayout.SideBySide;
        pipeline.FailCamera = 2;
        Reject<InvalidOperationException>(Build);
        Empty();
        Check(pipeline.Disposals == 2);
        pipeline.FailCamera = 2;
        pipeline.FailDispose = true;
        Reject<AggregateException>(Build);
        Empty();
        Check(pipeline.Disposals == 4);
        Build();
        Check(frame.ViewCount == 2 && frame.InstanceQueueBytes > 0 &&
            frame.InstanceQueueBytes == frame.View(0).InstanceQueueBytes + frame.View(1).InstanceQueueBytes);
        frame.SplitOverride = SplitLayout.Single;
        pipeline.FailDispose = true;
        Reject<InvalidOperationException>(Build);
        Empty();
        Check(pipeline.Disposals == 6);
        Build();
        Check(frame.ViewCount == 1 && frame.Instances.Length == 2 && frame.InstanceQueueBytes == capacity);
        pipeline.FailDispose = true;
        Reject<InvalidOperationException>(frame.Dispose);
        Empty();
        frame.Dispose();
        Check(pipeline.Disposals == 7);
        Reject<ObjectDisposedException>(Build);
    }

    private sealed class Faults : RenderPipelineAsset
    {
        public int FailCamera, Disposals;
        public bool FailDispose;
        public override RenderPipeline CreatePipeline() => new TestPipeline(this);

        private sealed class TestPipeline(Faults asset) : RenderPipeline
        {
            public override void ConfigureCamera(SceneWorld scene, ref CameraPipelineSettings settings)
            {
                if (asset.FailCamera > 0 && --asset.FailCamera == 0)
                    throw new InvalidOperationException("Camera failure");
            }

            public override void Dispose()
            {
                asset.Disposals++;
                if (!asset.FailDispose) return;
                asset.FailDispose = false;
                throw new InvalidOperationException("Pipeline disposal failure");
            }
        }
    }
}
