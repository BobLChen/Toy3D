using System.Numerics;
using System.Runtime.InteropServices;
using Silk.NET.Vulkan;
using Toy3D.Rendering;
using VulkanMemory;

namespace Toy3D.Vulkan;

internal sealed unsafe partial class CoastRenderer
{
    // Binding 3 ends with bounds, source instances, a compacted vertex stream and two commands per batch.
    // The two dispatches reuse the output stream only after the occluder pass finishes reading it.
    internal readonly record struct IndirectMeshes(BufferSlice Slice, ulong Vertices, ulong Commands);
    private readonly record struct MeshBounds(Vector3 Center, uint Command, Vector3 Extent, uint First);
    // Avoid replacing the shared draw buffer for the first few objects in a new scene.
    private const int InitialMeshCapacity = 16;
    private static ulong BytesPerMesh => (ulong)(sizeof(MeshBounds) + 2 * sizeof(InstanceData) + 2 * sizeof(DrawIndexedIndirectCommand));
    private MeshBounds[] _bounds = new MeshBounds[InitialMeshCapacity];
    private DrawIndexedIndirectCommand[] _commands = new DrawIndexedIndirectCommand[2 * InitialMeshCapacity];
    private ulong _meshStart, _drawLimit;
    private int _meshCount, _smallFrames;
    private ulong InputOffset => _meshStart + (ulong)_meshCount * (ulong)sizeof(MeshBounds);
    private ulong StreamSize => (ulong)_meshCount * (ulong)sizeof(InstanceData);
    private ulong CommandOffset => InputOffset + 2 * StreamSize;
    internal int IndirectInstances => _meshCount;

    private void ReserveMeshes(int count, Action waitForSlots)
    {
        // Keep a bounded working set. On an oversized frame the same batches are still drawn by the CPU.
        uint maximum = (uint)Math.Min(65535UL * 64, (_drawLimit - _meshStart) / BytesPerMesh);
        _meshCount = count <= maximum ? count : 0;
        bool underused = _bounds.Length > InitialMeshCapacity && _meshCount <= _bounds.Length / 4;
        _smallFrames = underused ? _smallFrames + 1 : 0;
        if (_meshCount <= _bounds.Length && _smallFrames < 120) return;
        _smallFrames = 0;
        uint capacity = Math.Clamp(BitOperations.RoundUpToPowerOf2((uint)_meshCount), InitialMeshCapacity, maximum);
        var bounds = new MeshBounds[capacity];
        var commands = new DrawIndexedIndirectCommand[capacity * 2];
        waitForSlots();
        var previous = _buffers[3];
        var slice = _pool.Allocate(_meshStart + capacity * BytesPerMesh, 16);
        var descriptor = new DescriptorBufferInfo(slice.Buffer, slice.Offset, slice.Size);
        var write = new WriteDescriptorSet
        {
            SType = StructureType.WriteDescriptorSet, DstSet = _set, DstBinding = 3, DescriptorCount = 1,
            DescriptorType = DescriptorType.StorageBuffer, PBufferInfo = &descriptor,
        };
        _vk.UpdateDescriptorSets(_device, 1, &write, 0, null);
        _buffers[3] = slice;
        _pool.Retire(previous, 0);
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
                _bounds[i] = new(box.Center - _world.Origin, word, box.Extents, (uint)batch.FirstInstance);
            }
        }
        Upload(3, MemoryMarshal.AsBytes(_bounds.AsSpan(0, _meshCount)), stage, _meshStart);
        Upload(3, MemoryMarshal.AsBytes(_commands.AsSpan(0, index)), stage, CommandOffset);
    }

    private IndirectMeshes MeshCommands(bool detail) => new(_buffers[3], InputOffset + StreamSize,
        CommandOffset + (detail ? (ulong)sizeof(DrawIndexedIndirectCommand) : 0));
}
