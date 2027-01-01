using System.Buffers;
using System.Numerics;
using System.Runtime.InteropServices;
using BufferRanges;
using Silk.NET.Vulkan;
using Silk.NET.Vulkan.Extensions.KHR;
using Toy3D.Assets;
using Toy3D.Rendering;
using VulkanMemory;
using static Toy3D.Vulkan.VulkanApi;
using Access = Silk.NET.Vulkan.AccessFlags2;
using Stage = Silk.NET.Vulkan.PipelineStageFlags2;

namespace Toy3D.Vulkan;

/// <summary>World-space geometry with an identity TLAS instance. Dynamic mesh ranges support in-place updates.</summary>
internal sealed unsafe class TraceScene : IDisposable
{
    internal delegate void Upload(BufferSlice target, ReadOnlySpan<byte> data);
    private readonly Vk _vk;
    private readonly Device _device;
    private readonly KhrAccelerationStructure _api;
    private readonly BufferPool _pool;
    private readonly List<BufferSlice> _slices = [];
    private readonly List<BufferSlice> _temporary = [];
    private readonly TraceObject[] _objects;
    private readonly (MeshData Mesh, int Part, Matrix4x4 Model)[] _geometry;
    private readonly uint _scratchAlignment;
    private readonly BufferSlice _instance;
    private AccelerationStructureKHR _blas, _tlas;
    private bool _built, _materialUpload;
    private int _updates;
    private bool CanUpdate => _geometry.Length != 0;

    public BufferSlice Vertices { get; }
    public BufferSlice Indices { get; }
    public BufferSlice Materials { get; }
    public AccelerationStructureKHR TopLevel => _tlas;
    private readonly List<TraceGeometry.Map> _maps;
    public IReadOnlyList<TraceGeometry.Map> Maps => _maps;
    public ulong Bytes => _pool.CapacityBytes;
    public int Triangles { get; }

    public TraceScene(VulkanContext context, List<TraceObject> objects, AllocationStrategy strategy, Upload upload,
        int generatedTriangles = 0)
    {
        _vk = context.Api;
        _device = context.Device;
        // Coast shades from a separate material buffer. Keep no obsolete texture references on material edits.
        _objects = generatedTriangles == 0 ? objects.ToArray() : [];
        _geometry = generatedTriangles == 0 ? [] : objects.Select(o => (o.Mesh, o.Part, o.Instance.Model)).ToArray();
        var mesh = generatedTriangles == 0 ? new TraceGeometry(objects) : null;
        _maps = mesh?.Maps ?? [];
        Triangles = mesh?.Triangles ?? generatedTriangles;
        if (!_vk.TryGetDeviceExtension(context.Instance, _device, out _api))
            throw new NotSupportedException("Cannot load VK_KHR_acceleration_structure.");
        var capabilities = new PhysicalDeviceAccelerationStructurePropertiesKHR
        {
            SType = StructureType.PhysicalDeviceAccelerationStructurePropertiesKhr,
        };
        var properties = new PhysicalDeviceProperties2 { SType = StructureType.PhysicalDeviceProperties2, PNext = &capabilities };
        _vk.GetPhysicalDeviceProperties2(context.PhysicalDevice, &properties);
        uint storageLimit = properties.Properties.Limits.MaxStorageBufferRange;
        _scratchAlignment = capabilities.MinAccelerationStructureScratchOffsetAlignment;
        _pool = context.CreateBufferPool(1024 * 1024, BufferUsageFlags.AccelerationStructureBuildInputReadOnlyBitKhr |
            BufferUsageFlags.AccelerationStructureStorageBitKhr | BufferUsageFlags.ShaderDeviceAddressBit |
            BufferUsageFlags.StorageBufferBit | BufferUsageFlags.TransferDstBit, BufferAccess.Device, strategy);
        try
        {
            if (mesh != null)
            {
                Vertices = Store(mesh.Vertices);
                Indices = Store(mesh.Indices);
                Materials = Store(mesh.Materials);
            }
            else
            {
                // The two trailing vec4s per instance are shader-only data. They never enter a BLAS range.
                ulong bytes = checked(((ulong)Triangles * 3 + (ulong)objects.Count * 2) * 16);
                if (bytes > storageLimit) throw new NotSupportedException("Coast acceleration input exceeds GPU storage range.");
                Vertices = Allocate(bytes);
            }
            // VkAccelerationStructureInstanceKHR packs two 24:8 bitfields before the BLAS device address.
            var shape = TrianglesGeometry();
            _blas = Create(shape, (uint)Triangles, AccelerationStructureTypeKHR.BottomLevelKhr);
            var address = new AccelerationStructureDeviceAddressInfoKHR
            {
                SType = StructureType.AccelerationStructureDeviceAddressInfoKhr, AccelerationStructure = _blas,
            };
            var instance = new InstanceData(Vector4.UnitX, Vector4.UnitY, Vector4.UnitZ, 0xff000000, 0,
                _api.GetAccelerationStructureDeviceAddress(_device, &address));
            _instance = Store<InstanceData>([instance]);
            _temporary.Add(_instance);
            _tlas = Create(InstancesGeometry(), 1, AccelerationStructureTypeKHR.TopLevelKhr);
        }
        catch { Dispose(); throw; }

        BufferSlice Store<T>(T[] data) where T : unmanaged
        {
            var bytes = MemoryMarshal.AsBytes(data.AsSpan());
            if (bytes.Length > storageLimit)
                throw new NotSupportedException("Ray tracing data exceeds the GPU storage buffer range.");
            var slice = Allocate((ulong)bytes.Length);
            upload(slice, bytes);
            return slice;
        }
    }

    private readonly record struct InstanceData(Vector4 Row0, Vector4 Row1, Vector4 Row2, uint Mask, uint Flags, ulong Address);

    public bool Matches(List<TraceObject> objects) => CollectionsMarshal.AsSpan(objects).SequenceEqual(_objects);

    // The caller has drained previous submissions. Geometry and emitter sampling
    // stay valid if only the surface records and their sampled images changed.
    public bool TryUpdateMaterials(List<TraceObject> objects, Upload upload)
    {
        if (!_built || Generated || _objects.Length != objects.Count) return false;
        var input = CollectionsMarshal.AsSpan(objects);
        for (int i = 0; i < input.Length; i++)
        {
            ref readonly var a = ref _objects[i];
            ref readonly var b = ref input[i];
            if (a.Mesh != b.Mesh || a.Part != b.Part || a.Instance.Model != b.Instance.Model ||
                a.Instance.Tiling != b.Instance.Tiling || a.Emission != b.Emission) return false;
        }

        var scratch = ArrayPool<TraceGeometry.Surface>.Shared.Rent(input.Length);
        try
        {
            _maps.Clear();
            for (int i = 0; i < input.Length; i++) scratch[i] = TraceGeometry.Describe(input[i], _maps);
            upload(Materials, MemoryMarshal.AsBytes(scratch.AsSpan(0, input.Length)));
            input.CopyTo(_objects);
            _materialUpload = true;
            return true;
        }
        finally { ArrayPool<TraceGeometry.Surface>.Shared.Return(scratch); }
    }

    public bool MatchesCoastTopology(List<TraceObject> objects, out bool moved)
    {
        moved = false;
        if (!Generated || objects.Count != _geometry.Length) return false;
        var input = CollectionsMarshal.AsSpan(objects);
        for (int i = 0; i < objects.Count; i++)
        {
            ref readonly var a = ref input[i];
            ref readonly var b = ref _geometry[i];
            if (a.Mesh != b.Mesh || a.Part != b.Part) return false;
            moved |= a.Instance.Model != b.Model;
        }
        return true;
    }

    public bool ChangeTransform(int index, Matrix4x4 transform)
    {
        ref var item = ref _geometry[index];
        if (item.Model == transform) return false;
        item.Model = transform;
        return true;
    }

    private BufferSlice Allocate(ulong size)
    {
        var slice = _pool.Allocate(size, 256);
        _slices.Add(slice);
        return slice;
    }

    private ulong Address(BufferSlice buffer)
    {
        var info = new BufferDeviceAddressInfo { SType = StructureType.BufferDeviceAddressInfo, Buffer = buffer.Buffer };
        return _vk.GetBufferDeviceAddress(_device, &info) + buffer.Offset;
    }

    private bool Generated => Indices.Size == 0;
    private uint Stride => Generated ? 16u : (uint)sizeof(TraceGeometry.Point);

    private AccelerationStructureGeometryKHR TrianglesGeometry() => new()
    {
        SType = StructureType.AccelerationStructureGeometryKhr,
        GeometryType = GeometryTypeKHR.TrianglesKhr, Flags = GeometryFlagsKHR.OpaqueBitKhr,
        Geometry = new() { Triangles = new()
        {
            SType = StructureType.AccelerationStructureGeometryTrianglesDataKhr,
            VertexFormat = Format.R32G32B32Sfloat, VertexStride = Stride,
            VertexData = new() { DeviceAddress = Address(Vertices) },
            MaxVertex = Generated ? checked((uint)Triangles * 3 - 1) : (uint)(Vertices.Size / Stride) - 1,
            IndexType = Generated ? IndexType.NoneKhr : IndexType.Uint32,
            IndexData = new() { DeviceAddress = Generated ? 0 : Address(Indices) + 16 },
        } },
    };

    private AccelerationStructureGeometryKHR InstancesGeometry() => new()
    {
        SType = StructureType.AccelerationStructureGeometryKhr, GeometryType = GeometryTypeKHR.InstancesKhr,
        Geometry = new() { Instances = new()
        {
            SType = StructureType.AccelerationStructureGeometryInstancesDataKhr,
            Data = new() { DeviceAddress = Address(_instance) },
        } },
    };

    private readonly List<(AccelerationStructureBuildGeometryInfoKHR Build, uint Count)> _builds = [];

    private AccelerationStructureKHR Create(AccelerationStructureGeometryKHR geometry, uint count,
        AccelerationStructureTypeKHR type)
    {
        var build = new AccelerationStructureBuildGeometryInfoKHR
        {
            SType = StructureType.AccelerationStructureBuildGeometryInfoKhr,
            Type = type, Flags = BuildAccelerationStructureFlagsKHR.PreferFastTraceBitKhr |
                (CanUpdate ? BuildAccelerationStructureFlagsKHR.AllowUpdateBitKhr : 0),
            Mode = BuildAccelerationStructureModeKHR.BuildKhr, GeometryCount = 1, PGeometries = &geometry,
        };
        var sizes = new AccelerationStructureBuildSizesInfoKHR
        {
            SType = StructureType.AccelerationStructureBuildSizesInfoKhr,
        };
        _api.GetAccelerationStructureBuildSizes(_device, AccelerationStructureBuildTypeKHR.DeviceKhr, &build, &count, &sizes);
        var storage = Allocate(sizes.AccelerationStructureSize);
        ulong scratchBytes = CanUpdate ? Math.Max(sizes.UpdateScratchSize, sizes.BuildScratchSize) : sizes.BuildScratchSize;
        var scratch = Allocate(checked(scratchBytes + _scratchAlignment - 1));
        _temporary.Add(scratch);
        ulong mask = _scratchAlignment - 1;
        build.ScratchData.DeviceAddress = (Address(scratch) + mask) & ~mask;
        var info = new AccelerationStructureCreateInfoKHR
        {
            SType = StructureType.AccelerationStructureCreateInfoKhr, Type = type, Size = storage.Size,
            Buffer = storage.Buffer, Offset = storage.Offset,
        };
        AccelerationStructureKHR result;
        Check(_api.CreateAccelerationStructure(_device, &info, null, &result), "vkCreateAccelerationStructureKHR");
        build.PGeometries = null;
        build.DstAccelerationStructure = result;
        _builds.Add((build, count));
        return result;
    }

    public void Collect(ulong completed) => _pool.Collect(completed);

    public void Build(CommandBuffer command, ulong submission)
    {
        if (_materialUpload)
        {
            Barrier(_vk, command, Stage.CopyBit, Access.TransferWriteBit,
                Stage.FragmentShaderBit, Access.ShaderStorageReadBit);
            _materialUpload = false;
        }
        if (_built) return;
        Record(command, false);
        _built = true;
        if (CanUpdate) return;
        foreach (var slice in _temporary)
        {
            _slices.Remove(slice);
            _pool.Retire(slice, submission);
        }
        _temporary.Clear();
        _builds.Clear();
        if (!Generated)
            Console.WriteLine($"[Path tracing] VK_KHR_ray_query · BLAS + TLAS · {Triangles:N0} triangles · {Maps.Count} maps");
    }

    public bool Update(CommandBuffer command)
    {
        if (!_built || !CanUpdate) throw new InvalidOperationException("No updateable acceleration structure.");
        // Rebuild into the same storage periodically to limit quality loss from repeated refits.
        bool refit = (++_updates & 63) != 0;
        Record(command, refit);
        return refit;
    }

    private void Record(CommandBuffer command, bool refit)
    {
        const Stage buildStage = Stage.AccelerationStructureBuildBitKhr;
        var reader = Generated ? Stage.ComputeShaderBit : Stage.FragmentShaderBit;
        Barrier(_vk, command, Stage.CopyBit | (Generated ? Stage.ComputeShaderBit : 0),
            Access.TransferWriteBit | (Generated ? Access.ShaderStorageWriteBit : 0), buildStage | reader,
            Access.ShaderReadBit | Access.AccelerationStructureReadBitKhr);
        foreach (var (entry, count) in _builds)
        {
            var geometry = entry.Type == AccelerationStructureTypeKHR.BottomLevelKhr ? TrianglesGeometry() : InstancesGeometry();
            var info = entry;
            if (refit)
            {
                info.Mode = BuildAccelerationStructureModeKHR.UpdateKhr;
                info.SrcAccelerationStructure = info.DstAccelerationStructure;
            }
            info.PGeometries = &geometry;
            var range = new AccelerationStructureBuildRangeInfoKHR { PrimitiveCount = count };
            var ranges = &range;
            _api.CmdBuildAccelerationStructures(command, 1, &info, &ranges);
            Barrier(_vk, command, buildStage, Access.AccelerationStructureWriteBitKhr,
                buildStage | reader, Access.AccelerationStructureReadBitKhr);
        }
    }

    internal static void Barrier(Vk vk, CommandBuffer command, Stage before, Access source, Stage after, Access target)
    {
        var barrier = new MemoryBarrier2
        {
            SType = StructureType.MemoryBarrier2, SrcStageMask = before, SrcAccessMask = source,
            DstStageMask = after, DstAccessMask = target,
        };
        var dependency = new DependencyInfo
        {
            SType = StructureType.DependencyInfo, MemoryBarrierCount = 1, PMemoryBarriers = &barrier,
        };
        vk.CmdPipelineBarrier2(command, &dependency);
    }

    public void Dispose()
    {
        if (_tlas.Handle != 0) _api.DestroyAccelerationStructure(_device, _tlas, null);
        if (_blas.Handle != 0) _api.DestroyAccelerationStructure(_device, _blas, null);
        foreach (var slice in _slices) _pool.Retire(slice, 0);
        _pool.Collect(ulong.MaxValue);
        _pool.Dispose();
        _api.Dispose();
    }
}
