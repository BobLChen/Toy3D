using System.Buffers;
using System.Numerics;
using System.Runtime.InteropServices;
using Silk.NET.Vulkan;
using Toy3D.Rendering;
using VulkanMemory;

namespace Toy3D.Vulkan;

internal sealed unsafe partial class CoastRenderer
{
    private TraceScene? _rays;
    private bool _worldChanged, _rayWarning, _materialsChanged;
    private Vector4[] _rayMaterials = [];
    private uint _landscapeVertices;
    internal int AccelerationBuilds { get; private set; }
    internal int AccelerationRefits { get; private set; }
    internal ulong RayVertexUploadBytes { get; private set; }
    internal ulong RayStructure => _rays?.TopLevel.Handle ?? 0;

    private void PrepareRayMaterials(SceneFrame frame, bool enabled)
    {
        int count = enabled ? frame.TraceObjects.Count : 0;
        _materialsChanged = _rayMaterials.Length != count * 2;
        if (_materialsChanged) _rayMaterials = new Vector4[checked(count * 2)];
        for (int i = 0; i < count; i++)
        {
            var instance = frame.TraceObjects[i].Instance;
            var tint = Vector4.Clamp(instance.Tint, Vector4.Zero, Vector4.One);
            tint.W = instance.Dissolve;
            var emission = new Vector4(Vector3.Clamp(instance.Emission, Vector3.Zero, new(60000)), instance.Surface.Y);
            _materialsChanged |= tint != _rayMaterials[2*i] || emission != _rayMaterials[2*i+1];
            _rayMaterials[2*i] = tint;
            _rayMaterials[2*i+1] = emission;
        }
    }
    public int RayTriangles => _rays?.Triangles ?? 0;

    private void UpdateAcceleration(SceneFrame frame, StageData stage, Action waitForSlots, ulong serial)
    {
        bool requested = frame.Coast!.Rays;
        bool enabled = _graph.Features.Rays;
        if (requested && !_context.SupportsPathTracing && !_rayWarning)
        {
            _rayWarning = true;
            Console.WriteLine("[Coast] No ray query support. Using PCSS, GTAO and screen-space local shadows where applicable.");
        }
        RayVertexUploadBytes = 0;
        bool moved = false;
        bool replace = _rays != null && (!enabled || _worldChanged || !_rays.MatchesCoastTopology(frame.TraceObjects, out moved));
        if (replace || (_initialized && enabled && _rays == null))
        {
            // Finish readers before replacing the scene's descriptor set and acceleration structures.
            waitForSlots();
            _rays?.Dispose();
            _rays = null;
        }
        if (!enabled || _rays != null)
        {
            if (_rays != null && _materialsChanged && _rayMaterials.Length != 0)
                Write(_rays.Vertices, MemoryMarshal.AsBytes(_rayMaterials.AsSpan()), (ulong)_rays.Triangles * 48);
            if (_rays != null && moved)
            {
                UploadObjects(_rays, true);
                if (_rays.Update(_cmd)) AccelerationRefits++;
                else AccelerationBuilds++;
            }
            Bind();
            return;
        }

        uint vertexCount = UploadRayOffsets(stage);
        int sceneVertices = 0;
        foreach (ref readonly var obj in CollectionsMarshal.AsSpan(frame.TraceObjects))
            sceneVertices = checked(sceneVertices + obj.Mesh.Parts[obj.Part].IndexCount);
        int triangles = checked((int)vertexCount + sceneVertices) / 3;
        _rays = CreateAcceleration(frame, stage, triangles);
        if (sceneVertices > 0)
        {
            _landscapeVertices = vertexCount;
            UploadObjects(_rays, false);
            Write(_rays.Vertices, MemoryMarshal.AsBytes(_rayMaterials.AsSpan()), (ulong)triangles * 48);
        }
        var acceleration = _rays.TopLevel;
        var info = new WriteDescriptorSetAccelerationStructureKHR
        {
            SType = StructureType.WriteDescriptorSetAccelerationStructureKhr,
            AccelerationStructureCount = 1, PAccelerationStructures = &acceleration,
        };
        var buffer = new DescriptorBufferInfo(_rays.Vertices.Buffer, _rays.Vertices.Offset, _rays.Vertices.Size);
        var writes = stackalloc WriteDescriptorSet[2];
        writes[0] = new()
        {
            SType = StructureType.WriteDescriptorSet, DstSet = _set, DstBinding = 23, DescriptorCount = 1,
            DescriptorType = DescriptorType.StorageBuffer, PBufferInfo = &buffer,
        };
        writes[1] = new()
        {
            SType = StructureType.WriteDescriptorSet, DstSet = _set, DstBinding = 24, DescriptorCount = 1,
            DescriptorType = DescriptorType.AccelerationStructureKhr, PNext = &info,
        };
        _vk.UpdateDescriptorSets(_device, 2, writes, 0, null);
        Bind();
        Barrier();
        if (_world.Items.Count != 0)
        {
            Push((uint)_beacon.Length);
            Dispatch("expand", Math.Min(32768, (uint)_world.Items.Count), 1);
        }
        _rays.Build(_cmd, serial);
        AccelerationBuilds++;

        // Upload only changed contiguous vertex ranges. Bound CPU scratch even for large imported meshes.
        void UploadObjects(TraceScene rays, bool changedOnly)
        {
            const int chunk = 12288;
            var vertices = ArrayPool<Vector4>.Shared.Rent(chunk);
            uint first = _landscapeVertices;
            int used = 0;
            try
            {
                var objects = CollectionsMarshal.AsSpan(frame.TraceObjects);
                for (int i = 0; i < objects.Length; i++)
                {
                    ref readonly var obj = ref objects[i];
                    var part = obj.Mesh.Parts[obj.Part];
                    var transform = obj.Instance.Model;
                    if (changedOnly && !rays.ChangeTransform(i, transform))
                    {
                        Flush();
                        first += (uint)part.IndexCount;
                        continue;
                    }
                    transform.Translation -= _world.Origin;
                    int corner = 0;
                    foreach (var index in obj.Mesh.Indices.AsSpan(part.FirstIndex, part.IndexCount))
                    {
                        var v = Vector3.Transform(obj.Mesh.Vertices[index].Position, transform);
                        vertices[used++] = new(v, corner++ % 3 == 1 ? i + 1 : 0);
                        if (used == chunk) Flush();
                    }
                }
                Flush();
            }
            finally { ArrayPool<Vector4>.Shared.Return(vertices); }

            void Flush()
            {
                if (used == 0) return;
                Write(rays.Vertices, MemoryMarshal.AsBytes(vertices.AsSpan(0, used)), (ulong)first * 16);
                RayVertexUploadBytes += (ulong)used * 16;
                first += (uint)used;
                used = 0;
            }
        }

        void Write(BufferSlice target, ReadOnlySpan<byte> data, ulong offset) => WriteRays(target, data, offset, stage);
    }

    // The expansion pass shares tile storage with later particle jobs. StageUpload copies
    // the exact range before returning, so the scratch can be returned immediately.
    private uint UploadRayOffsets(StageData stage)
    {
        var items = CollectionsMarshal.AsSpan(_world.Items);
        if (items.IsEmpty) return 0;
        uint[]? rented = null;
        Span<uint> offsets = items.Length <= 256 ? stackalloc uint[items.Length] :
            (rented = ArrayPool<uint>.Shared.Rent(items.Length)).AsSpan(0, items.Length);
        try
        {
            // Distant hills use secondary cascades. Grass and view-dependent cards stay in raster.
            uint vertexCount = 0;
            for (int i = 0; i < offsets.Length; i++)
            {
                var shape = items[i].Shape;
                uint count = (CoastTerrain.Kind)shape.W switch
                {
                    CoastTerrain.Kind.Ground when shape.Y <= 1 => 32 * 32 * 6,
                    CoastTerrain.Kind.Boulder => 8 * 4 * 6,
                    CoastTerrain.Kind.Pine => 7 * 8 * 6,
                    CoastTerrain.Kind.Building => (uint)_beacon.Length,
                    _ => 0,
                };
                offsets[i] = count > 0 ? vertexCount : uint.MaxValue;
                vertexCount = checked(vertexCount + count);
            }
            Upload(3, MemoryMarshal.AsBytes(offsets), stage, ParticleBinsStart);
            return vertexCount;
        }
        finally
        {
            if (rented != null) ArrayPool<uint>.Shared.Return(rented);
        }
    }

    private TraceScene CreateAcceleration(SceneFrame frame, StageData stage, int triangles) =>
        new(_context, frame.TraceObjects, _pool.Strategy, (target, data) => WriteRays(target, data, 0, stage), triangles);

    private void WriteRays(BufferSlice target, ReadOnlySpan<byte> data, ulong offset, StageData stage)
    {
        if (offset + (ulong)data.Length > target.Size) throw new InvalidOperationException("Ray mesh upload out of bounds.");
        var source = stage(data);
        var copy = new BufferCopy(source.Offset, target.Offset + offset, source.Size);
        _vk.CmdCopyBuffer(_cmd, source.Buffer, target.Buffer, 1, &copy);
    }
}
