using System.Numerics;
using Silk.NET.Vulkan;
using Toy3D.Rendering;
using Toy3D.Scenes;
using Toy3D.Shaders;
using static Tests;
using F = Toy3D.Scenes.RenderFeature;
using State = Toy3D.Rendering.ResourceState;

internal static class PipelineCases
{
    private sealed class Project : RenderPipelineAsset
    {
        public int Disposed;
        public override RenderPipeline CreatePipeline() => new CustomPipeline(this);
    }

    private sealed class CustomPipeline(Project project) : RenderPipeline
    {
        public int Recorded, Configured, Executed;
        public bool Post, Replace, ForceForward;
        public F Toggle;
        public bool Enable;
        public bool OverrideFilm;

        public override void ConfigureCamera(SceneWorld scene, ref CameraPipelineSettings settings)
        {
            Configured++;
            if (ForceForward) settings.Path = RenderPath.Forward;
            if (Toggle != F.None) settings.SetFeature(Toggle, Enable);
            if (!OverrideFilm) return;
            settings.Shadows = ShadowFilter.Variance;
            settings.Occlusion = AmbientOcclusion.HBAO;
            settings.Reconstruction = Reconstruction.TAAU;
            settings.ResolutionScale = 0.65f;
        }

        public override GraphTexture RecordRenderGraph(CameraGraph graph)
        {
            Recorded++;
            var color = graph.DrawScene();
            graph.AddRasterPass("Dead", color, 0, static (in int _, RasterContext c) => throw new InvalidOperationException());
            if (Replace)
            {
                var source = graph.Clear("Background", Vector4.One);
                color = graph.AddRasterPass("Paint", source, new Vector4(0.25f, 0.5f, 0.75f, 1), Paint);
            }
            if (!Post) return color;
            var shader = ShaderVariant.Load(Path.Combine(AppContext.BaseDirectory, "resources", "blit"));
            color = graph.Blit("Grade red", color, shader, new(0.5f, 1, 1, 1));
            color = graph.Blit("Grade green", color, shader, new(1, 0.5f, 1, 1));
            return graph.Blit("Grade blue", color, shader, new(1, 1, 0.5f, 1));
        }

        private void Paint(in Vector4 color, RasterContext context)
        {
            Check(context.Source.Handle != 0 && context.Command.Handle != 0 && context.Extent.Width == 257);
            context.Clear(color);
            Executed++;
        }

        public override void Dispose() => project.Disposed++;
    }

    public static void Graph()
    {
        var g = new RenderGraph();
        foreach (var id in new[] { "a", "b", "c" }) g.Temporary(id, "rgba");
        g.Add("write", new ResourceUse("a", State.Color));
        g.Add("read 1", new ResourceUse("a", State.Sampled));
        g.Add("read 2", new ResourceUse("a", State.Sampled));
        g.Add("reuse", new ResourceUse("b", State.Color));
        g.Add("store", new ResourceUse("c", State.Color));
        var compiled = g.Compile();
        Check(compiled[3].Dependencies.SequenceEqual([1, 2]));
        Check(compiled[2].Transitions.Count == 0 && compiled[2].Uses.SequenceEqual([new ResourceUse("a", State.Sampled)]));
        var plan = g.CompileFor("a", "b", "c");
        Check(plan.Select(p => p.Transitions.Single().Slot).Distinct().Count() == 3);
        var layout = new CameraLayout(RenderPath.Forward, default, 257, 129, Format.R16G16B16A16Sfloat,
            State.TransferSource, false, 0);
        var a = new CameraGraph(layout);
        var b = new CameraGraph(layout);
        var color = a.DrawScene();
        Reject<InvalidOperationException>(() => a.DrawScene());
        Reject<ArgumentException>(() => b.Compile(color));
        Reject<ArgumentException>(() => b.Compile(default));
        Reject<ArgumentOutOfRangeException>(() => b.Clear("Invalid", new(float.NaN)));
        Reject<ArgumentException>(() => a.Clear("Upload", Vector4.One));
        a.Compile(color);
        Reject<InvalidOperationException>(() => a.Clear("Invalid", default));
        var all = new CoastFeatures(true, true, true, true, true, true, true, true, true, true, true, true);
        var full = (layout with { Path = RenderPath.Realtime, Features = all }).Record(new RenderPipeline());
        var tags = full.Plan.SelectMany(pass => pass.Techniques).Distinct().Order().ToArray();
        Check(tags.SequenceEqual(Enum.GetValues<F>().Skip(1)));
        Check(full.Info.Passes == full.Plan && full.Info is { Width: 257, Height: 129, Path: RenderPath.Realtime });
        foreach (var step in full.Plan)
        {
            Check(step.Uses.Count >= step.Transitions.Count && step.Uses.Count > 0);
            foreach (var transition in step.Transitions)
                Check(step.Uses.Contains(new(transition.Name, transition.To)));
        }
        var lean = (layout with { Path = RenderPath.Realtime, Features = all with { Transparent = false, Indirect = false, Lattice = false } })
            .Record(new RenderPipeline());
        Check(!lean.Steps.Any(pass => pass.Name is "Transparency" or "Indirect" or "CloudLattice"));
        var replay = (layout with { Path = RenderPath.Realtime, Features = all, History = true }).Record(new RenderPipeline());
        Check(replay.UsesScene && replay.Steps.Select(p => p.Name).SequenceEqual(["Composite", "Output"]));
        var settings = new CameraPipelineSettings();
        Reject<ArgumentOutOfRangeException>(() => settings.SetFeature(F.None, true));
        Reject<ArgumentOutOfRangeException>(() => settings.SetFeature((F)129, true));
        foreach (var id in Enum.GetValues<F>().Where(id => id != F.None))
        {
            settings.SetFeature(id, false);
            Check(settings.Disabled == UInt128.One << ((int)id - 1) && !settings.IsEnabled(id));
            settings.SetFeature(id, true);
            Check(settings.Disabled == 0 && settings.IsEnabled(id));
        }
    }

    public static void Render()
    {
        var asset = new Project();
        using (var f = new CoastFixture(null, 257, 129, pipeline: asset))
        {
            var scene = f.World;
            var pipeline = (CustomPipeline)f.Frame.Pipeline;
            var device = f.Device;
            device.ProfilePasses = true;
            pipeline.Post = pipeline.Replace = true;
            var pixels = f.Draw();
            Check(pixels.All(p => Vector4.Distance(p, new(0.125f, 0.25f, 0.375f, 1)) < 0.0001f));
            Check(device.ActiveCoast == null && pipeline.Executed == 1);
            Check(device.LastGraph.Select(p => p.Name).SequenceEqual(["Background", "Paint", "Grade red", "Grade green", "Grade blue", "Output"]));
            Check(device.LastPassTimings.ToArray().Select(t => t.Name).SequenceEqual(device.LastGraph.Select(p => p.Name)));
            f.Render();
            Check(pipeline.Recorded == 1 && pipeline.Executed == 2 && pipeline.Configured >= 3);
            var saved = device.CompletedGraphs[0].Graph;
            Check(saved.Passes == device.LastGraph && saved.Passes.Count == 6);
            Check(device.CompletedGraphs[0].Timings.Span.SequenceEqual(device.LastPassTimings));
            var transient = device.Statistics.ImageBytes;
            pipeline.Replace = pipeline.Post = false;
            pipeline.Invalidate();
            pipeline.ForceForward = true;
            f.Render();
            Check(device.LastGraph.Select(p => p.Name).SequenceEqual(["Upload", "Forward", "Output"]));
            Check(device.Statistics.ImageBytes < transient);
            Check(saved.Passes.Count == 6 && device.CompletedGraphs[0].Graph.Passes.Count == 3);
            pipeline.ForceForward = false;
            f.Render();
            Check(device.ActiveCoast is { Active: Reconstruction.Native } && pipeline.Recorded == 3);
            var original = f.Draw();
            pipeline.Post = true;
            pipeline.Invalidate();
            var filtered = f.Draw();
            double error = original.Zip(filtered, (a,b) => Vector4.Distance(a * new Vector4(0.5f,0.5f,0.5f,1), b)).Average();
            Check(error < 0.001, $"Custom scene color error {error:F5}");
            pipeline.OverrideFilm = true;
            f.Render();
            Check(device.ActiveCoast is { Active: Reconstruction.TAAU, Shadows: ShadowFilter.Variance, Occlusion: AmbientOcclusion.HBAO });
            Check(f.Coast.Film.Reconstruction == Reconstruction.Native && f.Coast.Lighting.Shadows == ShadowFilter.PCSS);
            pipeline.OverrideFilm = false;
            pipeline.Post = false;
            pipeline.Invalidate();
            pipeline.Toggle = F.Bloom;
            f.Render();
            Check(!device.LastGraph.Any(p => p.Name == "Bloom") && scene.IsEnabled(F.Bloom));
            scene.SetFeature(F.Bloom, false);
            pipeline.Enable = true;
            f.Render();
            Check(device.LastGraph.Any(p => p.Name == "Bloom") && !scene.IsEnabled(F.Bloom));
            scene.SetFeature(F.Bloom, true);
            pipeline.Enable = false;
            foreach (var id in Enum.GetValues<F>().Where(id => id != F.None))
            {
                pipeline.Toggle = id;
                f.Tick(1.0 / 60);
                f.Draw(id);
                Check(device.ActiveCoast?.Disabled == UInt128.One << ((int)id - 1) && scene.DisabledMask == 0, id.ToString());
            }
            scene.DebugFeature = F.None;
            pipeline.Toggle = F.None;
            device.ProfilePasses = false;
            f.Render();
            Check(device.LastPassTimings.IsEmpty && device.CompletedGraphs.IsEmpty && device.ActiveCoast?.Disabled == 0);
            f.Coast.Film.FrameGeneration = true;
            f.Draw(samples: 4);
            int frames = device.GeneratedFrames;
            for (int i = 0; i < 12; i++)
            {
                f.Tick(1.0 / 60);
                f.Render();
                Check(device.LastGraph[0].Name == (device.IsGeneratedFrame ? "Upload" : "Composite"));
            }
            Check(device.GeneratedFrames - frames == 6);
            f.Coast.Film.FrameGeneration = false;
            f.Coast.Lighting.Occlusion = AmbientOcclusion.Off;
            f.Coast.Lighting.ScreenGI = false;
            f.Draw();
            Check(!device.LastGraph.Any(p => p.Name is "Indirect" or "Transparency"));
            float cover = f.Coast.Sky.CloudCover;
            for (int i = 0; i < 8; i++)
            {
                f.Coast.Sky.CloudCover = (i & 1) == 0 ? 0 : cover;
                f.Draw();
                Check(device.LastGraph.Any(p => p.Name == "CloudLattice") == ((i & 1) != 0));
                Check(device.Landscape!.ExposureBuffer.Size == ((i & 1) == 0 ? 4096UL : 4096UL + 512 * 1024));
            }
        }
        Check(asset.Disposed == 1);
    }
}
