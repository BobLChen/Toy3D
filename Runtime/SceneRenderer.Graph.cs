using System.Numerics;
using Silk.NET.Vulkan;
using Toy3D.Assets;
using Toy3D.Rendering;
using Toy3D.Shaders;
using Toy3D.Vulkan;
using Access = Silk.NET.Vulkan.AccessFlags2;

namespace Toy3D;

public sealed unsafe partial class SceneRenderer
{
    /// <summary>One execution context per device. Compiled callbacks never capture a frame, a slot or a swapchain image.</summary>
    internal sealed class Execution(SceneRenderer owner, ResourceState output)
    {
        public readonly CoastRenderer.DrawObjects DrawObjects = owner.DrawCoastObjects;
        public readonly CoastRenderer.StageData Stage = owner.StageUpload;
        public readonly Action WaitForSlots = owner.WaitForSlots;
        public CoastRenderer Coast => owner._coast!;
        public ulong Serial => owner._serial;
        public CompiledCameraGraph Graph { get; private set; } = null!;
        public RenderSlot Slot { get; private set; } = null!;
        public SceneFrame Frame { get; private set; } = null!;
        public ImageView Target { get; private set; }
        private RenderPipeline? _pipeline;
        private CompiledCameraGraph? _normal, _history;
        private Action<CommandBuffer>? _readback;
        private ImageView _input;
        private ImageTarget? _depth;
        private Extent2D _extent;

        public CompiledCameraGraph Select(SceneFrame frame, Extent2D size, Format format)
        {
            var path = frame.Coast != null ? RenderPath.Realtime :
                frame.TraceObjects.Count > 0 && owner.SupportsPathTracing ? RenderPath.PathTracing : RenderPath.Forward;
            var features = frame.Coast != null ? CoastFeatures.From(frame, owner.SupportsPathTracing) : default;
            var layout = new CameraLayout(path, features, (int)size.Width, (int)size.Height, format, output, false,
                frame.Pipeline.Revision, frame.Overlays.Count != 0, frame.Skins.Count != 0, frame.ViewCount > 1,
                frame.ParticleBatches.Count != 0);
            if (_pipeline != frame.Pipeline || _normal?.Layout != layout)
            {
                _normal = layout.Record(frame.Pipeline);
                _pipeline = frame.Pipeline;
                _history = null;
            }
            bool history = path == RenderPath.Realtime && _normal.UsesScene &&
                owner._coast?.Matches(format, size, CoastRenderer.InternalSize(frame.Coast!, size), owner.Strategy, frame.Coast!.World) == true &&
                owner._coast.CanPresentHistory(frame, _normal);
            return Graph = history ? _history ??= (layout with { History = true }).Record(frame.Pipeline) : _normal;
        }

        public void Run(RenderSlot slot, SceneFrame frame, Image image, ImageView view, Extent2D extent, Action<CommandBuffer>? readback)
        {
            Slot = slot;
            Frame = frame;
            _readback = readback;
            _extent = extent;
            _depth = null;
            slot.TrimCanvasBuffers(owner._uploads, frame.Overlays.Count);
            if (frame.Overlays.Count == 0) slot.CollectCanvasTextures(owner._serial);
            slot.ReserveColors(Graph.CameraSlots, extent, Graph.Layout.Format, Graph.UsesScene && Graph.Layout.Path == RenderPath.Forward);
            foreach (var pass in Graph.Steps)
            {
                using var label = owner._context.Mark(slot.Command, pass.Name);
                using var stage = owner._frames.Profiler.Begin(pass.Name);
                using var timing = slot.Measure(pass.Name);
                if (pass.Before != 0 && pass.After != 0 && Graph.Layout.Path == RenderPath.Realtime)
                    TraceScene.Barrier(owner._vk, slot.Command, pass.Before, Access.MemoryWriteBit, pass.After,
                        Access.MemoryReadBit | Access.MemoryWriteBit);
                foreach (var barrier in pass.Attachments)
                {
                    if (barrier.Name == Graph.Output)
                        owner.Barrier(slot.Command, image, VulkanSwapchain.ColorRange, barrier, output: true);
                    else if (barrier.Name == "geometry")
                    {
                        if (Graph.Layout.Path != RenderPath.PathTracing && barrier.To == ResourceState.VertexIndex && owner._copies.Count != 0)
                            owner.VertexBarrier(slot.Command);
                    }
                    else if (barrier.Name == "textures")
                    {
                        foreach (var texture in owner._newImages)
                            owner.Barrier(slot.Command, texture.Image, texture.Range, barrier);
                    }
                    else
                    {
                        bool depth = barrier.Name == "depth";
                        var target = depth ? slot.Depth(barrier.Slot, extent) : slot.Color(barrier.Slot);
                        if (depth) _depth = target;
                        owner.Barrier(slot.Command, target.Image, target.Range, barrier);
                    }
                }
                Target = pass.Target < 0 ? view : slot.Color(pass.Target).View;
                _input = pass.Input < 0 ? default : slot.Color(pass.Input).View;
                pass.Execute(this);
            }
            _readback = null;
            Frame = null!;
        }

        public void Upload() => owner.Upload(Slot.Command);
        public void Skinning()
        {
            if (owner._skins.Count > 0) owner.DispatchSkins(Slot);
        }
        public void ParticleSimulation() => owner.DispatchParticles(Slot);
        public void Forward() => owner.Forward(Slot, Frame, Target, _depth!.View, _extent);
        public void Trace() => owner._tracer!.Draw(Slot.Command, Frame, Target, _extent, owner._serial);
        public void Canvas() => owner.CompositeCanvases(Slot, Frame, Target, _extent, Graph.Layout.Format, _depth);
        public void Output() => _readback?.Invoke(Slot.Command);

        private void BeginRaster(Vector4? clear)
        {
            var rgba = clear.GetValueOrDefault();
            var attachment = new RenderingAttachmentInfo
            {
                SType = StructureType.RenderingAttachmentInfo,
                ImageView = Target, ImageLayout = ImageLayout.ColorAttachmentOptimal,
                LoadOp = clear.HasValue ? AttachmentLoadOp.Clear : AttachmentLoadOp.DontCare,
                ClearValue = new ClearValue { Color = new(rgba.X, rgba.Y, rgba.Z, rgba.W) },
                StoreOp = AttachmentStoreOp.Store,
            };
            var rendering = new RenderingInfo
            {
                SType = StructureType.RenderingInfo, RenderArea = new(default, _extent), LayerCount = 1,
                ColorAttachmentCount = 1, PColorAttachments = &attachment,
            };
            owner._vk.CmdBeginRendering(Slot.Command, &rendering);
        }

        public void Clear(Vector4 rgba)
        {
            BeginRaster(rgba);
            owner._vk.CmdEndRendering(Slot.Command);
        }

        public void Composite() => Blit(Frame.Compositor, Vector4.One, true);

        public void Blit(ShaderVariant shader, Vector4 parameters, bool composite = false)
        {
            var program = owner._pipelines.Request(shader, Graph.Layout.Format, Serial, fullscreen: true).GetAwaiter().GetResult();
            var sampler = owner.GetSampler(new(WrapMode.Clamp, WrapMode.Clamp));
            var command = Slot.Command;
            var api = owner._vk;
            BeginRaster(null);
            api.CmdBindPipeline(command, PipelineBindPoint.Graphics, program.Pipeline);
            api.CmdPushConstants(command, program.Layout.Pipeline, ShaderStageFlags.FragmentBit, 0, 16, &parameters);
            int count = composite ? Frame.ViewCount : 1;
            for (int i = 0; i < count; ++i)
            {
                var area = composite ? Tile(Frame.Viewport(i), _extent) : new Rect2D(default, _extent);
                if (area.Extent.Width == 0 || area.Extent.Height == 0) continue;
                var viewport = new Viewport(area.Offset.X, area.Offset.Y, area.Extent.Width, area.Extent.Height, 0, 1);
                var source = composite ? Slot.ViewTarget(i).View : _input;
                var set = Slot.Descriptor(program.Layout.Sets[0], source, sampler);
                api.CmdSetViewport(command, 0, 1, &viewport);
                api.CmdSetScissor(command, 0, 1, &area);
                api.CmdBindDescriptorSets(command, PipelineBindPoint.Graphics, program.Layout.Pipeline, 0, 1, &set, 0, null);
                api.CmdDraw(command, 3, 1, 0, 0);
            }
            api.CmdEndRendering(command);
        }

        public void Raster<T>(in T data, RasterPass<T> render)
        {
            BeginRaster(null);
            try
            {
                render(in data, new(owner._vk, owner._device, Slot.Command, _input, _extent, Graph.Layout.Format, Frame));
            }
            finally { owner._vk.CmdEndRendering(Slot.Command); }
        }
    }
}
