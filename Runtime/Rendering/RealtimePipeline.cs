using Toy3D.Scenes;
using Stage = Silk.NET.Vulkan.PipelineStageFlags2;
using State = Toy3D.Rendering.ResourceState;

namespace Toy3D.Rendering;

internal readonly record struct CoastFeatures(bool Rays, bool Variance, bool Spectrum, bool Smoke, bool Bloom,
    bool Occlusion, bool HiZ, bool Scheduled, bool GpuDriven, bool Deferred)
{
    // The first allocation and every subsequent frame must agree on which images can alias.
    public static CoastFeatures From(SceneFrame frame, bool hardware)
    {
        var coast = frame.Coast!;
        bool geometry = coast.World.Terrain || frame.TraceObjects.Count > 0 ||
            (coast.World.Beacon && System.Numerics.Vector3.Distance(frame.Camera.World.Translation, CoastTerrain.Beacon) < 2000);
        return new(
            hardware && geometry && coast.Rays, coast.Shadows == ShadowFilter.Variance,
            coast.Ocean?.FourierWaves == true && coast.On(RenderFeature.FFTOcean),
            coast.Effects?.Smoke == true && coast.On(RenderFeature.FluidSimulation),
            coast.Film.Bloom > 0 && coast.World.View == CoastView.Beauty && coast.On(RenderFeature.Bloom), coast.Cull,
            coast.HiZ, coast.On(RenderFeature.RenderGraph), coast.GpuDriven, coast.On(RenderFeature.Deferred));
    }
}

public sealed partial class CameraGraph
{
    private const Stage Compute = Stage.ComputeShaderBit;
    private const Stage Graphics = Stage.AllGraphicsBit | Stage.DrawIndirectBit;

    private static ResourceUse Read(string name) => new(name, State.StorageRead);
    private static ResourceUse Write(string name) => new(name, State.StorageWrite);
    private static ResourceUse[] Optional(bool enabled, string name) => enabled ? [Read(name)] : [];

    private void RecordRealtime(CoastFeatures f, string color)
    {
        _graph.Import("old color", State.StorageRead);
        foreach (string output in new[] { "scene", "visibility", "occluders", "early depth", "detail", "shadows", "moments", "gbuffer", "pyramid", "sky", "geometry AS",
                     "material pages", "transparent", "spectrum", "field", "particles", "exposure", "resolved", "glow" }) _graph.Import(output);
        foreach (string version in new[] { "ray GI", "ray visibility", "waves", "atmosphere" }) _graph.Temporary(version, "HDR");
        _graph.Temporary("lit", f.Scheduled || f.Rays ? "HDR" : "isolated lighting");
        // Both versions use binding 16, also the input to NGX.
        _graph.Temporary("indirect", "resolve input");
        _graph.Temporary("effects", "resolve input");

        RecordVisibility(f);
        RecordLighting(f);
        RecordEnvironment(f);
        RecordEffects(f);
        RecordFilm(f, color);
    }

    private void RecordVisibility(CoastFeatures f)
    {
        Add("Stream", new(Stage.AllTransferBit, static c => c.Coast.StreamScene(c)),
            new("geometry", State.VertexIndex), new("textures", State.Sampled), new("scene", State.TransferDestination));
        Add("Acceleration", new(f.Rays ? Stage.AllTransferBit | Compute | Stage.AccelerationStructureBuildBitKhr : 0, static c => c.Coast.Acceleration(c)),
            Read("scene"), Write("geometry AS"));
        Add("VirtualTexture", new(Compute, static c => c.Coast.VirtualTexture(c)),
            Read("scene"), Read("geometry AS"), Write("material pages"));
        Add("Cull", new(f.GpuDriven ? Compute : Stage.AllTransferBit, static c => c.Coast.Cull(false)),
            Read("scene"), new("visibility", f.GpuDriven ? State.StorageWrite : State.TransferDestination));
        Add("CSM", new(Graphics, static c => c.Coast.Shadows(c)),
            Read("scene"), Read("material pages"), new("visibility", State.Indirect), new("shadows", State.Depth));
        Add("Moments", new(Compute, static c => c.Coast.Moments()),
            new("shadows", State.Sampled), Write("moments"));
        ResourceUse[] forward = f.Deferred ? [] :
            [Read("sky"), new("shadows", State.Sampled), ..Optional(f.Variance, "moments")];
        if (f.Occlusion)
        {
            Add("Occluders", new(Graphics, static c => c.Coast.Occluders(c)),
                [Read("scene"), new("visibility", State.Indirect), Read("material pages"), ..forward, new("occluders", State.Color)]);
            Add("EarlyHiZ", new(Compute, static c => c.Coast.Pyramid()),
                new("occluders", State.Sampled), Write("early depth"));
            Add("CullDetail", new(Compute, static c => c.Coast.Cull(true)),
                Read("scene"), f.HiZ ? Read("early depth") : new("occluders", State.Sampled), Read("visibility"), Write("detail"));
            Add("GBuffer", new(Graphics, static c => c.Coast.GBuffer(c)),
                [Read("scene"), new("detail", State.Indirect), Read("material pages"), new("occluders", State.Sampled),
                ..forward, new("gbuffer", State.Color)]);
        }
        else
            Add("GBuffer", new(Graphics, static c => c.Coast.GBuffer(c)),
                [Read("scene"), new("visibility", State.Indirect), Read("material pages"), ..forward, new("gbuffer", State.Color)]);
        Add("HiZ", new(Compute, static c => c.Coast.Pyramid()),
            new("gbuffer", State.Sampled), Write("pyramid"));
    }

    private void RecordLighting(CoastFeatures f)
    {
        Add("Sky", new(Compute, static c => c.Coast.Sky(c)),
            Read("scene"), Write("sky"));
        Add("RayQueries", new(Compute, static c => c.Coast.RayQueries()),
            Read("scene"), Read("geometry AS"), new("gbuffer", State.Sampled), Read("sky"),
            Write("ray GI"), Write("ray visibility"));
        Add("Lighting", new(Compute, static c => c.Coast.Lighting()),
            [Read("scene"), new("shadows", State.Sampled), ..Optional(f.Variance, "moments"),
            new("gbuffer", State.Sampled), ..Optional(f.HiZ, "pyramid"), Read("sky"), ..Optional(f.Rays, "ray visibility"),
            ..Optional(f.Rays, "ray GI"), Write("lit")]);
        Add("ScreenSpace", new(Compute, static c => c.Coast.ScreenSpace()),
            [Read("scene"), Read("lit"), new("gbuffer", State.Sampled), ..Optional(f.HiZ, "pyramid"), Read("sky"),
            ..Optional(f.Rays, "ray visibility"), ..Optional(f.Rays, "ray GI"), Write("indirect")]);
    }

    private void RecordEnvironment(CoastFeatures f)
    {
        Add("Spectrum", new(Compute, static c => c.Coast.Spectrum()),
            Read("scene"), Write("spectrum"));
        Add("Ocean", new(Compute, static c => c.Coast.Ocean(c)),
            [Read("scene"), Read("indirect"), Read("sky"), ..Optional(f.HiZ, "pyramid"), new("gbuffer", State.Sampled),
            ..Optional(f.Spectrum, "spectrum"), Write("waves")]);
        Add("Atmosphere", new(Compute, static c => c.Coast.Atmosphere()),
            Read("scene"), Read("waves"), Read("sky"), new("shadows", State.Sampled), Write("atmosphere"));
    }

    private void RecordEffects(CoastFeatures f)
    {
        Add("Transparency", new(Graphics, static c => c.Coast.Transparent(c)),
            [Read("scene"), Read("atmosphere"), Read("sky"), new("shadows", State.Sampled),
            ..Optional(f.Variance, "moments"), new("transparent", State.Color)]);
        Add("Fluid", new(Compute, static c => c.Coast.SimulateFluid()),
            Read("scene"), Write("field"));
        Add("Emit", new(Stage.AllTransferBit | Compute, static c => c.Coast.Emit()),
            [Read("scene"), ..Optional(f.Smoke, "field"), Write("particles")]);
        Add("Particles", new(Compute, static c => c.Coast.Particles()),
            Read("scene"), Read("atmosphere"), Read("particles"), Read("transparent"), Write("effects"));
    }

    private void RecordFilm(CoastFeatures f, string color)
    {
        Add("Exposure", new(Compute, static c => c.Coast.Exposure()),
            Read("scene"), Read("effects"), Write("exposure"));
        Add("Temporal", new(Compute, static c => c.Coast.Temporal(c)),
            Read("scene"), Read("effects"), new("gbuffer", State.Sampled), Read("old color"), Write("resolved"));
        Add("Bloom", new(Compute, static c => c.Coast.Bloom()),
            Read("scene"), Read("resolved"), Write("glow"));
        Add("Composite", new(Graphics, static c => c.Coast.Present(c), Target: color),
            [Read("scene"), Read("exposure"), Read("resolved"), new("gbuffer", State.Sampled),
            ..Optional(f.Bloom, "glow"), new(color, State.Color)]);
    }
}
