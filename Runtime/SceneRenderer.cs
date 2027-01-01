using BufferRanges;
using RuntimeProfiling;
using Silk.NET.Core.Contexts;
using Silk.NET.Vulkan;
using Toy3D.Rendering;
using Toy3D.Vulkan;
using VulkanMemory;
using Semaphore = Silk.NET.Vulkan.Semaphore;

namespace Toy3D;

/// <summary>One Vulkan device, either a swapchain, a compositor image or a caller-owned readback target.</summary>
public sealed unsafe partial class SceneRenderer : IRenderDevice
{
    private readonly FrameProfiler _frames;
    private readonly VulkanContext _context;
    private readonly Vk _vk;
    private readonly Device _device;
    private readonly VulkanSwapchain? _swapchain;
    private SharedVulkanImage? _shared;
    private readonly BufferPool _geometry;
    private readonly BufferPool _uploads;
    private readonly MeshPipelines _pipelines;
    private readonly List<RenderSlot> _slots = [];
    private readonly Execution _execution;
    public IReadOnlyList<RenderPassPlan> LastGraph => _execution.Graph?.Plan ?? [];
    private CoastRenderer? _coast;
    public CoastStatus? ActiveCoast => _coast?.Status;
    internal CoastRenderer? Landscape => _coast;
    public bool MeshShading => _coast?.MeshActive == true;
    public bool VariableRateShading => _coast?.RateActive == true;
    public int RayTriangles => _coast?.RayTriangles ?? 0;
    public bool DlssActive => _coast?.DlssActive == true;
    public int GeneratedFrames => _coast?.GeneratedCount ?? 0;
    public bool IsGeneratedFrame => _coast?.GeneratedFrame == true;
    public int IndirectInstances => _coast?.IndirectInstances ?? 0;
    public int OccludedInstances => _coast?.Occluded ?? 0;
    public int Impostors => _coast?.Impostors ?? 0;
    public int GrassClusters => _coast?.GrassClusters ?? 0;
    public int HiddenCells => _coast?.HiddenCells ?? 0;
    public int VisiblePages => _coast?.VisiblePages ?? 0;
    public bool Streaming => _coast?.Streaming == true || _viewRenderers.Exists(static v => v.Streaming);
    public int PageUpdates => _coast?.PageUpdates ?? 0;
    public int ResidentPages => _coast?.Pages ?? 0;
    private PathTracer? _tracer;
    private bool _warned;
    /// <summary>Path tracing acceleration structures rebuilt over this renderer's lifetime.</summary>
    public ulong TraceSceneBuilds { get; private set; }
    public int TraceSamples => _tracer?.Samples ?? 0;
    public bool SupportsPathTracing => _context.SupportsPathTracing;
    public bool Accumulating => _coast?.Accumulating == true || TraceSamples is > 0 and < PathTracer.SampleLimit ||
        _viewRenderers.Exists(static v => v.Accumulating);
    private readonly List<Task<MeshPipelines.Program>> _programs = [];
    private ulong _serial, _completed;
    private double? _gpuTime;
    private RenderPassTiming[] _timings = [];
    private int _timingCount;
    private RenderGraphProfile[] _profiles = [];
    private int _profileCount;
    /// <summary>Graphs for CompletedSubmission. The output graph comes first, followed by the individual views.</summary>
    public ReadOnlySpan<RenderGraphProfile> CompletedGraphs => _profiles.AsSpan(0, _profileCount);
    /// <summary>Opt in to timestamp pairs. Disable this for representative whole-frame measurements.</summary>
    public bool ProfilePasses { get; set; }
    /// <summary>Available until the next completed frame. GPU times are null on queues without timestamps.</summary>
    public ReadOnlySpan<RenderPassTiming> LastPassTimings => _timings.AsSpan(0, _timingCount);
    private bool _disposed;
    private bool _faulted;

    public ulong Submission => _serial;
    public ulong CompletedSubmission => _completed;
    public long FramesPresented { get; private set; }
    public string DeviceName => _context.DeviceName;
    public RenderStatistics Statistics { get; private set; }
    /// <summary>Device allocator totals across all views sharing this context. Query only when profiling.</summary>
    public VmaUsage GetAllocatorUsage()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _context.GetAllocatorUsage();
    }
    public AllocationStrategy Strategy => _geometry.Strategy;
    internal VulkanContext Context => _context;

    public static SceneRenderer CreateForWindow(IVkSurface surface, FrameProfiler frames, AllocationStrategy strategy) =>
        new(surface ?? throw new ArgumentNullException(nameof(surface)), null, frames, strategy);

    public static SceneRenderer CreateOffscreen(byte[]? deviceLuid, byte[]? deviceUuid,
        FrameProfiler frames, AllocationStrategy strategy) =>
        new(null, new SharedAdapter(deviceLuid, deviceUuid), frames, strategy);

    internal static SceneRenderer CreateHeadless(FrameProfiler frames, AllocationStrategy strategy, string? profile = null) =>
        new(null, null, frames, strategy, profile);

    private static VulkanContext CreateContext(IVkSurface? surface, SharedAdapter? adapter, FrameProfiler frames, string? profile)
    {
        var profiles = VulkanProfileConfiguration.LoadForScene(VulkanFeature.DynamicRendering, VulkanFeature.Synchronization2,
            VulkanFeature.Maintenance5, VulkanFeature.Maintenance6);
        if (profile != null)
        {
            var selected = profiles.Profiles.SingleOrDefault(p => p.Name == profile)
                ?? throw new ArgumentException("Unknown scene profile.", nameof(profile));
            profiles = profiles with { Profiles = [selected] };
        }
        if (surface == null) profiles = profiles.ForOffscreen(shared: adapter != null);
        return VulkanContext.Create(surface, adapter, profiles, frames.Profiler);
    }

    private SceneRenderer(IVkSurface? surface, SharedAdapter? adapter, FrameProfiler frames, AllocationStrategy strategy,
        string? profile = null, SceneRenderer? parent = null)
    {
        _frames = frames;
        _ownsContext = parent == null;
        _context = parent?._context ?? CreateContext(surface, adapter, frames, profile);
        _vk = _context.Api;
        _device = _context.Device;
        try
        {
            if (surface != null) _swapchain = new(_context, frames);
            _geometry = _context.CreateBufferPool(4 * 1024 * 1024,
                BufferUsageFlags.VertexBufferBit | BufferUsageFlags.IndexBufferBit | BufferUsageFlags.TransferDstBit |
                BufferUsageFlags.TransferSrcBit | BufferUsageFlags.StorageBufferBit | BufferUsageFlags.IndirectBufferBit,
                BufferAccess.Device, strategy);
            _uploads = _context.CreateBufferPool(1024 * 1024,
                BufferUsageFlags.TransferSrcBit | BufferUsageFlags.VertexBufferBit | BufferUsageFlags.IndexBufferBit |
                BufferUsageFlags.StorageBufferBit, BufferAccess.Upload, strategy);
            _vk.GetPhysicalDeviceProperties(_context.PhysicalDevice, out var gpu);
            _styleAlignment = gpu.Limits.MinStorageBufferOffsetAlignment;
            _pipelines = new(_context);
            for (int i = 0; i < (parent?._slots.Count ?? (surface != null ? 2 : 1)); i++) _slots.Add(new(_context, surface != null));
            _execution = new(this, parent != null ? ResourceState.Sampled : surface != null ? ResourceState.Present :
                adapter != null ? ResourceState.External : ResourceState.TransferSource);
        }
        catch { Dispose(); throw; }
    }

    public void SwitchStrategy(AllocationStrategy strategy)
    {
        foreach (var child in _viewRenderers) child.SwitchStrategy(strategy);
        _geometry.SwitchStrategy(strategy);
        _uploads.SwitchStrategy(strategy);
        foreach (var item in _meshes.Values) RetireMesh(item);
        _meshes.Clear();
        TrimParticles(all: true);
        foreach (var slot in _slots)
        {
            if (slot.Instances.Size > 0) _uploads.Retire(slot.Instances, slot.Submission);
            slot.Instances = default;
            slot.TrimCanvasBuffers(_uploads, 0);
        }
    }

    public void RequestResize() => _swapchain?.RequestResize();

    public SharedVulkanImage ResizeOffscreen(int width, int height)
    {
        CheckReady();
        if (_swapchain != null) throw new InvalidOperationException("A swapchain is already attached.");
        foreach (var slot in _slots) Wait(slot);
        var image = new SharedVulkanImage(_context, width, height);
        _shared?.Destroy();
        return _shared = image;
    }

    public static void ValidateShader(Shaders.ShaderInterface shader) => _ = MeshPipelines.Validate(shader);

    public Task PrewarmAsync(SceneFrame frame, Format format)
    {
        CheckReady();
        HashSet<Task>? jobs = null;
        var batches = frame.Batches;
        for (int i = 0; i < batches.Count; i++)
        {
            var shader = batches[i].Shader;
            if (frame.SurfacePrograms.ContainsKey(shader)) continue;
            var build = _pipelines.Request(shader, format, _serial);
            if (!build.IsCompletedSuccessfully) (jobs ??= []).Add(build);
        }
        return jobs == null ? Task.CompletedTask : Task.WhenAll(jobs);
    }

    /// <summary>Render the next submission through an enabled RenderDoc layer, including all child views.</summary>
    public void CaptureFrame(SceneFrame frame, int width, int height, string file)
    {
        CheckReady();
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        long before = FramesPresented;
        RenderDocCapture.Record(_context.Instance, file, () =>
        {
            Render(frame, width, height);
            if (FramesPresented == before) throw new IOException("Frame skipped during resize. Retry at a stable size.");
        });
    }

    public void Render(SceneFrame frame, int width, int height)
    {
        CheckReady();
        if (width <= 0 || height <= 0) return;
        using var measure = _frames.BeginFrame();
        var slot = Next();
        if (_swapchain != null)
        {
            if (!_swapchain.TryAcquire(new(width, height), slot.Available, out uint index)) return;
            var target = _swapchain[index];
            Draw(slot, frame, target.Handle, target.View, _swapchain.Extent, _swapchain.Format,
                slot.Available, target.ReadyToPresent);
            if (_swapchain.Present(index)) FramesPresented++;
        }
        else
        {
            var shared = _shared ?? throw new InvalidOperationException("Create a compositor image first.");
            if (shared.Extent.Width != width || shared.Extent.Height != height)
                throw new InvalidOperationException("Resize the compositor image first.");
            Draw(slot, frame, shared.Handle, shared.View, shared.Extent, SharedVulkanImage.ViewFormat,
                shared.Submitted ? shared.Released : default, shared.Rendered);
            shared.Submitted = true;
            FramesPresented++;
        }
    }

    internal void RenderToImage(SceneFrame frame, Image image, ImageView view, Extent2D extent, Format format,
        Action<CommandBuffer> readback)
    {
        CheckReady();
        if (_swapchain != null || _shared != null) throw new InvalidOperationException("Expected a local offscreen target.");
        var slot = Next();
        Draw(slot, frame, image, view, extent, format, default, default, readback);
        Wait(slot);
        Statistics = Statistics with { GpuMilliseconds = _gpuTime, InFlight = 0 };
        FramesPresented++;
    }

    private void CheckReady()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_faulted) throw new InvalidOperationException("Recreate the renderer after a failed submission.");
    }

    private RenderSlot Next()
    {
        var slot = _slots[(int)(_serial % (ulong)_slots.Count)];
        Wait(slot);
        return slot;
    }

    private void Wait(RenderSlot slot)
    {
        if (slot.Submission <= _completed) return;
        using var measure = _frames.Profiler.Begin("WaitForFences");
        _gpuTime = slot.Wait();
        _timingCount = slot.Timings.Length;
        if (_timings.Length < _timingCount) Array.Resize(ref _timings, _timingCount);
        slot.Timings.CopyTo(_timings);
        if (slot.Views.Count > 0) CompleteViews(slot);
        CaptureProfiles(slot);
        _coast?.Complete(slot);
        if (_coast != null) Statistics = Statistics with
        {
            Triangles = _coast.Triangles + slot.CanvasTriangles, Instances = _coast.Visible, Culled = _coast.Rejected,
        };
        _completed = slot.Submission;
        _geometry.Collect(_completed);
        _uploads.Collect(_completed);
        _pipelines.Collect(_completed);
        _tracer?.Collect(_completed);
    }

    private void Draw(RenderSlot slot, SceneFrame frame, Image image, ImageView view, Extent2D extent, Format format,
        Semaphore wait, Semaphore signal, Action<CommandBuffer>? readback = null)
    {
        _faulted = true;
        _canvasDepth = null;
        LastCanvas = default;
        _serial++;
        _programs.Clear();
        _skins.Clear();
        _particleJobs.Clear();
        _particleCopies.Clear();
        LastParticles = default;
        LastSkinning = default;
        var plan = _execution.Select(frame, extent, format);
        bool trace = plan.UsesScene && plan.Layout.Path == RenderPath.PathTracing;
        if (plan.UsesScene && frame.Coast != null)
        {
            var size = CoastRenderer.InternalSize(frame.Coast, extent);
            if (_coast?.Matches(format, extent, size, Strategy, frame.Coast.World) != true)
            {
                ReleaseCoast();
                _coast = new(_context, format, extent, size, Strategy, frame, plan);
            }
        }
        else ReleaseCoast();
        if (plan.UsesScene && !trace && _coast == null)
        {
            if (frame.Trace != null && !SupportsPathTracing && !_warned)
            {
                Console.WriteLine("[Path tracing] VK_KHR_ray_query profile unavailable. Using the forward preview.");
                _warned = true;
            }
            foreach (var batch in frame.Batches) _programs.Add(_pipelines.Request(batch.Shader, format, _serial));
        }
        if (plan.Layout.Composite || _viewRenderers.Count > 0) DrawViews(slot, frame, extent, format);
        bool replay = plan.UsesScene && plan.Layout.History;
        int canvasDraws = 0;
        foreach (var layer in frame.Overlays) canvasDraws = checked(canvasDraws + layer.Mesh.Batches.Length);
        slot.Begin((trace || replay || !plan.UsesScene ? 0 : frame.UploadBatches.Count) + plan.Blits +
            frame.Overlays.Count + _viewRenderers.Count, ProfilePasses, canvasDraws, replay || !plan.UsesScene ? 0 : frame.Skins.Count + frame.ParticleBatches.Count);
        if (!replay) Prepare(slot, frame, trace, extent, format, plan.UsesScene);
        slot.ProfileGraph = ProfilePasses ? plan.Info : null;
        using (_viewName == null ? default : _context.Mark(slot.Command, _viewName))
            _execution.Run(slot, frame, image, view, extent, readback);
        using (_frames.Profiler.Begin("QueueSubmit2")) slot.Submit(wait, signal, _serial);
        _faulted = false;
        ulong images = _imageBytes;
        foreach (var s in _slots) images += s.ImageBytes;
        Statistics = new(frame.Batches.Count, frame.Instances.Length, frame.Culled, frame.Triangles, _pipelines.Count,
            _textures.Count, _geometry.CapacityBytes + _uploads.CapacityBytes, images, _gpuTime, (int)(_serial - _completed));
        if (_tracer != null)
        {
            Statistics = Statistics with
            {
                DrawCalls = _tracer.DrawCalls,
                Instances = frame.TraceObjects.Count, Culled = 0, Triangles = _tracer.Triangles,
                Pipelines = _pipelines.Count + 2, BufferCapacity = Statistics.BufferCapacity + _tracer.Bytes,
            };
        }
        if (_coast != null)
            Statistics = Statistics with
            {
                DrawCalls = _coast.Draws, Instances = _coast.Visible, Culled = _coast.Rejected, Triangles = _coast.Triangles,
                Pipelines = _coast.Pipelines,
                BufferCapacity = Statistics.BufferCapacity + _coast.BufferBytes, ImageBytes = images + _coast.ImageBytes,
            };
        if (plan.Blits != 0 || !plan.UsesScene)
            Statistics = Statistics with { DrawCalls = (plan.UsesScene ? Statistics.DrawCalls : 0) + plan.Blits,
                Triangles = (plan.UsesScene ? Statistics.Triangles : 0) + plan.Blits };
        if (frame.Overlays.Count != 0)
            Statistics = Statistics with { DrawCalls = Statistics.DrawCalls + LastCanvas.Draws,
                Triangles = Statistics.Triangles + slot.CanvasTriangles,
                Pipelines = Statistics.Pipelines + _canvasPrograms.Count, Textures = Statistics.Textures + slot.CanvasTextures };
        if (_skinPipeline.Handle != 0) Statistics = Statistics with { Pipelines = Statistics.Pipelines + 1 };
        if (_particlePipeline.Handle != 0) Statistics = Statistics with { Pipelines = Statistics.Pipelines + 1 };
        if (plan.Layout.Composite) IncludeViewStatistics();
        if (_ownsContext && _frames.Profiler.IsEnabled && _frames.FrameId % 30 == 0) _context.ReportMemoryBudget();
    }

    private void WaitForSlots()
    {
        foreach (var slot in _slots) Wait(slot);
    }

    private void ReleaseCoast()
    {
        if (_coast == null) return;
        WaitForSlots();
        _coast.Dispose();
        _coast = null;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_ownsContext) _vk.DeviceWaitIdle(_device);
        foreach (var view in _viewRenderers) view.Dispose();
        _viewRenderers.Clear();
        foreach (var slot in _slots)
        {
            if (slot.Instances.Size != 0) _uploads.Retire(slot.Instances, slot.Submission);
            slot.TrimCanvasBuffers(_uploads, 0);
            slot.Dispose();
        }
        _coast?.Dispose();
        _tracer?.Dispose();
        foreach (var program in _canvasPrograms.Values)
        {
            _vk.DestroyPipeline(_device, program.Pipeline, null);
            program.Layout.Dispose();
        }
        TrimParticles(all: true);
        ReleaseMeshKernels();
        _pipelines?.Dispose();
        foreach (var sampler in _samplers.Values) _vk.DestroySampler(_device, sampler, null);
        foreach (var image in _textures.Values) image.Target.Dispose();
        foreach (var mesh in _meshes.Values) RetireMesh(mesh);
        _geometry?.Collect(_serial);
        _uploads?.Collect(_serial);
        _geometry?.Dispose();
        _uploads?.Dispose();
        _shared?.Destroy();
        _swapchain?.Dispose();
        if (_ownsContext) _context.Dispose();
    }
}
