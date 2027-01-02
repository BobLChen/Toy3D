using BufferRanges;
using Silk.NET.Vulkan;
using Silk.NET.Vulkan.Extensions.EXT;
using Toy3D.Rendering;
using Toy3D.Scenes;
using Toy3D.Shaders;
using VulkanMemory;
using static Toy3D.Vulkan.VulkanApi;
using static Silk.NET.Vulkan.ImageUsageFlags;

namespace Toy3D.Vulkan;

internal sealed unsafe partial class CoastRenderer : IDisposable
{
    private const int ShadowSide = 1024, WaveSide = 128;
    private const int AtlasCount = 3;
    private const int FirstTexture = 10, FirstStorage = 15, BindingCount = 23;
    private const ImageUsageFlags StorageUsage = StorageBit | SampledBit | TransferDstBit | TransferSrcBit;
    private const Format Hdr = Format.R16G16B16A16Sfloat;
    private const Format Depth = Format.D32Sfloat;
    private readonly VulkanContext _context;
    private readonly Vk _vk;
    private readonly Device _device;
    private readonly Format _output;
    private readonly Extent2D _display, _size;
    private readonly DepthLevel[] _pyramid;
    internal const int TreeBase = CoastTerrain.DirtyOffset + CoastTerrain.Capacity;
    internal const int TreeTexels = 48 * 96 * 8;
    internal BufferSlice TerrainBuffer => _buffers[2];
    internal BufferSlice ParticleBuffer => _buffers[7];
    internal BufferSlice WaveBuffer => _buffers[6];
    internal int FoamIndex => WaveSide * WaveSide * (1 + (int)((_frame - 1) & 1));
    internal BufferSlice DepthChain => _buffers[5];
    internal BufferSlice DrawCommands => _buffers[3];
    internal ReadOnlySpan<uint> TerrainDrawOffsets => _objectOffsets;
    internal ImageTarget SceneDepth => _targets[12];
    internal ImageTarget Environment => _targets[20];
    private readonly BufferPool _pool;
    private readonly BufferPool _readback;
    private readonly Dictionary<RenderSlot, BufferSlice> _counters = [];
    private readonly BufferSlice[] _buffers = new BufferSlice[FirstTexture];
    private readonly ImageTarget[] _targets = new ImageTarget[BindingCount];
    private readonly Dictionary<(string Name, bool Forward), Pipeline> _programs = [];
    private readonly ExtMeshShader? _mesh;
    private readonly bool _vrs;
    private readonly BeaconMesh.Point[] _beacon;
    private readonly bool _terrain;
    private readonly CoastTerrain _world = new();
    private DescriptorSetLayout _setLayout, _materialLayout;
    private PipelineLayout _layout;
    private DescriptorPool _descriptors;
    private DescriptorSet _set;
    private Sampler _sampler;
    private bool _initialized;
    public int Pipelines => _programs.Count + _surfaces.Count;
    private readonly Dictionary<(string Pass, string Vertex, string Fragment), (Pipeline Program, ulong Serial)> _surfaces = [];
    private ulong _surfaceSerial;

    private Pipeline SurfacePipeline(string pass, ShaderVariant shader)
    {
        var data = shader.Interface;
        var key = (pass, data.Vertex.CodeHash, data.Fragment.CodeHash);
        if (!_surfaces.TryGetValue(key, out var current))
        {
            bool transparent = pass is "Weighted" or "Alpha";
            bool shadow = pass == "ObjectShadow";
            if (data.Definition.Name != "Toy3D/SurfaceGraph" || data.Fragment.Outputs.Length != (shadow ? 0 : transparent ? 2 : 3))
                throw new InvalidDataException("Surface shader and render pass disagree.");
            var mode = pass == "Weighted" ? MeshBlend.Weighted : transparent ? MeshBlend.Premultiplied : MeshBlend.Opaque;
            current.Program = VulkanPipeline.CreateGenerated(_context, shader,
                shadow ? [] : transparent ? [Hdr, Hdr] : [Hdr, Hdr, Format.R16G16Sfloat], _layout,
                transparent ? Format.Undefined : Depth, sceneMesh: true, mode: mode);
        }
        if (current.Serial != _surfaceSerial) _surfaces[key] = (current.Program, _surfaceSerial);
        return current.Program;
    }

    private void CollectSurfaces(ulong completed)
    {
        foreach (var (key, entry) in _surfaces)
        {
            if (entry.Serial > completed || completed - entry.Serial < 120 && _surfaces.Count <= 128) continue;
            _vk.DestroyPipeline(_device, entry.Program, null);
            _surfaces.Remove(key);
        }
    }
    public int Visible { get; private set; }
    public int Rejected { get; private set; }
    public int Occluded { get; private set; }
    public int Triangles { get; private set; }
    public int Impostors { get; private set; }
    public int GrassClusters { get; private set; }
    public int VisiblePages { get; private set; }
    private bool _streamingMeshes;
    public bool Streaming => _world.Loading || _streamingMeshes;
    public int PageUpdates => _world.Changes.Count;
    public int HiddenCells => _world.HiddenCells;
    public ulong BufferBytes => _pool.CapacityBytes + _readback.CapacityBytes + (_rays?.Bytes ?? 0);
    public ulong ImageBytes { get; private set; }
    public int Draws { get; private set; }
    public bool MeshActive { get; private set; }
    public bool RateActive { get; private set; }
    public int Pages => _world.Resident;

    public CoastRenderer(VulkanContext context, Format format, Extent2D display, Extent2D size, AllocationStrategy strategy, SceneFrame frame,
        CompiledCameraGraph graph)
    {
        _graph = graph;
        _terrain = frame.Coast!.World.Terrain;
        _beacon = frame.Coast.World.Beacon ? BeaconMesh.Generate() : [];
        _context = context;
        _vk = context.Api;
        _device = context.Device;
        _display = display;
        _size = size;
        _pyramid = DepthLevel.Layout(size.Width, size.Height);
        _output = format;
        if (!context.SupportsCompute) throw new NotSupportedException("Coast requires a graphics queue with compute.");
        _pool = context.CreateBufferPool(4 * 1024 * 1024, BufferUsageFlags.StorageBufferBit |
            BufferUsageFlags.TransferDstBit | BufferUsageFlags.TransferSrcBit | BufferUsageFlags.IndirectBufferBit | BufferUsageFlags.VertexBufferBit,
            BufferAccess.Device, strategy);
        try
        {
            _readback = context.CreateBufferPool(4096, BufferUsageFlags.TransferDstBit, BufferAccess.Readback, strategy);
            if (SupportsMeadow() && _vk.TryGetDeviceExtension(context.Instance, _device, out ExtMeshShader mesh))
                _mesh = mesh;
            _vrs = HasRate2x2();
            Allocate();
            BindResources();
            Console.WriteLine($"[Coast] {_size.Width}×{_size.Height} → {_display.Width}×{_display.Height} · " +
                $"mesh={_mesh != null} · VRS 2×2={_vrs}");
        }
        catch { Dispose(); throw; }
    }

    public bool Matches(Format format, Extent2D display, Extent2D size, AllocationStrategy strategy, Coast world) =>
        _terrain == world.Terrain && (_beacon.Length > 0) == world.Beacon &&
        format == _output && _pool.Strategy == strategy && display.Width == _display.Width &&
        display.Height == _display.Height && size.Width == _size.Width && size.Height == _size.Height;

    private bool SupportsMeadow()
    {
        if (!_context.SupportsMeshShading) return false;
        var mesh = new PhysicalDeviceMeshShaderPropertiesEXT { SType = StructureType.PhysicalDeviceMeshShaderPropertiesExt };
        var properties = new PhysicalDeviceProperties2 { SType = StructureType.PhysicalDeviceProperties2, PNext = &mesh };
        _vk.GetPhysicalDeviceProperties2(_context.PhysicalDevice, &properties);
        // There are 64 inner tiles with at most 305 grass clusters each.
        const uint maxClusters = 64 * 305;
        return mesh.MaxMeshWorkGroupCount[0] >= maxClusters && mesh.MaxMeshWorkGroupTotalCount >= maxClusters &&
            mesh.MaxMeshWorkGroupSize[0] >= 8 && mesh.MaxMeshWorkGroupInvocations >= 8 &&
            mesh.MaxMeshOutputVertices >= 24 && mesh.MaxMeshOutputPrimitives >= 8 && mesh.MaxMeshOutputComponents >= 20;
    }

    private bool HasRate2x2()
    {
        if (!_context.SupportsShadingRate) return false;
        // This physical-device command is resolved through the instance, even though VRS is a device extension.
        var query = (delegate* unmanaged<PhysicalDevice, uint*, PhysicalDeviceFragmentShadingRateKHR*, Result>)
            (nint)_vk.GetInstanceProcAddr(_context.Instance, "vkGetPhysicalDeviceFragmentShadingRatesKHR");
        if (query == null) return false;
        uint count = 0;
        var device = _context.PhysicalDevice;
        Check(query(device, &count, null), "vkGetPhysicalDeviceFragmentShadingRatesKHR");
        var items = new PhysicalDeviceFragmentShadingRateKHR[count];
        foreach (ref var item in items.AsSpan()) item.SType = StructureType.PhysicalDeviceFragmentShadingRateKhr;
        fixed (PhysicalDeviceFragmentShadingRateKHR* ptr = items)
            Check(query(device, &count, ptr), "vkGetPhysicalDeviceFragmentShadingRatesKHR");
        return items.Any(i => i.FragmentSize.Width == 2 && i.FragmentSize.Height == 2 &&
            (i.SampleCounts & SampleCountFlags.Count1Bit) != 0);
    }

    private void Allocate()
    {
        _vk.GetPhysicalDeviceProperties(_context.PhysicalDevice, out var gpu);
        var limits = gpu.Limits;
        if (limits.MaxPerStageDescriptorStorageBuffers < FirstTexture + (_context.SupportsPathTracing ? 1 : 0) ||
            limits.MaxPerStageDescriptorStorageImages < BindingCount - FirstStorage)
            throw new NotSupportedException("Coast exceeds the per-stage storage buffer or image limit.");
        Buffer(0, (ulong)sizeof(Uniforms) + 64 * 16);
        Buffer(1, (ulong)((_terrain ? CoastTerrain.MaxObjects : 1) * sizeof(CoastTerrain.Item)));
        Buffer(2, _terrain ? (TreeBase + TreeTexels) * 16UL : 16);
        _drawLimit = limits.MaxStorageBufferRange;
        _objectStart = (ParticleBinsStart + Math.Max(4UL * CoastTerrain.MaxObjects,
            CoastParticles.TileWords * 4UL * ((_size.Width + 15) / 16) * ((_size.Height + 15) / 16)) + 15) & ~15UL;
        int words = _terrain ? CoastVisibility.MaxIndexWords : _beacon.Length == 0 ? 0 : 2;
        _meshStart = (_objectStart + 4UL * (uint)words + 15) & ~15UL;
        Buffer(3, _meshStart + MeshBytes(InitialMeshCapacity));
        Buffer(4, (ulong)(Math.Max(1, _beacon.Length) * sizeof(BeaconMesh.Point)));
        Buffer(5, _pyramid[^1].End * 4UL);
        Buffer(6, 3 * WaveSide * WaveSide * 16);
        Buffer(7, 16 * (131088UL + 2UL * ((_display.Width + 3) / 4) * ((_display.Height + 3) / 4)));
        Buffer(8, 512 * 1024);
        Buffer(9, MeteringBytes(_graph));
        const ImageUsageFlags color = ImageUsageFlags.ColorAttachmentBit | SampledBit;
        const ImageUsageFlags depth = DepthStencilAttachmentBit | SampledBit;
        Image(10, _size, Hdr, color);
        Image(11, _size, Hdr, color);
        Image(12, _size, Depth, depth | TransferSrcBit);
        Image(13, _size, Format.R16G16Sfloat, color);
        Image(14, new(ShadowSide * AtlasCount, ShadowSide), Depth, depth);
        Image(15, _size, Hdr, StorageUsage | ColorAttachmentBit);
        Image(16, _size, Hdr, StorageUsage);
        Image(17, _display, Hdr, StorageUsage);
        Image(18, _display, Hdr, StorageUsage);
        Image(19, MomentSize(_graph), Format.R32G32Sfloat, StorageUsage);
        Image(20, new(256, 320), Hdr, StorageUsage);
        if (_graph.ReuseLighting) _targets[21] = _targets[15];
        else Image(21, _size, Hdr, StorageUsage | ColorAttachmentBit);
        Image(22, _size, Hdr, StorageUsage);

        void Buffer(int binding, ulong bytes)
        {
            if (bytes > limits.MaxStorageBufferRange) throw new NotSupportedException("Storage range exceeds device limits.");
            _buffers[binding] = _pool.Allocate(bytes, 16);
        }
        void Image(int binding, Extent2D extent, Format format, ImageUsageFlags usage)
        {
            var target = new ImageTarget(_context, extent, format, 1, format == Depth, usage);
            _targets[binding] = target;
            ImageBytes += target.Bytes;
        }
    }

    private bool _latticeReady;
    private static ulong MeteringBytes(CompiledCameraGraph graph) => 4096UL + (graph.Features.Lattice ? 128 * 256 * 16UL : 0);

    private void ResizeBuffer(uint binding, ulong size, ulong submission = 0)
    {
        var previous = _buffers[binding];
        var slice = _pool.Allocate(size, 16);
        var descriptor = new DescriptorBufferInfo(slice.Buffer, slice.Offset, slice.Size);
        var write = new WriteDescriptorSet
        {
            SType = StructureType.WriteDescriptorSet, DstSet = _set, DstBinding = binding, DescriptorCount = 1,
            DescriptorType = DescriptorType.StorageBuffer, PBufferInfo = &descriptor,
        };
        _vk.UpdateDescriptorSets(_device, 1, &write, 0, null);
        _buffers[binding] = slice;
        if (submission != 0)
        {
            // Keep eye adaptation when the optional cloud lattice grows or shrinks behind the meter.
            var copy = new BufferCopy(previous.Offset, slice.Offset, 4096);
            _vk.CmdCopyBuffer(_cmd, previous.Buffer, slice.Buffer, 1, &copy);
        }
        _pool.Retire(previous, submission);
    }

    private static Extent2D MomentSize(CompiledCameraGraph graph) =>
        graph.Features.Variance ? new(ShadowSide * AtlasCount, ShadowSide) : new(1, 1);

    private void Configure(CompiledCameraGraph graph, Action waitForSlots, ulong serial)
    {
        bool moments = graph.Features.Variance != _graph.Features.Variance;
        bool water = graph.ReuseLighting != _graph.ReuseLighting;
        bool lattice = graph.Features.Lattice != _graph.Features.Lattice;
        if (moments || water || lattice)
        {
            // The descriptor set is shared. No readers may remain when an image or binding changes.
            waitForSlots();
            if (lattice)
            {
                ResizeBuffer(9, MeteringBytes(graph), serial);
                _latticeReady = false;
            }
            if (moments) Replace(19, new(_context, MomentSize(graph), Format.R32G32Sfloat, 1, false, StorageUsage));
            if (water) Replace(21, graph.ReuseLighting ? _targets[15] : new(_context, _size, Hdr, 1, false, StorageUsage | ColorAttachmentBit));
            Barrier();
        }
        _graph = graph;

        void Replace(int binding, ImageTarget image)
        {
            var previous = _targets[binding];
            _targets[binding] = image;
            if (image != _targets[15])
            {
                ImageBytes += image.Bytes;
                if (_initialized) InitializeImage(image);
            }
            var info = new DescriptorImageInfo(default, image.View, ImageLayout.General);
            var write = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet, DstSet = _set, DstBinding = (uint)binding,
                DescriptorType = DescriptorType.StorageImage, DescriptorCount = 1, PImageInfo = &info,
            };
            _vk.UpdateDescriptorSets(_device, 1, &write, 0, null);
            if (previous == _targets[15]) return;
            ImageBytes -= previous.Bytes;
            previous.Dispose();
        }
    }

    private void BindResources()
    {
        var sampler = new SamplerCreateInfo
        {
            SType = StructureType.SamplerCreateInfo,
            AddressModeU = SamplerAddressMode.ClampToEdge, AddressModeV = SamplerAddressMode.ClampToEdge,
            AddressModeW = SamplerAddressMode.ClampToEdge, MagFilter = Filter.Nearest, MinFilter = Filter.Nearest,
        };
        Check(_vk.CreateSampler(_device, &sampler, null, out _sampler), "vkCreateSampler");
        bool hardware = _context.SupportsPathTracing;
        int limit = BindingCount + (hardware ? 2 : 0);
        var bindings = stackalloc DescriptorSetLayoutBinding[limit];
        for (uint i = 0; i < BindingCount; i++)
        {
            var type = i < FirstTexture ? DescriptorType.StorageBuffer :
                i < FirstStorage ? DescriptorType.CombinedImageSampler : DescriptorType.StorageImage;
            bindings[i] = new(i, type, 1, ShaderStageFlags.All);
        }
        if (hardware)
        {
            bindings[23] = new(23, DescriptorType.StorageBuffer, 1, ShaderStageFlags.ComputeBit);
            bindings[24] = new(24, DescriptorType.AccelerationStructureKhr, 1, ShaderStageFlags.ComputeBit);
        }
        var layout = new DescriptorSetLayoutCreateInfo
        {
            SType = StructureType.DescriptorSetLayoutCreateInfo, BindingCount = (uint)limit, PBindings = bindings,
        };
        Check(_vk.CreateDescriptorSetLayout(_device, &layout, null, out _setLayout), "vkCreateDescriptorSetLayout");
        var albedo = new DescriptorSetLayoutBinding(0, DescriptorType.CombinedImageSampler, 1, ShaderStageFlags.FragmentBit);
        layout.BindingCount = 1;
        layout.PBindings = &albedo;
        Check(_vk.CreateDescriptorSetLayout(_device, &layout, null, out _materialLayout), "vkCreateDescriptorSetLayout");
        var setLayout = _setLayout;
        var layouts = stackalloc DescriptorSetLayout[2] { _setLayout, _materialLayout };
        var range = new PushConstantRange(ShaderStageFlags.All, 0, 16);
        var pipeline = new PipelineLayoutCreateInfo
        {
            SType = StructureType.PipelineLayoutCreateInfo, SetLayoutCount = 2, PSetLayouts = layouts,
            PushConstantRangeCount = 1, PPushConstantRanges = &range,
        };
        Check(_vk.CreatePipelineLayout(_device, &pipeline, null, out _layout), "vkCreatePipelineLayout");
        var counts = stackalloc DescriptorPoolSize[4];
        counts[0] = new(DescriptorType.StorageBuffer, FirstTexture + (hardware ? 1u : 0u));
        if (hardware) counts[3] = new(DescriptorType.AccelerationStructureKhr, 1);
        counts[1] = new(DescriptorType.CombinedImageSampler, FirstStorage - FirstTexture);
        counts[2] = new(DescriptorType.StorageImage, BindingCount - FirstStorage);
        var pool = new DescriptorPoolCreateInfo
        {
            SType = StructureType.DescriptorPoolCreateInfo, MaxSets = 1, PPoolSizes = counts, PoolSizeCount = hardware ? 4u : 3u,
        };
        Check(_vk.CreateDescriptorPool(_device, &pool, null, out _descriptors), "vkCreateDescriptorPool");
        var request = new DescriptorSetAllocateInfo
        {
            SType = StructureType.DescriptorSetAllocateInfo, DescriptorPool = _descriptors,
            DescriptorSetCount = 1, PSetLayouts = &setLayout,
        };
        Check(_vk.AllocateDescriptorSets(_device, &request, out _set), "vkAllocateDescriptorSets");
        for (uint i = 0; i < BindingCount; i++)
        {
            var write = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet, DstSet = _set, DstBinding = i,
                DescriptorType = bindings[i].DescriptorType, DescriptorCount = 1,
            };
            DescriptorBufferInfo buffer;
            DescriptorImageInfo image;
            if (i < FirstTexture)
            {
                var slice = _buffers[i];
                buffer = new(slice.Buffer, slice.Offset, slice.Size);
                write.PBufferInfo = &buffer;
            }
            else
            {
                image = new(i < FirstStorage ? _sampler : default, _targets[i].View, ImageLayout.General);
                write.PImageInfo = &image;
            }
            _vk.UpdateDescriptorSets(_device, 1, &write, 0, null);
        }
    }

    internal static byte[] Kernel(string name)
    {
        string file = Path.Combine(AppContext.BaseDirectory, "resources", "coast", name + ".spv");
        var code = Assets.ProjectPaths.ReadBytes(file, 8 * 1024 * 1024);
        if (code.Length < 20 || code.Length % 4 != 0 || BitConverter.ToUInt32(code) != 0x07230203)
            throw new InvalidDataException("Invalid SPIR-V kernel.");
        return code;
    }

    private Pipeline Program(string name)
    {
        bool forward = !_graph.Features.Deferred && name is "Geometry" or "Coarse" or "Meadow" or "SceneObject";
        var key = (name, forward);
        if (_programs.TryGetValue(key, out var pipeline)) return pipeline;
        string stem = Path.Combine(AppContext.BaseDirectory, "resources", "coast");
        Format[] gbuffer = [Hdr, Hdr, Format.R16G16Sfloat];
        pipeline = name switch
        {
            "Geometry" or "Coarse" or "Meadow" => VulkanPipeline.CreateGenerated(_context, ShaderVariant.Load(stem, forward ? ["FORWARD"] : []),
                gbuffer, _layout, Depth, name == "Coarse", name == "Meadow" ? Kernel("meadow.mesh") : default),
            "Weighted" or "Alpha" => VulkanPipeline.CreateGenerated(_context,
                ShaderVariant.Load(stem + "Object", ["TRANSPARENT"]), [Hdr, Hdr], _layout, Format.Undefined,
                sceneMesh: true, mode: name == "Weighted" ? MeshBlend.Weighted : MeshBlend.Premultiplied),
            "SceneObject" or "ObjectShadow" => VulkanPipeline.CreateGenerated(_context,
                ShaderVariant.Load(stem + "Object", name == "ObjectShadow" ? ["SHADOW"] : forward ? ["FORWARD"] : []),
                name == "ObjectShadow" ? [] : gbuffer, _layout, Depth, sceneMesh: true),
            "Shadow" => VulkanPipeline.CreateGenerated(_context, ShaderVariant.Load(stem, ["SHADOW"]),
                [], _layout, Depth),
            "Output" => VulkanPipeline.CreateGenerated(_context, ShaderVariant.Load(stem, ["OUTPUT"]),
                [_output], _layout, Format.Undefined),
            _ => VulkanPipeline.Compute(_context, _layout, Kernel(name + ".comp")),
        };
        _programs.Add(key, pipeline);
        return pipeline;
    }

    public void Dispose()
    {
        _world.Dispose();
        _rays?.Dispose();
        _dlss?.Dispose();
        foreach (var pipeline in _programs.Values) _vk.DestroyPipeline(_device, pipeline, null);
        foreach (var entry in _surfaces.Values) _vk.DestroyPipeline(_device, entry.Program, null);
        if (_descriptors.Handle != 0) _vk.DestroyDescriptorPool(_device, _descriptors, null);
        if (_layout.Handle != 0) _vk.DestroyPipelineLayout(_device, _layout, null);
        if (_materialLayout.Handle != 0) _vk.DestroyDescriptorSetLayout(_device, _materialLayout, null);
        if (_setLayout.Handle != 0) _vk.DestroyDescriptorSetLayout(_device, _setLayout, null);
        if (_sampler.Handle != 0) _vk.DestroySampler(_device, _sampler, null);
        if (_targets[21] == _targets[15]) _targets[21] = null!;
        foreach (var target in _targets) target?.Dispose();
        foreach (var slice in _buffers) if (slice.Size > 0) _pool.Retire(slice, 0);
        _pool.Collect(ulong.MaxValue);
        _pool.Dispose();
        foreach (var counter in _counters.Values) _readback.Retire(counter, 0);
        _readback?.Collect(0);
        _readback?.Dispose();
        _mesh?.Dispose();
    }
}
