using System.Numerics;
using System.Runtime.InteropServices;
using Silk.NET.Vulkan;
using Toy3D.Assets;
using Toy3D.Rendering;
using Toy3D.Vulkan;
using VulkanMemory;
using Access = Silk.NET.Vulkan.AccessFlags2;
using Stage = Silk.NET.Vulkan.PipelineStageFlags2;

namespace Toy3D;

public sealed unsafe partial class SceneRenderer
{
    private readonly Dictionary<(Format, bool), (Pipeline Pipeline, VulkanShaderLayout Layout)> _canvasPrograms = [];
    private ImageTarget? _canvasDepth;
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
            TransitionDepth(layout, ImageLayout.TransferSrcOptimal);
            _vk.CmdCopyImageToBuffer(slot.Command, image.Image, ImageLayout.TransferSrcOptimal, destination.Buffer, 1, &copy);
            TransitionDepth(ImageLayout.TransferSrcOptimal, layout);
            TraceScene.Barrier(_vk, slot.Command, Stage.CopyBit, Access.TransferWriteBit, Stage.HostBit, Access.HostReadBit);
            slot.Submit(default, default, 1);
            slot.Wait();
            Span<float> sample = stackalloc float[1];
            buffer.Read(destination, MemoryMarshal.AsBytes(sample));
            return depth <= sample[0];

            void TransitionDepth(ImageLayout from, ImageLayout to)
            {
                var barrier = new ImageMemoryBarrier2
                {
                    SType = StructureType.ImageMemoryBarrier2, Image = image.Image, SubresourceRange = image.Range,
                    SrcStageMask = Stage.AllCommandsBit, SrcAccessMask = Access.MemoryReadBit | Access.MemoryWriteBit,
                    DstStageMask = Stage.AllCommandsBit, DstAccessMask = Access.MemoryReadBit | Access.MemoryWriteBit,
                    OldLayout = from, NewLayout = to,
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
            var pipeline = VulkanPipeline.CreateGenerated(_context, shader.Value, [format], layout.Pipeline,
                Format.Undefined, mode: MeshBlend.Premultiplied);
            return _canvasPrograms[(format, depth)] = (pipeline, layout);
        }
        catch { layout.Dispose(); throw; }
    }

    private void CompositeCanvases(RenderSlot slot, SceneFrame frame, ImageView output, Extent2D extent,
        Format format, ImageTarget? forwardDepth)
    {
        using var scope = _frames.Profiler.Begin("UI");
        var command = slot.Command;
        var layers = frame.Overlays;
        for (int i = 0; i < layers.Count; i++)
        {
            var bitmap = layers[i].Bitmap;
            var texture = slot.Canvas(i, new((uint)bitmap.Width, (uint)bitmap.Height));
            if (texture.Version == bitmap.Version) continue;
            var target = texture.Target;
            var source = StageUpload(bitmap.Pixels.Span);
            var copy = new BufferImageCopy
            {
                BufferOffset = source.Offset,
                ImageSubresource = new() { AspectMask = ImageAspectFlags.ColorBit, LayerCount = 1 },
                ImageExtent = new(target.Extent.Width, target.Extent.Height, 1),
            };
            Barrier(command, target.Image, target.Range, new("UI", ResourceState.Undefined, ResourceState.TransferDestination, i));
            _vk.CmdCopyBufferToImage(command, source.Buffer, target.Image, ImageLayout.TransferDstOptimal, 1, &copy);
            Barrier(command, target.Image, target.Range, new("UI", ResourceState.TransferDestination, ResourceState.Sampled, i));
            texture.Version = bitmap.Version;
            CanvasUploadBytes += bitmap.Pixels.Length;
        }

        _canvasDepth = layers.Exists(l => l.DepthTest) ? _coast?.SceneDepth ?? forwardDepth : null;
        if (forwardDepth != null && _canvasDepth != null)
            Barrier(command, forwardDepth.Image, forwardDepth.Range, new("depth", ResourceState.Depth, ResourceState.Sampled, 0));
        TraceScene.Barrier(_vk, command, Stage.ColorAttachmentOutputBit | Stage.EarlyFragmentTestsBit | Stage.LateFragmentTestsBit,
            Access.ColorAttachmentWriteBit | Access.DepthStencilAttachmentWriteBit,
            Stage.ColorAttachmentOutputBit | Stage.FragmentShaderBit,
            Access.ColorAttachmentReadBit | Access.ColorAttachmentWriteBit | Access.ShaderSampledReadBit);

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
            bool test = layer.DepthTest && _canvasDepth != null;
            var (pipeline, layout) = CanvasProgram(frame.Assets, format, test);
            var set = slot.Descriptor(layout.Sets[0], slot.CanvasView(i), sampler);
            _vk.CmdBindPipeline(command, PipelineBindPoint.Graphics, pipeline);
            _vk.CmdBindDescriptorSets(command, PipelineBindPoint.Graphics, layout.Pipeline, 0, 1, &set, 0, null);
            if (test)
            {
                var nearest = GetSampler(new(WrapMode.Clamp, WrapMode.Clamp, true, true, true, true));
                var scene = slot.Descriptor(layout.Sets[1], _canvasDepth!.View, nearest,
                    _coast != null ? ImageLayout.General : ImageLayout.ShaderReadOnlyOptimal);
                _vk.CmdBindDescriptorSets(command, PipelineBindPoint.Graphics, layout.Pipeline, 1, 1, &scene, 0, null);
            }
            var transform = layer.Transform;
            _vk.CmdPushConstants(command, layout.Pipeline, ShaderStageFlags.VertexBit, 0, 64, &transform);
            _vk.CmdDraw(command, 6, 1, 0, 0);
        }
        _vk.CmdEndRendering(command);
    }
}
