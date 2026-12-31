using Silk.NET.Vulkan;
using Toy3D.Rendering;
using Toy3D.Vulkan;
using Access = Silk.NET.Vulkan.AccessFlags2;
using Stage = Silk.NET.Vulkan.PipelineStageFlags2;
using Buffer = Silk.NET.Vulkan.Buffer;

namespace Toy3D;

public sealed unsafe partial class SceneRenderer
{
    private void VertexBarrier(CommandBuffer command)
    {
        var barrier = new MemoryBarrier2
        {
            SType = StructureType.MemoryBarrier2,
            SrcStageMask = Stage.CopyBit, SrcAccessMask = Access.TransferWriteBit,
            DstStageMask = Stage.VertexInputBit, DstAccessMask = Access.IndexReadBit | Access.VertexAttributeReadBit,
        };
        var dependency = new DependencyInfo
        {
            SType = StructureType.DependencyInfo, MemoryBarrierCount = 1, PMemoryBarriers = &barrier,
        };
        _vk.CmdPipelineBarrier2(command, &dependency);
    }

    private void Barrier(CommandBuffer command, Image image, ImageSubresourceRange range, Transition transition,
        bool output = false)
    {
        var (before, source, current) = AccessFor(transition.From);
        var (after, target, next) = AccessFor(transition.To);
        var barrier = new ImageMemoryBarrier2
        {
            SType = StructureType.ImageMemoryBarrier2, Image = image, SubresourceRange = range,
            SrcStageMask = before, SrcAccessMask = source, DstStageMask = after, DstAccessMask = target,
            OldLayout = current, NewLayout = next,
            SrcQueueFamilyIndex = Vk.QueueFamilyIgnored, DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
        };
        if (output && transition.To == ResourceState.Color && _shared is { Submitted: true })
        {
            barrier.SrcQueueFamilyIndex = Vk.QueueFamilyExternal;
            barrier.DstQueueFamilyIndex = _context.GraphicsFamily;
        }
        if (transition.To == ResourceState.External)
        {
            barrier.SrcQueueFamilyIndex = _context.GraphicsFamily;
            barrier.DstQueueFamilyIndex = Vk.QueueFamilyExternal;
        }
        var dependency = new DependencyInfo
        {
            SType = StructureType.DependencyInfo, ImageMemoryBarrierCount = 1, PImageMemoryBarriers = &barrier,
        };
        _vk.CmdPipelineBarrier2(command, &dependency);

        static (Stage, Access, ImageLayout) AccessFor(ResourceState state) => state switch
        {
            ResourceState.Undefined => (Stage.None, Access.None, ImageLayout.Undefined),
            ResourceState.TransferDestination => (Stage.CopyBit, Access.TransferWriteBit, ImageLayout.TransferDstOptimal),
            ResourceState.Sampled => (Stage.FragmentShaderBit, Access.ShaderSampledReadBit, ImageLayout.ShaderReadOnlyOptimal),
            ResourceState.Color => (Stage.ColorAttachmentOutputBit, Access.ColorAttachmentWriteBit, ImageLayout.ColorAttachmentOptimal),
            ResourceState.ColorLoad => (Stage.ColorAttachmentOutputBit, Access.ColorAttachmentReadBit | Access.ColorAttachmentWriteBit,
                ImageLayout.ColorAttachmentOptimal),
            ResourceState.Depth => (Stage.EarlyFragmentTestsBit | Stage.LateFragmentTestsBit,
                Access.DepthStencilAttachmentReadBit | Access.DepthStencilAttachmentWriteBit, ImageLayout.DepthStencilAttachmentOptimal),
            ResourceState.Present => (Stage.None, Access.None, ImageLayout.PresentSrcKhr),
            ResourceState.External => (Stage.None, Access.None, ImageLayout.TransferSrcOptimal),
            ResourceState.TransferSource => (Stage.CopyBit, Access.TransferReadBit, ImageLayout.TransferSrcOptimal),
            _ => throw new InvalidOperationException("Unexpected image state."),
        };
    }

    private void Forward(RenderSlot slot, SceneFrame frame, ImageView view, ImageView depthView, Extent2D extent)
    {
        var command = slot.Command;
        var clear = frame.ClearColor;
        var color = new RenderingAttachmentInfo
        {
            SType = StructureType.RenderingAttachmentInfo,
            ImageView = view, ImageLayout = ImageLayout.ColorAttachmentOptimal,
            LoadOp = AttachmentLoadOp.Clear, StoreOp = AttachmentStoreOp.Store,
            ClearValue = new ClearValue { Color = new(clear.X, clear.Y, clear.Z, clear.W) },
        };
        var depth = new RenderingAttachmentInfo
        {
            SType = StructureType.RenderingAttachmentInfo,
            ImageView = depthView, ImageLayout = ImageLayout.DepthStencilAttachmentOptimal,
            LoadOp = AttachmentLoadOp.Clear,
            StoreOp = frame.Overlays.Exists(l => l.DepthTest) ? AttachmentStoreOp.Store : AttachmentStoreOp.DontCare,
            ClearValue = new ClearValue { DepthStencil = new(1, 0) },
        };
        var scissor = new Rect2D { Extent = extent };
        var rendering = new RenderingInfo
        {
            SType = StructureType.RenderingInfo, RenderArea = scissor, LayerCount = 1,
            ColorAttachmentCount = 1, PColorAttachments = &color, PDepthAttachment = &depth,
        };
        _vk.CmdBeginRendering(command, &rendering);
        var viewport = new Viewport { Width = extent.Width, Height = extent.Height, MaxDepth = 1 };
        _vk.CmdSetViewport(command, 0, 1, &viewport);
        _vk.CmdSetScissor(command, 0, 1, &scissor);

        var constants = frame.Scene;
        Pipeline bound = default;
        for (int i = 0; i < frame.Batches.Count; i++)
        {
            var batch = frame.Batches[i];
            var program = _programs[i].GetAwaiter().GetResult();
            if (bound.Handle != program.Pipeline.Handle)
            {
                bound = program.Pipeline;
                _vk.CmdBindPipeline(command, PipelineBindPoint.Graphics, bound);
                var push = new PushConstantsInfo
                {
                    SType = StructureType.PushConstantsInfo, Layout = program.Layout.Pipeline,
                    StageFlags = ShaderStageFlags.VertexBit, Size = (uint)sizeof(SceneData), PValues = &constants,
                };
                _vk.CmdPushConstants2(command, &push);
            }
            DrawMesh(slot, batch, program.Layout.Pipeline, program.Layout.Sets[0], 0);
        }
        _vk.CmdEndRendering(command);
    }

    private void DrawCoastObjects(RenderSlot slot, DrawBatch batch, PipelineLayout layout, DescriptorSetLayout material,
        CoastRenderer.IndirectMeshes indirect, int index) => DrawMesh(slot, batch, layout, material, 1, indirect, index);

    private void DrawMesh(RenderSlot slot, DrawBatch batch, PipelineLayout layout, DescriptorSetLayout material, uint setIndex,
        CoastRenderer.IndirectMeshes indirect = default, int batchIndex = 0)
    {
        var command = slot.Command;
        var streams = new NativePair<Buffer> { Second = slot.Instances.Buffer };
        var offsets = new NativePair<ulong> { Second = slot.Instances.Offset };
        var set = slot.Descriptor(material, batch.Texture, batch.Sampler,
            _textures[batch.Texture].Target.View, GetSampler(batch.Sampler));
        _vk.CmdBindDescriptorSets(command, PipelineBindPoint.Graphics, layout, setIndex, 1, &set, 0, null);
        var mesh = _meshes[batch.Mesh];
        streams.First = mesh.Slice.Buffer;
        offsets.First = mesh.Slice.Offset;
        var gpu = indirect.Slice;
        if (batch.ParticleBatch != 0)
        {
            gpu = _particleJobs[batch.ParticleBatch - 1].Output;
            streams.Second = gpu.Buffer;
            offsets.Second = gpu.Offset + ParticleCommandSize;
        }
        else if (gpu.Size != 0)
        {
            // Bind the batch range directly so firstInstance remains zero even on the minimum profile.
            streams.Second = gpu.Buffer;
            offsets.Second = gpu.Offset + indirect.Vertices + (ulong)batch.FirstInstance * (ulong)sizeof(InstanceData);
        }
        _vk.CmdBindVertexBuffers(command, 0, 2, &streams.First, &offsets.First);
        _vk.CmdBindIndexBuffer(command, mesh.Slice.Buffer, mesh.Slice.Offset + mesh.IndexOffset, IndexType.Uint32);
        if (gpu.Size != 0)
        {
            uint stride = (uint)sizeof(DrawIndexedIndirectCommand);
            ulong offset = batch.ParticleBatch != 0 ? gpu.Offset : gpu.Offset + indirect.Commands + 2UL * (uint)batchIndex * stride;
            _vk.CmdDrawIndexedIndirect(command, gpu.Buffer, offset, 1, stride);
            return;
        }
        var part = batch.Mesh.Parts[batch.Part];
        uint count = (uint)(batch.AllParts ? batch.Mesh.Indices.Length : part.IndexCount);
        uint first = batch.AllParts ? 0 : (uint)part.FirstIndex;
        _vk.CmdDrawIndexed(command, count, (uint)batch.Count, first, 0, (uint)batch.FirstInstance);
    }
}
