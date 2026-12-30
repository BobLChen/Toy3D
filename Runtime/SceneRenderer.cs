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
    private readonly IReadOnlyList<RenderPassPlan> _graph;
    private CoastRenderer? _coast;
    public CoastStatus? ActiveCoast => _coast?.Status;
    internal CoastRenderer? Landscape => _coast;
    public bool MeshShading => _coast?.MeshActive == true;
    public bool VariableRateShading => _coast?.RateActive == true;
    public int RayTriangles => _coast?.RayTriangles ?? 0;
    public bool DlssActive => _coast?.DlssActive == true;
    public int GeneratedFrames => _coast?.GeneratedCount ?? 0;
    public bool IsGeneratedFrame => _coast?.GeneratedFrame == true;
    public int OccludedInstances => _coast?.Occluded ?? 0;
    public int Impostors => _coast?.Impostors ?? 0;
    public int GrassClusters => _coast?.GrassClusters ?? 0;
    public int HiddenCells => _coast?.HiddenCells ?? 0;
    public int VisiblePages => _coast?.VisiblePages ?? 0;
    public bool Streaming => _coast?.Streaming == true;
    public int PageUpdates => _coast?.PageUpdates ?? 0;
    public int ResidentPages => _coast?.Pages ?? 0;
    private PathTracer? _tracer;
    private bool _warned;
    public int TraceSamples => _tracer?.Samples ?? 0;
    public bool SupportsPathTracing => _context.SupportsPathTracing;
    public bool Accumulating => _coast?.Accumulating == true || TraceSamples is > 0 and < PathTracer.SampleLimit;
    private readonly List<Task<MeshPipelines.Program>> _programs = [];
    private ulong _serial, _completed;
    private double? _gpuTime;
    private RenderPassTiming[] _timings = [];
    private int _timingCount;
    /// <summary>Opt in to timestamp pairs. Disable this for representative whole-frame measurements.</summary>
    public bool ProfilePasses { get; set; }
    /// <summary>Available until the next completed frame. GPU times are null on queues without timestamps.</summary>
    public ReadOnlySpan<RenderPassTiming> LastPassTimings => _timings.AsSpan(0, _timingCount);
    private bool _disposed;
    private bool _faulted;

    public long FramesPresented { get; private set; }
    public string DeviceName => _context.DeviceName;
    public RenderStatistics Statistics { get; private set; }
    public AllocationStrategy Strategy => _geometry.Strategy;
    internal VulkanContext Context => _context;

    public static SceneRenderer CreateForWindow(IVkSurface surface, FrameProfiler frames, AllocationStrategy strategy) =>
        new(surface ?? throw new ArgumentNullException(nameof(surface)), null, frames, strategy);

    public static SceneRenderer CreateOffscreen(byte[]? deviceLuid, byte[]? deviceUuid,
        FrameProfiler frames, AllocationStrategy strategy) =>
        new(null, new SharedAdapter(deviceLuid, deviceUuid), frames, strategy);

    internal static SceneRenderer CreateHeadless(FrameProfiler frames, AllocationStrategy strategy, string? profile = null) =>
        new(null, null, frames, strategy, profile);

    private SceneRenderer(IVkSurface? surface, SharedAdapter? adapter, FrameProfiler frames, AllocationStrategy strategy, string? profile = null)
    {
        _frames = frames;
        var profiles = VulkanProfileConfiguration.LoadForScene(VulkanFeature.DynamicRendering, VulkanFeature.Synchronization2,
            VulkanFeature.Maintenance5, VulkanFeature.Maintenance6);
        if (profile != null)
        {
            var selected = profiles.Profiles.SingleOrDefault(p => p.Name == profile)
                ?? throw new ArgumentException("Unknown scene profile.", nameof(profile));
            profiles = profiles with { Profiles = [selected] };
        }
        if (surface == null) profiles = profiles.ForOffscreen(shared: adapter != null);
        _context = VulkanContext.Create(surface, adapter, profiles, frames.Profiler);
        _vk = _context.Api;
        _device = _context.Device;
        try
        {
            if (surface != null) _swapchain = new(_context, frames);
            _geometry = _context.CreateBufferPool(4 * 1024 * 1024,
                BufferUsageFlags.VertexBufferBit | BufferUsageFlags.IndexBufferBit | BufferUsageFlags.TransferDstBit,
                BufferAccess.Device, strategy);
            _uploads = _context.CreateBufferPool(1024 * 1024,
                BufferUsageFlags.TransferSrcBit | BufferUsageFlags.VertexBufferBit, BufferAccess.Upload, strategy);
            _pipelines = new(_context);
            for (int i = 0; i < (surface != null ? 2 : 1); i++) _slots.Add(new(_context, surface != null));
            _graph = Plan(surface != null ? ResourceState.Present :
                adapter != null ? ResourceState.External : ResourceState.TransferSource);
        }
        catch { Dispose(); throw; }
    }

    private static IReadOnlyList<RenderPassPlan> Plan(ResourceState output)
    {
        var graph = new RenderGraph();
        graph.Import("geometry");
        graph.Import("textures");
        graph.Import("color");
        graph.Temporary("depth", "D32");
        graph.Add("Upload", new("geometry", ResourceState.TransferDestination), new("textures", ResourceState.TransferDestination));
        graph.Add("Forward", new("geometry", ResourceState.VertexIndex), new("textures", ResourceState.Sampled),
            new("color", ResourceState.Color), new("depth", ResourceState.Depth));
        graph.Add("Output", new ResourceUse("color", output));
        return graph.Compile();
    }

    public void SwitchStrategy(AllocationStrategy strategy)
    {
        _geometry.SwitchStrategy(strategy);
        _uploads.SwitchStrategy(strategy);
        foreach (var item in _meshes.Values) _geometry.Retire(item.Slice, item.LastUse);
        _meshes.Clear();
        foreach (var slot in _slots)
        {
            if (slot.Instances.Size > 0) _uploads.Retire(slot.Instances, slot.Submission);
            slot.Instances = default;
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
        var jobs = frame.Batches.Select(b => _pipelines.Request(b.Shader, format, _serial)).Distinct().ToArray();
        return Task.WhenAll(jobs);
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
        _coast?.Complete(slot);
        if (_coast != null) Statistics = Statistics with
        {
            Triangles = _coast.Triangles, Instances = _coast.Visible, Culled = _coast.Rejected,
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
        _serial++;
        _programs.Clear();
        bool trace = frame.Coast == null && frame.TraceObjects.Count > 0 && SupportsPathTracing;
        if (frame.Coast != null)
        {
            var size = CoastRenderer.InternalSize(frame.Coast, extent);
            if (_coast?.Matches(format, extent, size, Strategy, frame.Coast.World) != true)
            {
                ReleaseCoast();
                _coast = new(_context, format, extent, size, Strategy, frame);
            }
        }
        else ReleaseCoast();
        if (!trace && _coast == null)
        {
            if (frame.Trace != null && !SupportsPathTracing && !_warned)
            {
                Console.WriteLine("[Path tracing] VK_KHR_ray_query profile unavailable. Using the forward preview.");
                _warned = true;
            }
            foreach (var batch in frame.Batches) _programs.Add(_pipelines.Request(batch.Shader, format, _serial));
        }
        slot.Begin(trace ? 0 : frame.UploadBatches.Count, ProfilePasses);
        Prepare(slot, frame, trace, extent, format);
        ImageTarget? depth = null;
        foreach (var pass in _graph)
        {
            var name = trace && pass.Name == "Forward" ? "PathTrace" : pass.Name;
            using var stage = _frames.Profiler.Begin(name);
            using var timing = _coast != null && name == "Forward" ? default : slot.Measure(name);
            foreach (var barrier in pass.Transitions)
            {
                switch (barrier.Name)
                {
                    case "depth" when !trace && _coast == null:
                        depth = slot.Depth(barrier.Slot, extent);
                        Barrier(slot.Command, depth.Image, depth.Range, barrier);
                        break;
                    case "color":
                        Barrier(slot.Command, image, VulkanSwapchain.ColorRange, barrier);
                        break;
                    case "textures":
                        foreach (var target in _newImages) Barrier(slot.Command, target.Image, target.Range, barrier);
                        break;
                    case "geometry" when !trace && barrier.To == ResourceState.VertexIndex && _copies.Count != 0:
                        VertexBarrier(slot.Command);
                        break;
                }
            }
            switch (pass.Name)
            {
                case "Upload": Upload(slot.Command); break;
                case "Forward" when _coast != null:
                    _coast.Draw(slot, frame, view, StageUpload, _frames, DrawCoastObjects, WaitForSlots, _serial);
                    break;
                case "Forward" when trace: _tracer!.Draw(slot.Command, frame, view, extent, _serial); break;
                case "Forward": Forward(slot, frame, view, depth!.View, extent); break;
                case "Output": readback?.Invoke(slot.Command); break;
            }
        }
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
        if (_frames.Profiler.IsEnabled && _frames.FrameId % 30 == 0) _context.ReportMemoryBudget();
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
        _vk.DeviceWaitIdle(_device);
        foreach (var slot in _slots)
        {
            if (slot.Instances.Size != 0) _uploads.Retire(slot.Instances, slot.Submission);
            slot.Dispose();
        }
        _coast?.Dispose();
        _tracer?.Dispose();
        _pipelines?.Dispose();
        foreach (var sampler in _samplers.Values) _vk.DestroySampler(_device, sampler, null);
        foreach (var image in _textures.Values) image.Target.Dispose();
        foreach (var mesh in _meshes.Values) _geometry.Retire(mesh.Slice, mesh.LastUse);
        _geometry?.Collect(_serial);
        _uploads?.Collect(_serial);
        _geometry?.Dispose();
        _uploads?.Dispose();
        _shared?.Destroy();
        _swapchain?.Dispose();
        _context.Dispose();
    }
}
