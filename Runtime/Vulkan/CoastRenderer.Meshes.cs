using System.Numerics;
using System.Runtime.InteropServices;
using Silk.NET.Vulkan;
using Toy3D.Rendering;
using VulkanMemory;

namespace Toy3D.Vulkan;

internal sealed unsafe partial class CoastRenderer
{
    // Binding 3 ends with bounds, source and compacted instances, mask/scan data, then two commands per batch.
    // The detail phase reuses the output stream after the occluder pass finishes reading it.
    internal readonly record struct IndirectMeshes(BufferSlice Slice, ulong Vertices, ulong Commands);
    private readonly record struct MeshBounds(Vector3 Center, uint Command, Vector3 Extent, uint First);
    // Avoid replacing the shared draw buffer for the first few objects in a new scene.
    private const int InitialMeshCapacity = 16;
    // Each block of 32 meshes needs one visibility mask and one exclusive prefix.
    private static ulong ScanBytes(uint count) => count <= 64 ? 0 : 8UL * ((count + 31) / 32);
    private static ulong BytesPerMesh => (ulong)(sizeof(MeshBounds) + 2 * sizeof(InstanceData) + 2 * sizeof(DrawIndexedIndirectCommand));
    private static ulong MeshBytes(uint count) => count * BytesPerMesh + ScanBytes(count);
    private MeshBounds[] _bounds = new MeshBounds[InitialMeshCapacity];
    private DrawIndexedIndirectCommand[] _commands = new DrawIndexedIndirectCommand[2 * InitialMeshCapacity];
    private ulong _meshStart, _drawLimit;
    private int _meshCount, _smallFrames;
    private ulong InputOffset => _meshStart + (ulong)_meshCount * (ulong)sizeof(MeshBounds);
    private ulong StreamSize => (ulong)_meshCount * (ulong)sizeof(InstanceData);
    private ulong CommandOffset => InputOffset + 2 * StreamSize + ScanBytes((uint)_meshCount);
    internal int IndirectInstances => _meshCount;

    private uint _objectCapacity;
    private int _sparseFrames, _idleFrames;
    private ulong _tileBytes;

    // Both indices and indirect mesh commands share binding 3. Resize once before binding the
    // descriptor set, even when a terrain stream and a new mesh batch arrive in the same frame.
    private bool ReserveDraws(int count, Action waitForSlots)
    {
        uint objects = (uint)_world.Items.Count;
        uint minimum = _terrain ? 512u : 1u;
        if (objects > (_terrain ? CoastTerrain.MaxObjects : minimum))
            throw new InvalidDataException("Too many terrain objects.");
        _sparseFrames = _objectCapacity > minimum && objects <= _objectCapacity / 4 ? _sparseFrames + 1 : 0;
        bool resize = _objectCapacity == 0 || objects > _objectCapacity || _sparseFrames >= 120;
        uint capacity = resize ? Math.Max(minimum, BitOperations.RoundUpToPowerOf2(objects)) : _objectCapacity;
        uint words = _terrain ? CoastVisibility.IndexWords(capacity) : _beacon.Length == 0 ? 0u : 2u;
        // Ray geometry uses this space for one offset per object before emission.
        // Only sprite jobs need the much larger screen-space bit masks.
        _idleFrames = _tileBytes != 0 && _gpuParticles + _cpuSegments == 0 ? _idleFrames + 1 : 0;
        ulong tiles = _gpuParticles + _cpuSegments > 0
            ? CoastParticles.TileWords * 4UL * ((_size.Width + 15) / 16) * ((_size.Height + 15) / 16)
            : _idleFrames >= 120 ? 0 : _tileBytes;
        ulong objectStart = (ParticleBinsStart + Math.Max(4UL * capacity, tiles) + 15) & ~15UL;
        ulong start = (objectStart + 4UL * words + 15) & ~15UL;
        ulong bytes = capacity * (ulong)sizeof(CoastTerrain.Item);
        if (start + MeshBytes(InitialMeshCapacity) > _drawLimit || bytes > _drawLimit)
            throw new NotSupportedException("Terrain storage exceeds device limits.");

        // Oversized mesh batches still draw on the CPU. Reserve the current terrain dispatch first.
        uint terrainGroups = (objects + 63) / 64;
        ulong available = _drawLimit - start;
        // The scan consumes a quarter byte per instance, rounded up to a complete pair of words.
        uint maximum = (uint)Math.Min((65535UL - terrainGroups) * 64, 4 * available / (4 * BytesPerMesh + 1));
        if (MeshBytes(maximum) > available) maximum--;
        maximum = Math.Max(maximum, InitialMeshCapacity);
        _meshCount = count <= maximum ? count : 0;
        bool underused = _bounds.Length > InitialMeshCapacity && _meshCount <= _bounds.Length / 4;
        _smallFrames = underused ? _smallFrames + 1 : 0;
        bool meshes = _meshCount > _bounds.Length || _smallFrames >= 120 || _bounds.Length > maximum;
        if (!resize && !meshes && _objectStart == objectStart)
        {
            _tileBytes = tiles;
            return false;
        }

        uint size = meshes ? Math.Clamp(BitOperations.RoundUpToPowerOf2((uint)_meshCount), InitialMeshCapacity, maximum)
            : (uint)_bounds.Length;
        var bounds = meshes ? new MeshBounds[size] : _bounds;
        var commands = meshes ? new DrawIndexedIndirectCommand[size * 2] : _commands;
        if (_objectCapacity != 0) waitForSlots();
        // Allocate both slices before publishing either descriptor. A failed allocation
        // must not leave the old instance data paired with a shorter command buffer.
        var draws = _pool.Allocate(start + MeshBytes(size), 16);
        if (resize)
        {
            BufferSlice items;
            try { items = _pool.Allocate(bytes, 16); }
            catch
            {
                _pool.Retire(draws, 0);
                throw;
            }
            ReplaceBuffer(1, items);
            _sparseFrames = 0;
        }
        ReplaceBuffer(3, draws);
        if (meshes) _smallFrames = 0;
        _objectCapacity = capacity;
        _tileBytes = tiles;
        _objectStart = objectStart;
        _meshStart = start;
        _bounds = bounds;
        _commands = commands;
        return resize;
    }

    private void UploadMeshes(RenderSlot slot, SceneFrame frame, StageData stage)
    {
        var slice = _buffers[3];
        var copy = new BufferCopy(slot.Instances.Offset, slice.Offset + InputOffset, StreamSize);
        _vk.CmdCopyBuffer(_cmd, slot.Instances.Buffer, slice.Buffer, 1, &copy);
        int index = 0;
        foreach (var batch in frame.ShadowBatches)
        {
            var part = batch.Mesh.Parts[batch.Part];
            var command = new DrawIndexedIndirectCommand { IndexCount = (uint)part.IndexCount, FirstIndex = (uint)part.FirstIndex };
            uint word = checked((uint)((CommandOffset + (ulong)index * (ulong)sizeof(DrawIndexedIndirectCommand)) / 4));
            _commands[index++] = command;
            _commands[index++] = command;
            for (int i = batch.FirstInstance; i < batch.FirstInstance + batch.Count; i++)
            {
                var box = frame.OpaqueBounds(i);
                // Offset is in 32-bit words. Its top bit is free in the storage buffer address range.
                uint tagged = frame.HiddenByPvs(i) ? word | 0x80000000u : word;
                _bounds[i] = new(box.Center - _world.Origin, tagged, box.Extents, (uint)batch.FirstInstance);
            }
        }
        Upload(3, MemoryMarshal.AsBytes(_bounds.AsSpan(0, _meshCount)), stage, _meshStart);
        Upload(3, MemoryMarshal.AsBytes(_commands.AsSpan(0, index)), stage, CommandOffset);
    }

    private IndirectMeshes MeshCommands(bool detail) => new(_buffers[3], InputOffset + StreamSize,
        CommandOffset + (detail ? (ulong)sizeof(DrawIndexedIndirectCommand) : 0));
}
