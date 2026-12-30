using System.Runtime.InteropServices;
using Silk.NET.Vulkan;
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
    private readonly record struct SkinJob(BufferSlice Input, BufferSlice Pose, BufferSlice Output, uint Vertices, uint Bones);
    private readonly List<SkinJob> _skins = [];
    private Pipeline _skinPipeline;
    private PipelineLayout _skinLayout;
    private DescriptorSetLayout _skinSet;

    /// <summary>Compute work and upload bytes for the last submitted scene. Unchanged poses reuse prior output.</summary>
    public SkinningStatistics LastSkinning { get; private set; }

    private void RetireMesh(Mesh mesh)
    {
        _geometry.Retire(mesh.Slice, mesh.LastUse);
        if (mesh.SkinSource.Size != 0) _geometry.Retire(mesh.SkinSource, mesh.LastUse);
    }

    private void QueueSkin(Mesh mesh, SkinInstance skin)
    {
        ulong alignment = Math.Max(16, _styleAlignment);
        long sourceBytes = 0;
        if (mesh.SourceRevision != skin.SourceRevision)
        {
            var input = MemoryMarshal.AsBytes(skin.Input);
            if (mesh.SkinSource.Size == 0)
            {
                var offsets = MemoryMarshal.AsBytes(skin.Offsets);
                var weights = MemoryMarshal.AsBytes(skin.Weights);
                mesh.SkinSource = _geometry.Allocate(checked((ulong)(input.Length + offsets.Length + weights.Length)), alignment);
                _copies.Add((StageUpload(offsets), mesh.SkinSource, (ulong)input.Length));
                _copies.Add((StageUpload(weights), mesh.SkinSource, (ulong)(input.Length + offsets.Length)));
                sourceBytes += offsets.Length + weights.Length;
            }
            _copies.Add((StageUpload(input), mesh.SkinSource, 0));
            mesh.SourceRevision = skin.SourceRevision;
            sourceBytes += input.Length;
        }
        var pose = MemoryMarshal.AsBytes(skin.Palette);
        _skins.Add(new(mesh.SkinSource, StageUpload(pose, alignment), mesh.Slice, (uint)skin.Input.Length,
            (uint)skin.Palette.Length / 2));
        mesh.PoseRevision = skin.PoseRevision;
        LastSkinning = new(_skins.Count, checked(LastSkinning.Vertices + skin.Input.Length),
            LastSkinning.PaletteBytes + pose.Length, LastSkinning.SourceBytes + sourceBytes);
    }

    private void CreateSkinPipeline()
    {
        var bindings = stackalloc DescriptorSetLayoutBinding[3];
        for (uint i = 0; i < 3; i++) bindings[i] = new(i, DescriptorType.StorageBuffer, 1, ShaderStageFlags.ComputeBit);
        var layout = new DescriptorSetLayoutCreateInfo
        {
            SType = StructureType.DescriptorSetLayoutCreateInfo, BindingCount = 3, PBindings = bindings,
        };
        Check(_vk.CreateDescriptorSetLayout(_device, &layout, null, out _skinSet), "vkCreateDescriptorSetLayout");
        var set = _skinSet;
        var range = new PushConstantRange(ShaderStageFlags.ComputeBit, 0, 8);
        var info = new PipelineLayoutCreateInfo
        {
            SType = StructureType.PipelineLayoutCreateInfo, SetLayoutCount = 1, PSetLayouts = &set,
            PushConstantRangeCount = 1, PPushConstantRanges = &range,
        };
        Check(_vk.CreatePipelineLayout(_device, &info, null, out _skinLayout), "vkCreatePipelineLayout");
        _skinPipeline = VulkanPipeline.Compute(_context, _skinLayout, CoastRenderer.Kernel("Skin.comp"));
    }

    private void DispatchSkins(RenderSlot slot)
    {
        if (_skinPipeline.Handle == 0) CreateSkinPipeline();
        var cmd = slot.Command;
        // The previous draw and compute pass may still be in flight on the graphics queue.
        TraceScene.Barrier(_vk, cmd, Stage.CopyBit | Stage.VertexInputBit | Stage.ComputeShaderBit,
            Access.TransferWriteBit | Access.VertexAttributeReadBit | Access.ShaderStorageWriteBit,
            Stage.ComputeShaderBit, Access.ShaderStorageReadBit | Access.ShaderStorageWriteBit);
        _vk.CmdBindPipeline(cmd, PipelineBindPoint.Compute, _skinPipeline);
        var buffers = stackalloc DescriptorBufferInfo[3];
        var writes = stackalloc WriteDescriptorSet[3];
        var constants = stackalloc uint[2];
        foreach (var job in _skins)
        {
            var set = slot.AllocateDescriptor(_skinSet);
            buffers[0] = new(job.Input.Buffer, job.Input.Offset, job.Input.Size);
            buffers[1] = new(job.Pose.Buffer, job.Pose.Offset, job.Pose.Size);
            buffers[2] = new(job.Output.Buffer, job.Output.Offset, job.Vertices * 32UL);
            for (uint i = 0; i < 3; i++)
                writes[i] = new()
                {
                    SType = StructureType.WriteDescriptorSet, DstSet = set, DstBinding = i, DescriptorCount = 1,
                    DescriptorType = DescriptorType.StorageBuffer, PBufferInfo = &buffers[i],
                };
            _vk.UpdateDescriptorSets(_device, 3, writes, 0, null);
            _vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Compute, _skinLayout, 0, 1, &set, 0, null);
            constants[0] = job.Vertices;
            constants[1] = job.Bones;
            _vk.CmdPushConstants(cmd, _skinLayout, ShaderStageFlags.ComputeBit, 0, 8, constants);
            _vk.CmdDispatch(cmd, (job.Vertices + 63) / 64, 1, 1);
        }
        TraceScene.Barrier(_vk, cmd, Stage.ComputeShaderBit, Access.ShaderStorageWriteBit,
            Stage.VertexInputBit, Access.VertexAttributeReadBit);
    }

    private void ReleaseSkinPipeline()
    {
        if (_skinPipeline.Handle != 0) _vk.DestroyPipeline(_device, _skinPipeline, null);
        if (_skinLayout.Handle != 0) _vk.DestroyPipelineLayout(_device, _skinLayout, null);
        if (_skinSet.Handle != 0) _vk.DestroyDescriptorSetLayout(_device, _skinSet, null);
    }
}
