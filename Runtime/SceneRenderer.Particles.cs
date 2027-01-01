using System.Numerics;
using System.Runtime.InteropServices;
using Silk.NET.Vulkan;
using Toy3D.Rendering;
using Toy3D.Scenes;
using Toy3D.Vulkan;
using VulkanMemory;
using Access = Silk.NET.Vulkan.AccessFlags2;
using Stage = Silk.NET.Vulkan.PipelineStageFlags2;

namespace Toy3D;

public readonly record struct ParticleStatistics(int Dispatches, int Slots, int Steps, long UploadedBytes, ulong DeviceBytes);

public sealed unsafe partial class SceneRenderer
{
    // VkDrawIndexedIndirectCommand + VkDispatchIndirectCommand, then packed InstanceData.
    private const ulong ParticleDispatchOffset = 20;
    private const ulong ParticleCommandSize = 32;
    private const ulong ParticleStateSize = 96;
    private sealed class ParticleBuffers(BufferSlice state)
    {
        public BufferSlice State = state;
        public readonly List<BufferSlice> Outputs = [];
        public long Sequence;
        public int Used, Slots;
        public ulong LastUse;
    }

    private readonly record struct ParticleJob(BufferSlice Input, BufferSlice State, BufferSlice Output, uint Slots, bool Repeat);
    private readonly Dictionary<ParticleStream, ParticleBuffers> _emitters = [];
    private readonly List<ParticleJob> _particleJobs = [];
    private readonly List<(BufferSlice From, BufferSlice To, ulong Bytes)> _particleCopies = [];
    private byte[] _particleUpload = [];
    private Pipeline _particlePipeline;

    /// <summary>Dispatches counts submitted commands including indirect compaction.
    /// Slots are the high-water mark. Live counts stay on the device.</summary>
    public ParticleStatistics LastParticles { get; private set; }
    internal BufferSlice ParticleOutput(int index) => _particleJobs[index].Output;
    internal BufferSlice ParticleState(int index) => _particleJobs[index].State;

    private void TrimParticles(bool all)
    {
        foreach (var (stream, buffers) in _emitters)
        {
            if (all || buffers.LastUse != _serial)
            {
                _emitters.Remove(stream);
                _geometry.Retire(buffers.State, buffers.LastUse);
                buffers.Used = 0;
            }
            while (buffers.Outputs.Count > buffers.Used)
            {
                _geometry.Retire(buffers.Outputs[^1], buffers.LastUse);
                buffers.Outputs.RemoveAt(buffers.Outputs.Count - 1);
            }
        }
    }

    // Only finished 2048-slot blocks can precede another group.
    private static ulong BlockBytes(ulong slots) => 4 * ((slots - 1) / 2048);

    private void QueueParticles(SceneFrame.ParticleBatch batch)
    {
        var stream = batch.Stream;
        var emitter = stream.Emitter;
        ulong alignment = Math.Max(16, _styleAlignment);
        // The shader wraps births at the configured capacity, but only addresses
        // the initialized prefix. Round that prefix up to amortize growth.
        ulong reserve = Math.Min((uint)stream.Capacity, BitOperations.RoundUpToPowerOf2((uint)stream.Slots));
        ulong stateSize = reserve * ParticleStateSize;
        // One 64-bit live mask per workgroup. A single group compacts in shared memory.
        ulong maskBytes = reserve > 64 ? 8 * ((reserve + 63) / 64) : 0;
        ulong outputSize = ParticleCommandSize + reserve * (ulong)sizeof(InstanceData) + maskBytes + BlockBytes(reserve);
        if (!_emitters.TryGetValue(stream, out var buffers))
        {
            buffers = new(_geometry.Allocate(stateSize, alignment));
            _emitters.Add(stream, buffers);
        }
        // A new camera or a renderer returning after a long pause can only replay the retained steps.
        long start = Math.Max(buffers.Sequence, stream.Sequence - ParticleStream.History);
        int steps = (int)(stream.Sequence - start);
        int previous = start == buffers.Sequence ? buffers.Slots : 0;
        if (buffers.State.Size < stateSize)
        {
            var old = buffers.State;
            buffers.State = _geometry.Allocate(stateSize, alignment);
            if (previous > 0)
                _particleCopies.Add((old, buffers.State, (ulong)previous * ParticleStateSize));
            // A migration reads the old range on this submission, even if its
            // original simulation has already completed.
            _geometry.Retire(old, previous > 0 ? _serial : buffers.LastUse);
        }

        bool repeat = buffers.LastUse == _serial;
        if (!repeat) buffers.Used = 0;
        if (buffers.Outputs.Count == buffers.Used)
            buffers.Outputs.Add(_geometry.Allocate(outputSize, alignment));
        else if (buffers.Outputs[buffers.Used].Size < outputSize)
        {
            // Each material writes fresh draw data, so only the state needs a copy.
            var old = buffers.Outputs[buffers.Used];
            buffers.Outputs[buffers.Used] = _geometry.Allocate(outputSize, alignment);
            _geometry.Retire(old, buffers.LastUse);
        }
        var output = buffers.Outputs[buffers.Used++];
        buffers.LastUse = _serial;

        var program = MemoryMarshal.AsBytes(stream.Program.AsSpan());
        int bytes = 128 + program.Length + steps * sizeof(ParticleStream.Step);
        if (_particleUpload.Length < bytes) Array.Resize(ref _particleUpload, (int)BitOperations.RoundUpToPowerOf2((uint)bytes));
        var input = _particleUpload.AsSpan(0, bytes);
        var header = MemoryMarshal.Cast<byte, uint>(input[..32]);
        header[0] = (uint)stream.Capacity;
        header[1] = (uint)stream.Slots;
        header[2] = (uint)previous;
        header[3] = (uint)steps;
        header[4] = (uint)stream.SpawnCount;
        header[5] = (uint)(stream.Program.Length - stream.SpawnCount);
        header[6] = (uint)batch.Part.FirstIndex;
        header[7] = (uint)batch.Part.IndexCount;
        var data = MemoryMarshal.Cast<byte, Vector4>(input[32..128]);
        data[0] = emitter.StartColor;
        data[1] = emitter.EndColor;
        data[2] = new(emitter.StartSize, emitter.EndSize, 0, 0);
        data[3] = batch.Material.Tint;
        data[4] = new(batch.Material.Tiling, batch.Material.Surface.X, batch.Material.Surface.Y);
        data[5] = new(batch.Material.Emission, batch.Material.Dissolve);
        program.CopyTo(input[128..]);
        var events = MemoryMarshal.Cast<byte, ParticleStream.Step>(input[(128 + program.Length)..]);
        for (int i = 0; i < steps; i++) events[i] = stream.At(start + i);

        _particleJobs.Add(new(StageUpload(input, alignment), buffers.State, output, (uint)stream.Slots, repeat));
        buffers.Sequence = stream.Sequence;
        buffers.Slots = stream.Slots;
        LastParticles = new(LastParticles.Dispatches + (stream.Slots > 64 ? 2 : 1),
            LastParticles.Slots + (repeat ? 0 : stream.Slots), LastParticles.Steps + steps, LastParticles.UploadedBytes + bytes,
            LastParticles.DeviceBytes + (repeat ? 0 : buffers.State.Size) + output.Size);
    }

    private void DispatchParticles(RenderSlot slot)
    {
        if (_meshComputeLayout.Handle == 0) CreateMeshLayout();
        if (_particlePipeline.Handle == 0)
            _particlePipeline = VulkanPipeline.Compute(_context, _meshComputeLayout, CoastRenderer.Kernel("ParticleGraph.comp"));
        var cmd = slot.Command;
        const Access storage = Access.ShaderStorageReadBit | Access.ShaderStorageWriteBit;
        TraceScene.Barrier(_vk, cmd, Stage.AllCommandsBit, Access.MemoryReadBit | Access.MemoryWriteBit,
            Stage.AllTransferBit | Stage.ComputeShaderBit, Access.TransferReadBit | Access.TransferWriteBit | storage);
        foreach (var (from, to, bytes) in _particleCopies)
        {
            var copy = new BufferCopy(from.Offset, to.Offset, bytes);
            _vk.CmdCopyBuffer(cmd, from.Buffer, to.Buffer, 1, &copy);
        }
        bool transferred = _particleCopies.Count != 0;
        foreach (var job in _particleJobs)
        {
            if (job.Slots <= 64) continue;
            _vk.CmdFillBuffer(cmd, job.Output.Buffer, job.Output.Offset + ParticleDispatchOffset, 4, 0);
            ulong bytes = BlockBytes(job.Slots);
            if (bytes != 0)
                _vk.CmdFillBuffer(cmd, job.Output.Buffer, job.Output.Offset + job.Output.Size - bytes, bytes, 0);
            transferred = true;
        }
        if (transferred)
            TraceScene.Barrier(_vk, cmd, Stage.AllTransferBit, Access.TransferWriteBit,
                Stage.ComputeShaderBit | Stage.DrawIndirectBit, storage | Access.IndirectCommandReadBit);
        _vk.CmdBindPipeline(cmd, PipelineBindPoint.Compute, _particlePipeline);
        var constants = stackalloc uint[2];
        foreach (var job in _particleJobs)
        {
            // Additional submeshes share the first dispatch's simulation state.
            if (job.Repeat) TraceScene.Barrier(_vk, cmd, Stage.ComputeShaderBit, storage, Stage.ComputeShaderBit, storage);
            BindMeshCompute(slot, job.Input, job.State, job.Output, job.Output.Size);
            uint groups = (job.Slots + 63) / 64;
            constants[0] = 0;
            constants[1] = (uint)((job.Output.Size - BlockBytes(job.Slots)) / 4);
            _vk.CmdPushConstants(cmd, _meshComputeLayout, ShaderStageFlags.ComputeBit, 0, 8, constants);
            _vk.CmdDispatch(cmd, groups, 1, 1);
            if (groups == 1) continue;
            TraceScene.Barrier(_vk, cmd, Stage.ComputeShaderBit, Access.ShaderStorageWriteBit,
                Stage.ComputeShaderBit | Stage.DrawIndirectBit, storage | Access.IndirectCommandReadBit);
            constants[0] = 1;
            _vk.CmdPushConstants(cmd, _meshComputeLayout, ShaderStageFlags.ComputeBit, 0, 8, constants);
            // The first pass leaves groupCountX at zero when all slots are visible.
            _vk.CmdDispatchIndirect(cmd, job.Output.Buffer, job.Output.Offset + ParticleDispatchOffset);
        }
        TraceScene.Barrier(_vk, cmd, Stage.ComputeShaderBit, Access.ShaderStorageWriteBit,
            Stage.DrawIndirectBit | Stage.VertexInputBit, Access.IndirectCommandReadBit | Access.VertexAttributeReadBit);
    }
}
