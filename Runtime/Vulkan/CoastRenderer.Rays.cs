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
    internal int AccelerationBuilds { get; private set; }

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
            Console.WriteLine("[Coast] No ray query support. Using PCSS/GTAO for requested ray effects.");
        }
        bool replace = _rays != null && (!enabled || _worldChanged || !_rays.MatchesCoastGeometry(frame.TraceObjects));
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
            Bind();
            return;
        }

        // The tile bins are unused before particle simulation. Temporarily store offsets for the compute expansion.
        // Distant hills use secondary cascades. Tiny grass blades and view-dependent tree cards stay in raster.
        var offsets = new uint[_world.Items.Count];
        uint vertexCount = 0;
        for (int i = 0; i < offsets.Length; i++)
        {
            var shape = _world.Items[i].Shape;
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
        if (offsets.Length != 0) Upload(3, MemoryMarshal.AsBytes(offsets.AsSpan()), stage, ParticleBinsStart);
        int sceneVertices = frame.TraceObjects.Sum(o => o.Mesh.Parts[o.Part].IndexCount);
        int triangles = checked((int)vertexCount + sceneVertices) / 3;
        _rays = new TraceScene(_context, frame.TraceObjects, _pool.Strategy, Copy, triangles);
        if (sceneVertices > 0)
        {
            var vertices = new Vector4[sceneVertices];
            int cursor = 0, instance = 0;
            foreach (var obj in frame.TraceObjects)
            {
                var part = obj.Mesh.Parts[obj.Part];
                instance++;
                var transform = obj.Instance.Model;
                transform.Translation -= _world.Origin;
                foreach (var index in obj.Mesh.Indices.AsSpan(part.FirstIndex, part.IndexCount))
                {
                    var v = Vector3.Transform(obj.Mesh.Vertices[index].Position, transform);
                    vertices[cursor] = new(v, cursor % 3 == 1 ? instance : 0);
                    cursor++;
                }
            }
            Write(_rays.Vertices, MemoryMarshal.AsBytes(vertices.AsSpan()), (ulong)vertexCount * 16);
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
        if (offsets.Length != 0)
        {
            Push((uint)_beacon.Length);
            Dispatch("expand", Math.Min(32768, (uint)offsets.Length), 1);
        }
        _rays.Build(_cmd, serial);
        AccelerationBuilds++;

        void Copy(BufferSlice target, ReadOnlySpan<byte> data) => Write(target, data, 0);
        void Write(BufferSlice target, ReadOnlySpan<byte> data, ulong offset)
        {
            if (offset + (ulong)data.Length > target.Size) throw new InvalidOperationException("Ray mesh upload out of bounds.");
            var source = stage(data);
            var copy = new BufferCopy(source.Offset, target.Offset + offset, source.Size);
            _vk.CmdCopyBuffer(_cmd, source.Buffer, target.Buffer, 1, &copy);
        }
    }
}
