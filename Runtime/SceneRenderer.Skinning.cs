using System.Numerics;
using System.Runtime.InteropServices;
using Silk.NET.Vulkan;
using Toy3D.Assets;
using Toy3D.Scenes;
using Toy3D.Vulkan;
using VulkanMemory;
using Access = Silk.NET.Vulkan.AccessFlags2;
using Stage = Silk.NET.Vulkan.PipelineStageFlags2;
using static Toy3D.Vulkan.VulkanApi;

namespace Toy3D;

public readonly record struct SkinningStatistics(int Dispatches, int Vertices, long PaletteBytes, long SourceBytes);

public sealed unsafe partial class SceneRenderer
{
    private sealed class SkinInput(ReadOnlyMemory<Vertex> key, BufferSlice slice)
    {
        public readonly ReadOnlyMemory<Vertex> Key = key;
        public readonly BufferSlice Slice = slice;
        public int Owners;
        public ulong Revision, LastUse;
    }

    // ReadOnlyMemory compares the backing array and range, never the mutable vertex contents.
    private readonly Dictionary<ReadOnlyMemory<Vertex>, SkinInput> _skinInputs = [];
    internal int ResidentSkinInputs => _skinInputs.Count;
    private readonly List<SkinInput> _replacedInputs = [];

    private sealed class InfluenceBuffer(SkinDeformer key, BufferSlice slice)
    {
        public readonly SkinDeformer Key = key;
        public readonly BufferSlice Slice = slice;
        public int Owners;
        public ulong LastUse;
        public int LastJob;
    }

    private readonly Dictionary<SkinDeformer, InfluenceBuffer> _influences = new(ReferenceEqualityComparer.Instance);
    internal int ResidentInfluenceBuffers => _influences.Count;

    private readonly record struct SkinJob(BufferSlice Input, BufferSlice Pose, BufferSlice Output, BufferSlice Weights,
        uint Vertices, uint Bones, ReadOnlyMemory<Matrix4x4> Palette);
    private readonly List<SkinJob> _skins = [];
    private Pipeline _skinPipeline;
    private PipelineLayout _meshComputeLayout;
    private DescriptorSetLayout _meshComputeSet;

    /// <summary>Compute work and upload bytes for the last submitted scene. Unchanged poses reuse prior output.</summary>
    public SkinningStatistics LastSkinning { get; private set; }

    private void RetireMesh(Mesh mesh)
    {
        _geometry.Retire(mesh.Slice, mesh.LastUse);
        if (mesh.SkinSource != null) ReleaseInput(mesh.SkinSource);
        if (mesh.Influences is { } shared && --shared.Owners == 0)
        {
            _influences.Remove(shared.Key);
            _geometry.Retire(shared.Slice, shared.LastUse);
        }
    }

    private void ReleaseInput(SkinInput input)
    {
        if (--input.Owners != 0) return;
        _skinInputs.Remove(input.Key);
        _geometry.Retire(input.Slice, input.LastUse);
    }

    private BufferSlice PrepareInput(Mesh mesh, SkinInstance skin, ulong alignment, ref long sourceBytes)
    {
        var vertices = skin.InputMemory;
        var input = mesh.SkinSource;
        if (input == null || !input.Key.Equals(vertices))
        {
            // The first nonzero morph moves just this actor off the shared bind pose.
            if (!_skinInputs.TryGetValue(vertices, out var next))
            {
                ulong size = (ulong)MemoryMarshal.AsBytes(vertices.Span).Length;
                next = new(vertices, _geometry.Allocate(size, alignment));
                _skinInputs.Add(vertices, next);
            }
            // A later batch can still acquire the original pose during the same submission.
            if (input != null) _replacedInputs.Add(input);
            mesh.SkinSource = input = next;
            input.Owners++;
        }
        if (input.Revision != skin.SourceRevision)
        {
            var bytes = MemoryMarshal.AsBytes(vertices.Span);
            _copies.Add((StageUpload(bytes), input.Slice, 0));
            input.Revision = skin.SourceRevision;
            sourceBytes += bytes.Length;
        }
        input.LastUse = _serial;
        return input.Slice;
    }

    private InfluenceBuffer AcquireInfluences(SkinInstance skin, ulong alignment, ref long sourceBytes)
    {
        if (!_influences.TryGetValue(skin.Influences, out var shared))
        {
            var offsets = MemoryMarshal.AsBytes(skin.Offsets);
            var weights = MemoryMarshal.AsBytes(skin.Weights);
            var indices = StageUpload(offsets);
            var pairs = StageUpload(weights);
            var slice = _geometry.Allocate(checked((ulong)offsets.Length + (ulong)weights.Length), alignment);
            shared = new(skin.Influences, slice);
            _influences.Add(shared.Key, shared);
            _copies.Add((indices, slice, 0));
            _copies.Add((pairs, slice, (ulong)offsets.Length));
            sourceBytes += (long)slice.Size;
        }
        shared.Owners++;
        return shared;
    }

    private void QueueSkin(Mesh mesh, SkinInstance skin)
    {
        ulong alignment = Math.Max(16, _styleAlignment);
        long sourceBytes = 0;
        var influences = mesh.Influences ??= AcquireInfluences(skin, alignment, ref sourceBytes);
        var input = PrepareInput(mesh, skin, alignment, ref sourceBytes);
        // Frame preparation sees immutable palettes. Shared weights alone do not
        // imply equal transforms, and an upload slice cannot cross submissions.
        var pose = MemoryMarshal.AsBytes(skin.Palette);
        BufferSlice upload;
        long poseBytes = 0;
        if (influences.LastUse == _serial &&
            MemoryMarshal.AsBytes(_skins[influences.LastJob].Palette.Span).SequenceEqual(pose))
            upload = _skins[influences.LastJob].Pose;
        else
        {
            upload = StageUpload(pose, alignment);
            poseBytes = pose.Length;
        }
        influences.LastUse = _serial;
        influences.LastJob = _skins.Count;
        _skins.Add(new(input, upload, mesh.Slice, influences.Slice, (uint)skin.Input.Length,
            (uint)skin.Palette.Length / 2, skin.PaletteMemory));
        mesh.PoseRevision = skin.PoseRevision;
        LastSkinning = new(_skins.Count, checked(LastSkinning.Vertices + skin.Input.Length),
            LastSkinning.PaletteBytes + poseBytes, LastSkinning.SourceBytes + sourceBytes);
    }

    private void CreateMeshLayout()
    {
        var bindings = stackalloc DescriptorSetLayoutBinding[RenderSlot.MeshStorageBindings];
        for (uint i = 0; i < RenderSlot.MeshStorageBindings; i++) bindings[i] = new(i, DescriptorType.StorageBuffer, 1, ShaderStageFlags.ComputeBit);
        var layout = new DescriptorSetLayoutCreateInfo
        {
            SType = StructureType.DescriptorSetLayoutCreateInfo, BindingCount = RenderSlot.MeshStorageBindings, PBindings = bindings,
        };
        Check(_vk.CreateDescriptorSetLayout(_device, &layout, null, out _meshComputeSet), "vkCreateDescriptorSetLayout");
        var set = _meshComputeSet;
        var range = new PushConstantRange(ShaderStageFlags.ComputeBit, 0, 8);
        var info = new PipelineLayoutCreateInfo
        {
            SType = StructureType.PipelineLayoutCreateInfo, SetLayoutCount = 1, PSetLayouts = &set,
            PushConstantRangeCount = 1, PPushConstantRanges = &range,
        };
        Check(_vk.CreatePipelineLayout(_device, &info, null, out _meshComputeLayout), "vkCreatePipelineLayout");
    }

    private void BindMeshCompute(RenderSlot slot, BufferSlice first, BufferSlice second, BufferSlice output, ulong outputBytes,
        BufferSlice influences = default)
    {
        var cmd = slot.Command;
        var buffers = stackalloc DescriptorBufferInfo[RenderSlot.MeshStorageBindings];
        var writes = stackalloc WriteDescriptorSet[RenderSlot.MeshStorageBindings];
        var set = slot.AllocateDescriptor(_meshComputeSet);
        buffers[0] = new(first.Buffer, first.Offset, first.Size);
        buffers[1] = new(second.Buffer, second.Offset, second.Size);
        buffers[2] = new(output.Buffer, output.Offset, outputBytes);
        // Particle kernels use only the first three bindings of the shared layout.
        buffers[3] = influences.Size == 0 ? buffers[0] : new(influences.Buffer, influences.Offset, influences.Size);
        for (uint i = 0; i < RenderSlot.MeshStorageBindings; i++)
            writes[i] = new()
            {
                SType = StructureType.WriteDescriptorSet, DstSet = set, DstBinding = i, DescriptorCount = 1,
                DescriptorType = DescriptorType.StorageBuffer, PBufferInfo = &buffers[i],
            };
        _vk.UpdateDescriptorSets(_device, RenderSlot.MeshStorageBindings, writes, 0, null);
        _vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Compute, _meshComputeLayout, 0, 1, &set, 0, null);
    }

    private void DispatchSkins(RenderSlot slot)
    {
        if (_meshComputeLayout.Handle == 0) CreateMeshLayout();
        if (_skinPipeline.Handle == 0)
            _skinPipeline = VulkanPipeline.Compute(_context, _meshComputeLayout, CoastRenderer.Kernel("Skin.comp"));
        var cmd = slot.Command;
        // The previous draw and compute pass may still be in flight on the graphics queue.
        TraceScene.Barrier(_vk, cmd, Stage.CopyBit | Stage.VertexInputBit | Stage.ComputeShaderBit,
            Access.TransferWriteBit | Access.VertexAttributeReadBit | Access.ShaderStorageWriteBit,
            Stage.ComputeShaderBit, Access.ShaderStorageReadBit | Access.ShaderStorageWriteBit);
        _vk.CmdBindPipeline(cmd, PipelineBindPoint.Compute, _skinPipeline);
        var constants = stackalloc uint[2];
        foreach (var job in _skins)
        {
            BindMeshCompute(slot, job.Input, job.Pose, job.Output, job.Vertices * 32UL, job.Weights);
            constants[0] = job.Vertices;
            constants[1] = job.Bones;
            _vk.CmdPushConstants(cmd, _meshComputeLayout, ShaderStageFlags.ComputeBit, 0, 8, constants);
            _vk.CmdDispatch(cmd, (job.Vertices + 63) / 64, 1, 1);
        }
        TraceScene.Barrier(_vk, cmd, Stage.ComputeShaderBit, Access.ShaderStorageWriteBit,
            Stage.VertexInputBit, Access.VertexAttributeReadBit);
    }

    private void ReleaseMeshKernels()
    {
        if (_skinPipeline.Handle != 0) _vk.DestroyPipeline(_device, _skinPipeline, null);
        if (_particlePipeline.Handle != 0) _vk.DestroyPipeline(_device, _particlePipeline, null);
        if (_meshComputeLayout.Handle != 0) _vk.DestroyPipelineLayout(_device, _meshComputeLayout, null);
        if (_meshComputeSet.Handle != 0) _vk.DestroyDescriptorSetLayout(_device, _meshComputeSet, null);
    }
}
