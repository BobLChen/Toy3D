using System.Runtime.InteropServices;
using Silk.NET.Vulkan;
using Toy3D.Vulkan;
using Stage = Silk.NET.Vulkan.PipelineStageFlags2;

namespace Toy3D.Rendering;

internal readonly record struct CameraLayout(RenderPath Path, CoastFeatures Features, int Width, int Height,
    Format Format, ResourceState Output, bool History, ulong Revision, bool Canvas = false, bool Skinning = false,
    bool Composite = false, bool ParticleSimulation = false)
{
    public CompiledCameraGraph Record(RenderPipeline pipeline)
    {
        var graph = new CameraGraph(this);
        return graph.Compile(Composite ? graph.Composite() : pipeline.RecordRenderGraph(graph));
    }
}

/// <summary>Physical attachment slots and executable commands for a single camera graph.</summary>
internal sealed class CompiledCameraGraph
{
    public readonly record struct Step(string Name, Stage Before, Stage After, Action<SceneRenderer.Execution> Execute,
        Transition[] Attachments, int Input, int Target);

    public CameraLayout Layout { get; }
    public CoastFeatures Features => Layout.Features;
    public int Blits { get; }
    public bool UsesScene { get; }
    public bool ReuseLighting { get; }
    public IReadOnlyList<RenderPassPlan> Plan { get; }
    public RenderGraphInfo Info { get; }
    public Step[] Steps { get; }
    public int[] CameraSlots { get; }
    public string Output { get; }
    private readonly uint[] _chart;
    public ReadOnlySpan<byte> Chart => MemoryMarshal.AsBytes(_chart.AsSpan());

    public CompiledCameraGraph(CameraLayout layout, IReadOnlyList<RenderPassPlan> plan,
        Dictionary<string, CameraGraph.Operation> operations, HashSet<string> colors, string output)
    {
        if (plan.Count > 256) throw new InvalidOperationException("The camera graph exceeds 256 live passes.");
        Layout = layout;
        var annotated = new RenderPassPlan[plan.Count];
        Plan = Array.AsReadOnly(annotated);
        Info = new(layout.Width, layout.Height, layout.Format.ToString(), layout.Path, layout.Composite, layout.History, Plan);
        Output = output;
        Steps = new Step[plan.Count];
        var slots = new Dictionary<string, int>();
        _chart = new uint[4 * Math.Min(64, plan.Count)];
        bool conservative = layout.Path == RenderPath.Realtime && !layout.Features.Scheduled;
        for (int i = 0; i < plan.Count; i++)
        {
            var pass = plan[i];
            var op = operations[pass.Name];
            annotated[i] = op.Techniques == null ? pass : pass with { Techniques = Array.AsReadOnly(op.Techniques) };
            foreach (var transition in pass.Transitions)
                if (transition.Slot >= 0) slots[transition.Name] = transition.Slot;
            UsesScene |= op.UsesScene;
            if (op.Blit) Blits++;
            Stage before = 0;
            foreach (int index in pass.Dependencies) before |= Steps[index].After;
            if (conservative) before = Stage.AllCommandsBit;
            var after = conservative ? Stage.AllCommandsBit : op.Stage;
            var attachments = pass.Transitions.Where(t => t.Name is "textures" or "geometry" or "depth" || colors.Contains(t.Name)).ToArray();
            Steps[i] = new(pass.Name, before, after, op.Execute, attachments, Slot(op.Input), Slot(op.Target));
            if (i >= 64) continue;
            foreach (int index in pass.Dependencies) _chart[4 * i + (index < 32 ? 0 : 3)] |= 1u << (index & 31);
            _chart[4 * i + 1] = conservative ? 0 : (after & Stage.AllGraphicsBit) != 0 ? 1u :
                (after & Stage.ComputeShaderBit) != 0 ? 2u : 3u;
            _chart[4 * i + 2] = (uint)pass.Transitions.Count;
        }
        CameraSlots = slots.Where(s => colors.Contains(s.Key)).Select(s => s.Value).Distinct().ToArray();
        if (UsesScene && layout.Path == RenderPath.Realtime && !layout.History)
        {
            ReuseLighting = slots["lit"] == slots["waves"];
            if (slots["indirect"] != slots["effects"] || slots["atmosphere"] == slots["lit"] ||
                (Features.Rays && (slots["ray GI"] != slots["waves"] || slots["ray visibility"] != slots["atmosphere"])))
                throw new InvalidOperationException("Camera graph image lifetimes conflict with shader bindings.");
        }

        int Slot(string? name) => name == null || name == output ? -1 : slots[name];
    }
}
