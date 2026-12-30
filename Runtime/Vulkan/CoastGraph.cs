using System.Runtime.InteropServices;
using Toy3D.Rendering;
using Toy3D.Scenes;
using Stage = Silk.NET.Vulkan.PipelineStageFlags2;
using State = Toy3D.Rendering.ResourceState;

namespace Toy3D.Vulkan;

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

/// <summary>Immutable schedule for one set of enabled passes. Shader bindings pin some versions to the same image.</summary>
internal sealed class CoastGraph
{
    internal readonly record struct Step(string Name, Stage Before, Stage After);
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<CoastFeatures, CoastGraph> Cache = new();
    public static CoastGraph Get(CoastFeatures features) => Cache.GetOrAdd(features, static f => new(f));
    public CoastFeatures Features { get; }
    public bool ReuseLighting { get; }
    private readonly Step[] _steps;
    public ReadOnlySpan<Step> Steps => _steps;

    private readonly uint[] _chart;
    public ReadOnlySpan<byte> Chart => MemoryMarshal.AsBytes(_chart.AsSpan());

    private CoastGraph(CoastFeatures f)
    {
        Features = f;
        if (!f.Scheduled)
        {
            // Independent reference order with full barriers and no cross-binding aliasing.
            List<string> names = ["Stream", "Acceleration", "VirtualTexture", "Cull", "CSM"];
            if (f.Variance) names.Add("Moments");
            names.Add("Sky");
            if (f.Occlusion)
            {
                names.Add("Occluders");
                if (f.HiZ) names.Add("EarlyHiZ");
                names.Add("CullDetail");
            }
            names.Add("GBuffer");
            if (f.HiZ) names.Add("HiZ");
            if (f.Rays) names.Add("RayQueries");
            names.AddRange(["Lighting", "ScreenSpace"]);
            if (f.Spectrum) names.Add("Spectrum");
            names.AddRange(["Ocean", "Atmosphere", "Transparency"]);
            if (f.Smoke) names.Add("Fluid");
            names.AddRange(["Emit", "Particles", "Exposure", "Temporal"]);
            if (f.Bloom) names.Add("Bloom");
            names.Add("Composite");
            _steps = names.Select(name => new Step(name, Stage.AllCommandsBit, Stage.AllCommandsBit)).ToArray();
            _chart = new uint[_steps.Length * 4];
            for (int i = 1; i < names.Count; i++) _chart[4 * i] = 1u << (i - 1);
            return;
        }
        var g = new RenderGraph();
        g.Import("old color", State.StorageRead);
        foreach (string output in new[] { "scene", "visibility", "occluders", "early depth", "detail", "shadows", "moments", "gbuffer", "pyramid", "sky", "geometry AS",
                     "material pages", "transparent", "spectrum", "field", "particles", "exposure", "resolved", "glow", "display" }) g.Import(output);
        foreach (string version in new[] { "ray GI", "ray visibility", "lit", "waves", "atmosphere" }) g.Temporary(version, "HDR");
        // Both versions use binding 16, also the input to NGX.
        g.Temporary("indirect", "resolve input");
        g.Temporary("effects", "resolve input");

        g.Add("Stream", new ResourceUse("scene", State.TransferDestination));
        g.Add("Acceleration", Read("scene"), Write("geometry AS"));
        g.Add("VirtualTexture", Read("scene"), Write("material pages"));
        g.Add("Cull", Read("scene"), new("visibility", f.GpuDriven ? State.StorageWrite : State.TransferDestination));
        g.Add("CSM", Read("scene"), Read("material pages"), new("visibility", State.Indirect), new("shadows", State.Depth));
        g.Add("Moments", new("shadows", State.Sampled), Write("moments"));
        ResourceUse[] forward = f.Deferred ? [] :
            [Read("sky"), new("shadows", State.Sampled), ..Optional(f.Variance, "moments")];
        if (f.Occlusion)
        {
            g.Add("Occluders", [Read("scene"), new("visibility", State.Indirect), Read("material pages"), ..forward, new("occluders", State.Color)]);
            g.Add("EarlyHiZ", new("occluders", State.Sampled), Write("early depth"));
            g.Add("CullDetail", Read("scene"), f.HiZ ? Read("early depth") : new("occluders", State.Sampled), Read("visibility"), Write("detail"));
            g.Add("GBuffer", [Read("scene"), new("detail", State.Indirect), Read("material pages"), new("occluders", State.Sampled),
                ..forward, new("gbuffer", State.Color)]);
        }
        else g.Add("GBuffer", [Read("scene"), new("visibility", State.Indirect), Read("material pages"), ..forward, new("gbuffer", State.Color)]);
        g.Add("HiZ", new("gbuffer", State.Sampled), Write("pyramid"));
        g.Add("Sky", Read("scene"), Write("sky"));
        g.Add("RayQueries", Read("scene"), Read("geometry AS"), new("gbuffer", State.Sampled), Read("sky"),
            Write("ray GI"), Write("ray visibility"));
        g.Add("Lighting", [Read("scene"), new("shadows", State.Sampled), ..Optional(f.Variance, "moments"),
            new("gbuffer", State.Sampled), ..Optional(f.HiZ, "pyramid"), Read("sky"), ..Optional(f.Rays, "ray visibility"),
            ..Optional(f.Rays, "ray GI"), Write("lit")]);
        g.Add("ScreenSpace", [Read("scene"), Read("lit"), new("gbuffer", State.Sampled), ..Optional(f.HiZ, "pyramid"), Read("sky"),
            ..Optional(f.Rays, "ray visibility"), ..Optional(f.Rays, "ray GI"), Write("indirect")]);
        g.Add("Spectrum", Read("scene"), Write("spectrum"));
        g.Add("Ocean", [Read("scene"), Read("indirect"), Read("sky"), ..Optional(f.HiZ, "pyramid"), new("gbuffer", State.Sampled),
            ..Optional(f.Spectrum, "spectrum"), Write("waves")]);
        g.Add("Atmosphere", Read("scene"), Read("waves"), Read("sky"), new("shadows", State.Sampled), Write("atmosphere"));
        g.Add("Transparency", [Read("scene"), Read("atmosphere"), Read("sky"), new("shadows", State.Sampled),
            ..Optional(f.Variance, "moments"), new("transparent", State.Color)]);
        g.Add("Fluid", Read("scene"), Write("field"));
        g.Add("Emit", [Read("scene"), ..Optional(f.Smoke, "field"), Write("particles")]);
        g.Add("Particles", Read("scene"), Read("atmosphere"), Read("particles"), Read("transparent"), Write("effects"));
        g.Add("Exposure", Read("scene"), Read("effects"), Write("exposure"));
        g.Add("Temporal", Read("scene"), Read("effects"), new("gbuffer", State.Sampled), Read("old color"), Write("resolved"));
        g.Add("Bloom", Read("scene"), Read("resolved"), Write("glow"));
        g.Add("Composite", [Read("scene"), Read("exposure"), Read("resolved"), new("gbuffer", State.Sampled),
            ..Optional(f.Bloom, "glow"), new("display", State.Color)]);

        // Acceleration also binds descriptors or retires the previous TLAS when tracing is disabled.
        var plan = g.CompileFor("geometry AS", "display");
        var slots = new Dictionary<string, int>();
        if (plan.Count > 32) throw new InvalidOperationException("Pass chart exceeds 32 entries.");
        _chart = new uint[plan.Count * 4];
        _steps = new Step[plan.Count];
        for (int i = 0; i < plan.Count; i++)
        {
            var pass = plan[i];
            foreach (var transition in pass.Transitions)
                if (transition.Slot >= 0) slots[transition.Name] = transition.Slot;
            Stage before = 0;
            foreach (int index in pass.Dependencies) before |= _steps[index].After;
            var after = pass.Name switch
            {
                "Stream" => Stage.AllTransferBit,
                "Cull" when !f.GpuDriven => Stage.AllTransferBit,
                "Acceleration" => f.Rays ? Stage.AllTransferBit | Stage.ComputeShaderBit | Stage.AccelerationStructureBuildBitKhr : 0,
                "CSM" or "Occluders" or "GBuffer" or "Transparency" or "Composite" => Stage.AllGraphicsBit | Stage.DrawIndirectBit,
                "Emit" => Stage.AllTransferBit | Stage.ComputeShaderBit,
                _ => Stage.ComputeShaderBit,
            };
            _steps[i] = new(pass.Name, before, after);
            foreach (int index in pass.Dependencies) _chart[4 * i] |= 1u << index;
            _chart[4 * i + 1] = (after & Stage.AllGraphicsBit) != 0 ? 1u : (after & Stage.ComputeShaderBit) != 0 ? 2u : 3u;
            _chart[4 * i + 2] = (uint)pass.Transitions.Count;
        }
        ReuseLighting = slots["lit"] == slots["waves"];
        if (slots["indirect"] != slots["effects"] || slots["atmosphere"] == slots["lit"] ||
            (f.Rays && (slots["ray GI"] != slots["waves"] || slots["ray visibility"] != slots["atmosphere"])))
            throw new InvalidOperationException("Render graph image lifetimes conflict with shader bindings.");

        static ResourceUse Read(string name) => new(name, State.StorageRead);
        static ResourceUse Write(string name) => new(name, State.StorageWrite);
        static ResourceUse[] Optional(bool enabled, string name) => enabled ? [Read(name)] : [];
    }
}
