using System.Numerics;
using RuntimeProfiling;
using Toy3D.Assets;
using Toy3D.Rendering;
using Toy3D.Scenes;
using VulkanMemory;

namespace Toy3D.Testing;

// Keep GPU readback and renderer internals in the test suite, outside the game projects.
public sealed class RenderTestTarget(SceneRenderer device, int width, int height) : IDisposable
{
    private readonly FloatRenderTarget _target = new(device, width, height);

    public static SceneRenderer CreateDevice() =>
        SceneRenderer.CreateHeadless(new FrameProfiler(default), BufferAlgorithms.Tlsf);

#if DEBUG
    public static int ValidationErrors => Vulkan.VulkanContext.ValidationErrors;
#endif

    public bool HistoryReset => device.Landscape!.HistoryReset;
    public ReadOnlySpan<Vector4> DrawScene(SceneFrame frame, int samples = 1) => _target.DrawScene(frame, samples);
    public void RenderScene(SceneFrame frame) => _target.RenderScene(frame);
    public void Dispose() => _target.Dispose();
}

// Read live frame state so tests can compare successive builds of the same frame.
public sealed class FrameProbe(SceneFrame frame)
{
    private CoastFrame Coast => frame.Coast ?? throw new InvalidOperationException("No active coast in this frame.");
    public (bool Rays, bool GpuDriven, bool HiZ, bool Cull) Features => (Coast.Rays, Coast.GpuDriven, Coast.HiZ, Coast.Cull);
    public SunAndSky Sky => Coast.Sky;
    public int OpaqueCount => frame.OpaqueCount;
    public int HiddenCount => Enumerable.Range(0, OpaqueCount).Count(frame.HiddenByPvs);
    public long StreamRevision => frame.StreamRevision;
    public int TraceCount => frame.TraceObjects.Count;
    public int TraceTriangles => frame.TraceObjects.Sum(o => o.Mesh.Parts[o.Part].IndexCount / 3);
    public IEnumerable<MeshData> TraceMeshes => frame.TraceObjects.Select(o => o.Mesh);
}
