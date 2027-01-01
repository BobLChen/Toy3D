using System.Numerics;
using System.Runtime.InteropServices;
using Silk.NET.Vulkan;
using Toy3D.Assets;
using Toy3D.Core;
using Toy3D.Rendering;
using Toy3D.Vulkan;
using VulkanMemory;
using Access = Silk.NET.Vulkan.AccessFlags2;
using Stage = Silk.NET.Vulkan.PipelineStageFlags2;

namespace Toy3D;

public readonly record struct CanvasStatistics(int Vertices, int Indices, int Draws, int Textures,
    long GeometryUploadBytes, long TextureUploadBytes)
{
    /// <summary>Bytes retained on the host to compare geometry for this frame slot.</summary>
    public int GeometryCacheBytes { get; init; }
}

public sealed unsafe partial class SceneRenderer
{
    private readonly Dictionary<(Format, bool), (Pipeline Pipeline, VulkanShaderLayout Layout)> _canvasPrograms = [];
    private readonly ulong _styleAlignment;
    private ImageTarget? _canvasDepth;
    public CanvasStatistics LastCanvas { get; private set; }
    public long CanvasUploadBytes { get; private set; }

    /// <summary>Check a world-space pointer press against the last rendered camera. One D32 sample, no continuous readback.</summary>
    public bool IsCanvasPointVisible(Vector2 uv, float depth)
    {
        CheckReady();
        if (!(uv.X is >= 0 and < 1 && uv.Y is >= 0 and < 1 && depth is >= 0 and <= 1)) return false;
        if (_canvasDepth is not { } image) return true;
        using var scope = _frames.Profiler.Begin("UI depth pick");
        using var slot = new RenderSlot(_context, false);
        using var buffer = _context.CreateBufferPool(16, BufferUsageFlags.TransferDstBit, BufferAccess.Readback, Strategy);
        var destination = buffer.Allocate(4, 4);
        try
        {
            slot.Begin(0, false);
            var copy = new BufferImageCopy
            {
                BufferOffset = destination.Offset,
                ImageSubresource = new() { AspectMask = ImageAspectFlags.DepthBit, LayerCount = 1 },
                ImageOffset = new((int)(uv.X * image.Extent.Width), (int)(uv.Y * image.Extent.Height), 0),
                ImageExtent = new(1, 1, 1),
            };
            var layout = _coast != null ? ImageLayout.General : ImageLayout.ShaderReadOnlyOptimal;
            TransitionDepth(toCopy: true);
            _vk.CmdCopyImageToBuffer(slot.Command, image.Image, ImageLayout.TransferSrcOptimal, destination.Buffer, 1, &copy);
            TransitionDepth(toCopy: false);
            TraceScene.Barrier(_vk, slot.Command, Stage.CopyBit, Access.TransferWriteBit, Stage.HostBit, Access.HostReadBit);
            slot.Submit(default, default, 1);
            slot.Wait();
            Span<float> sample = stackalloc float[1];
            buffer.Read(destination, MemoryMarshal.AsBytes(sample));
            return depth <= sample[0];

            void TransitionDepth(bool toCopy)
            {
                var stages = Stage.FragmentShaderBit;
                var access = Access.ShaderSampledReadBit;
                if (layout == ImageLayout.General)
                {
                    // The deferred path also uses this image in the G-buffer and compute passes.
                    stages |= Stage.EarlyFragmentTestsBit | Stage.LateFragmentTestsBit | Stage.ComputeShaderBit;
                    access |= Access.DepthStencilAttachmentReadBit | Access.DepthStencilAttachmentWriteBit;
                }
                var barrier = new ImageMemoryBarrier2
                {
                    SType = StructureType.ImageMemoryBarrier2, Image = image.Image, SubresourceRange = image.Range,
                    SrcStageMask = toCopy ? stages : Stage.CopyBit,
                    SrcAccessMask = toCopy ? access : Access.TransferReadBit,
                    DstStageMask = toCopy ? Stage.CopyBit : stages,
                    DstAccessMask = toCopy ? Access.TransferReadBit : access,
                    OldLayout = toCopy ? layout : ImageLayout.TransferSrcOptimal,
                    NewLayout = toCopy ? ImageLayout.TransferSrcOptimal : layout,
                    SrcQueueFamilyIndex = Vk.QueueFamilyIgnored, DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
                };
                var dependency = new DependencyInfo
                {
                    SType = StructureType.DependencyInfo, ImageMemoryBarrierCount = 1, PImageMemoryBarriers = &barrier,
                };
                _vk.CmdPipelineBarrier2(slot.Command, &dependency);
            }
        }
        finally
        {
            buffer.Retire(destination, slot.Submission);
            buffer.Collect(slot.Submission);
        }
    }

    private (Pipeline Pipeline, VulkanShaderLayout Layout) CanvasProgram(AssetManager assets, Format format, bool depth)
    {
        if (_canvasPrograms.TryGetValue((format, depth), out var program)) return program;
        using var shader = assets.BuiltInShader("ui", depth ? ["UI_DEPTH"] : null);
        var layout = new VulkanShaderLayout(_vk, _context.PhysicalDevice, _device, shader.Value.Interface);
        try
        {
            var contract = shader.Value.Interface;
            if (sizeof(CanvasVertex) != 20 || sizeof(CanvasStyle) != 64 ||
                contract.Bindings.Length != (depth ? 4 : 3) ||
                contract.Bindings is not [{ Set: 0, Binding: 0, Count: 1, Type: DescriptorType.CombinedImageSampler },
                    { Set: 0, Binding: 1, Count: 1, Type: DescriptorType.StorageBuffer },
                    { Set: 0, Binding: 2, Count: 1, Type: DescriptorType.CombinedImageSampler }, ..] ||
                depth && contract.Bindings[3] is not { Set: 1, Binding: 0, Count: 1, Type: DescriptorType.CombinedImageSampler } ||
                contract.PushConstants is not [{ Offset: 0, Size: 64, Stages: ShaderStageFlags.VertexBit }] ||
                contract.Vertex.Inputs is not
                    [{ Location: 0, Format: Format.R32G32Sfloat }, { Location: 1, Format: Format.R32G32Sfloat },
                     { Location: 2, Format: Format.R32Uint }])
                throw new InvalidDataException("UI shader layout does not match CanvasVertex and CanvasStyle.");
            var pipeline = VulkanPipeline.Create(_context, shader.Value, format, layout.Pipeline,
                [new(0, 0, Format.R32G32Sfloat, 0), new(1, 0, Format.R32G32Sfloat, 8), new(2, 0, Format.R32Uint, 16)],
                [new(0, (uint)sizeof(CanvasVertex), VertexInputRate.Vertex)], mode: MeshBlend.Premultiplied);
            return _canvasPrograms[(format, depth)] = (pipeline, layout);
        }
        catch { layout.Dispose(); throw; }
    }

    private long UploadPage(RenderSlot slot, CanvasTexture texture)
    {
        var page = slot.Page(texture, _serial);
        var patches = texture.Patches;
        if (page.Uploaded == patches.Length) return 0;
        var target = page.Target;
        var state = page.Uploaded == 0 ? ResourceState.Undefined : ResourceState.Sampled;
        Barrier(slot.Command, target.Image, target.Range, new("UI", state, ResourceState.TransferDestination, 0));
        long uploaded = 0;
        foreach (ref readonly var patch in patches[page.Uploaded..])
        {
            var source = StageUpload(patch.Pixels.Span);
            var copy = new BufferImageCopy
            {
                BufferOffset = source.Offset,
                ImageSubresource = new() { AspectMask = ImageAspectFlags.ColorBit, LayerCount = 1 },
                ImageOffset = new(patch.X, patch.Y, 0),
                ImageExtent = new((uint)patch.Width, (uint)patch.Height, 1),
            };
            _vk.CmdCopyBufferToImage(slot.Command, source.Buffer, target.Image, ImageLayout.TransferDstOptimal, 1, &copy);
            uploaded += patch.Pixels.Length;
        }
        Barrier(slot.Command, target.Image, target.Range, new("UI", ResourceState.TransferDestination, ResourceState.Sampled, 0));
        page.Uploaded = patches.Length;
        return uploaded;
    }

    private void CompositeCanvases(RenderSlot slot, SceneFrame frame, ImageView output, Extent2D extent,
        Format format, ImageTarget? forwardDepth)
    {
        var command = slot.Command;
        var layers = frame.Overlays;
        int vertices = 0, indices = 0, draws = 0;
        long geometryBytes = 0, textureBytes = 0;
        for (int i = 0; i < layers.Count; i++)
        {
            var mesh = layers[i].Mesh;
            vertices += mesh.Vertices.Length;
            indices += mesh.Indices.Length;
            draws += mesh.Batches.Length;
            geometryBytes += slot.WriteCanvas(i, mesh, _uploads, _styleAlignment);
            foreach (ref readonly var batch in mesh.Batches)
            {
                textureBytes += UploadPage(slot, batch.Texture);
                if (batch.Mask != null) textureBytes += UploadPage(slot, batch.Mask);
            }
        }
        slot.CollectCanvasTextures(_serial);
        LastCanvas = new(vertices, indices, draws, slot.CanvasTextures, geometryBytes, textureBytes)
            { GeometryCacheBytes = slot.CanvasCacheBytes };
        CanvasUploadBytes += geometryBytes + textureBytes;
        if (draws == 0) return;
        _canvasDepth = layers.Exists(l => l.DepthTest) ? _coast?.SceneDepth ?? forwardDepth : null;
        if (forwardDepth != null && _canvasDepth != null)
            Barrier(command, forwardDepth.Image, forwardDepth.Range, new("depth", ResourceState.Depth, ResourceState.Sampled, 0));
        else if (_canvasDepth != null)
            TraceScene.Barrier(_vk, command, Stage.EarlyFragmentTestsBit | Stage.LateFragmentTestsBit,
                Access.DepthStencilAttachmentWriteBit, Stage.FragmentShaderBit, Access.ShaderSampledReadBit);

        var color = new RenderingAttachmentInfo
        {
            SType = StructureType.RenderingAttachmentInfo,
            ImageView = output, ImageLayout = ImageLayout.ColorAttachmentOptimal,
            LoadOp = AttachmentLoadOp.Load, StoreOp = AttachmentStoreOp.Store,
        };
        var scissor = new Rect2D(default, extent);
        var info = new RenderingInfo
        {
            SType = StructureType.RenderingInfo, RenderArea = scissor, LayerCount = 1,
            ColorAttachmentCount = 1, PColorAttachments = &color,
        };
        _vk.CmdBeginRendering(command, &info);
        var viewport = new Viewport { Width = extent.Width, Height = extent.Height, MaxDepth = 1 };
        _vk.CmdSetViewport(command, 0, 1, &viewport);
        _vk.CmdSetScissor(command, 0, 1, &scissor);
        var sampler = GetSampler(new(WrapMode.Clamp, WrapMode.Clamp, DisableMips: true));
        for (int i = 0; i < layers.Count; i++)
        {
            var layer = layers[i];
            if (layer.Mesh.Batches.IsEmpty) continue;
            bool test = layer.DepthTest && _canvasDepth != null;
            var (pipeline, layout) = CanvasProgram(frame.Assets, format, test);
            _vk.CmdBindPipeline(command, PipelineBindPoint.Graphics, pipeline);
            slot.BindCanvas(i);
            if (test)
            {
                var nearest = GetSampler(new(WrapMode.Clamp, WrapMode.Clamp, true, true, true, true));
                var scene = slot.Descriptor(layout.Sets[1], _canvasDepth!.View, nearest,
                    _coast != null ? ImageLayout.General : ImageLayout.ShaderReadOnlyOptimal);
                _vk.CmdBindDescriptorSets(command, PipelineBindPoint.Graphics, layout.Pipeline, 1, 1, &scene, 0, null);
            }
            var transform = layer.Transform;
            _vk.CmdPushConstants(command, layout.Pipeline, ShaderStageFlags.VertexBit, 0, 64, &transform);
            foreach (ref readonly var batch in layer.Mesh.Batches)
            {
                var set = slot.CanvasDescriptor(i, layout.Sets[0], batch, sampler);
                _vk.CmdBindDescriptorSets(command, PipelineBindPoint.Graphics, layout.Pipeline, 0, 1, &set, 0, null);
                _vk.CmdDrawIndexed(command, batch.IndexCount, 1, batch.FirstIndex, 0, 0);
            }
        }
        _vk.CmdEndRendering(command);
    }
}
