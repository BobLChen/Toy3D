using Toy3D.Scenes;
using F = Toy3D.Scenes.RenderFeature;
using Stage = Silk.NET.Vulkan.PipelineStageFlags2;
using State = Toy3D.Rendering.ResourceState;

namespace Toy3D.Rendering;

internal readonly record struct CoastFeatures(bool Rays, bool Variance, bool Spectrum, bool Smoke, bool Bloom,
    bool Occlusion, bool HiZ, bool Scheduled, bool GpuDriven, bool Deferred, bool Lattice = false,
    bool Transparent = false, bool Indirect = true)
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
            coast.Film.Bloom > 0 && coast.FilmView && coast.On(RenderFeature.Bloom), coast.Cull,
            coast.HiZ, coast.On(RenderFeature.RenderGraph), coast.GpuDriven, coast.On(RenderFeature.Deferred),
            coast.Sky.CloudCover > 0 && coast.On(RenderFeature.Noise) && coast.On(RenderFeature.VolumetricCloud) &&
            coast.On(RenderFeature.RayMarching), frame.TransparentBatches.Count > 0,
            coast.Occlusion != AmbientOcclusion.Off || coast.ScreenGI || hardware && geometry && coast.RayGI && coast.Rays);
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
                     "material pages", "transparent", "spectrum", "field", "particles", "lattice", "incident", "exposure", "resolved", "glow" }) _graph.Import(output);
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
        Add("Stream", new(Stage.AllTransferBit, static c => c.Coast.StreamScene(c),
            Techniques: [F.GPUDriven, F.GI, F.LUT, F.OcclusionCulling, F.FrustumCulling, F.PVS,
                F.WorldStreaming, F.WorldPartition, F.FloatingOrigin, F.Heightmap, F.TerrainLOD,
                F.GeometryClipmap, F.VirtualTexture, F.RuntimeVirtualTexture, F.ProceduralGeneration,
                F.PCG, F.Foliage, F.Grass, F.DayNight, F.Weather, F.CPUParticle, F.Ribbon, F.Trail,
                F.Flipbook, F.FlowMap, F.VectorField]),
            new("geometry", State.VertexIndex), new("textures", State.Sampled), new("scene", State.TransferDestination));
        Add("Acceleration", new(f.Rays ? Stage.AllTransferBit | Compute | Stage.AccelerationStructureBuildBitKhr : 0, static c => c.Coast.Acceleration(c),
            Techniques: [F.RayTracing, F.GI, F.RayTracedShadow, F.RTAO, F.WorldStreaming, F.WorldPartition,
                F.FloatingOrigin]),
            Read("scene"), Write("geometry AS"));
        Add("VirtualTexture", new(Compute, static c => c.Coast.VirtualTexture(c),
            Techniques: [F.Impostor, F.VirtualTexture, F.RuntimeVirtualTexture, F.Foliage, F.Noise]),
            Read("scene"), Read("geometry AS"), Write("material pages"));
        Add("Cull", new(f.GpuDriven ? Compute : Stage.AllTransferBit, static c => c.Coast.Cull(false),
            Techniques: [F.GPUDriven, F.Impostor, F.OcclusionCulling, F.FrustumCulling, F.PVS,
                F.VirtualTexture, F.Foliage, F.Grass]),
            Read("scene"), new("visibility", f.GpuDriven ? State.StorageWrite : State.TransferDestination));
        Add("CSM", new(Graphics, static c => c.Coast.Shadows(c),
            Techniques: [F.CSM, F.PCF, F.PCSS, F.VSM, F.RayTracedShadow, F.Impostor, F.Billboard, F.Heightmap,
                F.TerrainLOD, F.GeometryClipmap, F.Foliage, F.Grass, F.Dissolve]),
            Read("scene"), Read("material pages"), new("visibility", State.Indirect), new("shadows", State.Depth));
        Add("Moments", new(Compute, static c => c.Coast.Moments(),
            Techniques: [F.VSM]),
            new("shadows", State.Sampled), Write("moments"));
        ResourceUse[] forward = f.Deferred ? [] :
            [Read("sky"), new("shadows", State.Sampled), ..Optional(f.Variance, "moments")];
        if (f.Occlusion)
        {
            Add("Occluders", new(Graphics, static c => c.Coast.Occluders(c),
                Techniques: [F.Deferred, F.VRS, F.OcclusionCulling, F.Heightmap, F.TerrainLOD, F.GeometryClipmap,
                    F.VirtualTexture, F.RuntimeVirtualTexture, F.ProceduralGeneration, F.PCG]),
                [Read("scene"), new("visibility", State.Indirect), Read("material pages"), ..forward, new("occluders", State.Color)]);
            Add("EarlyHiZ", new(Compute, static c => c.Coast.Pyramid(),
                Techniques: [F.HiZ, F.OcclusionCulling]),
                new("occluders", State.Sampled), Write("early depth"));
            Add("CullDetail", new(Compute, static c => c.Coast.Cull(true),
                Techniques: [F.GPUDriven, F.HiZ, F.Impostor, F.OcclusionCulling, F.FrustumCulling]),
                Read("scene"), f.HiZ ? Read("early depth") : new("occluders", State.Sampled), Read("visibility"), Write("detail"));
            Add("GBuffer", new(Graphics, static c => c.Coast.GBuffer(c),
                Techniques: [F.Deferred, F.GPUDriven, F.PBR, F.IBL, F.VRS, F.MeshShader, F.Impostor, F.Billboard,
                    F.Heightmap, F.TerrainLOD, F.GeometryClipmap, F.VirtualTexture,
                    F.RuntimeVirtualTexture, F.ProceduralGeneration, F.PCG, F.Foliage, F.Grass, F.Weather,
                    F.Dissolve]),
                [Read("scene"), new("detail", State.Indirect), Read("material pages"), new("occluders", State.Sampled),
                ..forward, new("gbuffer", State.Color)]);
        }
        else
            Add("GBuffer", new(Graphics, static c => c.Coast.GBuffer(c),
                Techniques: [F.Deferred, F.GPUDriven, F.PBR, F.IBL, F.VRS, F.MeshShader, F.Impostor, F.Billboard,
                    F.Heightmap, F.TerrainLOD, F.GeometryClipmap, F.VirtualTexture,
                    F.RuntimeVirtualTexture, F.ProceduralGeneration, F.PCG, F.Foliage, F.Grass, F.Weather,
                    F.Dissolve]),
                [Read("scene"), new("visibility", State.Indirect), Read("material pages"), ..forward, new("gbuffer", State.Color)]);
        Add("HiZ", new(Compute, static c => c.Coast.Pyramid(),
            Techniques: [F.HiZ, F.SSR]),
            new("gbuffer", State.Sampled), Write("pyramid"));
    }

    private void RecordLighting(CoastFeatures f)
    {
        Add("Sky", new(Compute, static c => c.Coast.Sky(c),
            Techniques: [F.IBL, F.AtmosphericScattering, F.Rayleigh, F.Mie, F.RayMarching, F.DayNight,
                F.Weather]),
            Read("scene"), Write("sky"));
        Add("RayQueries", new(Compute, static c => c.Coast.RayQueries(),
            Techniques: [F.RayTracing, F.GI, F.RayTracedShadow, F.RTAO, F.Dissolve]),
            Read("scene"), Read("geometry AS"), new("gbuffer", State.Sampled), Read("sky"),
            Write("ray GI"), Write("ray visibility"));
        Add("Lighting", new(Compute, static c => c.Coast.Lighting(),
            Techniques: [F.Deferred, F.RenderGraph, F.PBR, F.IBL, F.CSM, F.PCF, F.PCSS, F.VSM,
                F.RayTracedShadow, F.Underwater, F.DayNight]),
            [Read("scene"), new("shadows", State.Sampled), ..Optional(f.Variance, "moments"),
            new("gbuffer", State.Sampled), ..Optional(f.HiZ, "pyramid"), Read("sky"), ..Optional(f.Rays, "ray visibility"),
            ..Optional(f.Rays, "ray GI"), Write("lit")]);
        Add("Indirect", new(Compute, static c => c.Coast.Indirect(),
            Techniques: [F.GI, F.SSGI, F.SSAO, F.HBAO, F.GTAO, F.RTAO]),
            [Read("scene"), Read("lit"), new("gbuffer", State.Sampled), ..Optional(f.Rays, "ray visibility"),
            ..Optional(f.Rays, "ray GI"), Write("incident")]);
        Add("ScreenSpace", new(Compute, static c => c.Coast.ScreenSpace(c),
            Techniques: [F.GI, F.SSGI, F.SSAO, F.HBAO, F.GTAO, F.RTAO, F.SSR]),
            [Read("scene"), Read("lit"), ..Optional(f.Indirect, "incident"), new("gbuffer", State.Sampled),
            ..Optional(f.HiZ, "pyramid"), Read("sky"), Write("indirect")]);
    }

    private void RecordEnvironment(CoastFeatures f)
    {
        Add("Spectrum", new(Compute, static c => c.Coast.Spectrum(),
            Techniques: [F.FFTOcean]),
            Read("scene"), Write("spectrum"));
        Add("Ocean", new(Compute, static c => c.Coast.Ocean(c),
            Techniques: [F.SSR, F.FFTOcean, F.GerstnerWave, F.Foam, F.Underwater]),
            [Read("scene"), Read("indirect"), Read("sky"), ..Optional(f.HiZ, "pyramid"), new("gbuffer", State.Sampled),
            ..Optional(f.Spectrum, "spectrum"), Write("waves")]);
        Add("CloudLattice", new(Compute, static c => c.Coast.CloudLattice(),
            Techniques: [F.VolumetricCloud, F.Noise]),
            Read("scene"), Write("lattice"));
        Add("Atmosphere", new(Compute, static c => c.Coast.Atmosphere(),
            Techniques: [F.AtmosphericScattering, F.Rayleigh, F.Mie, F.VolumetricCloud, F.VolumetricFog,
                F.HeightFog, F.RayMarching, F.DayNight, F.Weather, F.Noise]),
            [Read("scene"), Read("waves"), Read("sky"), new("shadows", State.Sampled),
            ..Optional(f.Lattice, "lattice"), Write("atmosphere")]);
    }

    private void RecordEffects(CoastFeatures f)
    {
        Add("Transparency", new(Graphics, static c => c.Coast.Transparent(c),
            Techniques: [F.PBR, F.IBL, F.Dissolve, F.OIT]),
            [Read("scene"), Read("atmosphere"), Read("sky"), new("shadows", State.Sampled),
            ..Optional(f.Variance, "moments"), new("transparent", State.Color)]);
        Add("Fluid", new(Compute, static c => c.Coast.SimulateFluid(),
            Techniques: [F.FlowMap, F.FluidSimulation, F.VectorField]),
            Read("scene"), Write("field"));
        Add("Emit", new(Stage.AllTransferBit | Compute, static c => c.Coast.Emit(),
            Techniques: [F.Weather, F.CPUParticle, F.GPUParticle, F.ComputeParticles, F.Ribbon, F.Trail,
                F.FlowMap, F.VectorField]),
            [Read("scene"), ..Optional(f.Smoke, "field"), Write("particles")]);
        Add("Particles", new(Compute, static c => c.Coast.Particles(),
            Techniques: [F.Weather, F.CPUParticle, F.GPUParticle, F.ComputeParticles, F.Ribbon, F.Trail,
                F.SoftParticle, F.Flipbook, F.Distortion, F.Dissolve, F.FlowMap, F.Noise,
                F.FluidSimulation, F.VectorField, F.OIT]),
            [Read("scene"), Read("atmosphere"), Read("particles"), ..Optional(f.Transparent, "transparent"), Write("effects")]);
    }

    private void RecordFilm(CoastFeatures f, string color)
    {
        Add("Temporal", new(Compute, static c => c.Coast.Temporal(c),
            Techniques: [F.TAA, F.TAAU, F.DLSS, F.FrameGeneration, F.HDR]),
            Read("scene"), Read("effects"), new("gbuffer", State.Sampled), Read("old color"), Write("resolved"));
        Add("Exposure", new(Compute, static c => c.Coast.Exposure(),
            Techniques: [F.AutoExposure, F.LensFlare]),
            Read("scene"), Read("effects"), Read("resolved"), new("gbuffer", State.Sampled), Write("exposure"));
        Add("Bloom", new(Compute, static c => c.Coast.Bloom(),
            Techniques: [F.Bloom]),
            Read("scene"), Read("resolved"), Write("glow"));
        Add("Composite", new(Graphics, static c => c.Coast.Present(c), Target: color,
            Techniques: [F.TAA, F.TAAU, F.DLSS, F.FrameGeneration, F.HDR, F.ToneMapping, F.Bloom,
                F.DepthOfField, F.MotionBlur, F.ColorGrading, F.LUT, F.AutoExposure, F.LensFlare,
                F.ChromaticAberration, F.Vignette, F.FilmGrain, F.Sharpen, F.Dithering, F.Outline]),
            [Read("scene"), Read("exposure"), Read("resolved"), new("gbuffer", State.Sampled),
            ..Optional(f.Bloom, "glow"), new(color, State.Color)]);
    }
}
