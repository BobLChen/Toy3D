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

    private void ReserveMeshes(int count, Action waitForSlots)
    {
        // Keep a bounded working set. On an oversized frame the same batches are still drawn by the CPU.
        // Streaming can change the terrain count later in this submission.
        uint terrainGroups = _terrain ? (CoastTerrain.MaxObjects + 63u) / 64 : 0;
        ulong available = _drawLimit - _meshStart;
        // The scan consumes a quarter byte per instance, rounded up to a complete pair of words.
        uint maximum = (uint)Math.Min((65535UL - terrainGroups) * 64, 4 * available / (4 * BytesPerMesh + 1));
        if (MeshBytes(maximum) > available) maximum--;
        _meshCount = count <= maximum ? count : 0;
        bool underused = _bounds.Length > InitialMeshCapacity && _meshCount <= _bounds.Length / 4;
        _smallFrames = underused ? _smallFrames + 1 : 0;
        if (_meshCount <= _bounds.Length && _smallFrames < 120) return;
        _smallFrames = 0;
        uint capacity = Math.Clamp(BitOperations.RoundUpToPowerOf2((uint)_meshCount), InitialMeshCapacity, maximum);
        var bounds = new MeshBounds[capacity];
        var commands = new DrawIndexedIndirectCommand[capacity * 2];
        waitForSlots();
        ResizeBuffer(3, _meshStart + MeshBytes(capacity));
        _bounds = bounds;
        _commands = commands;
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
