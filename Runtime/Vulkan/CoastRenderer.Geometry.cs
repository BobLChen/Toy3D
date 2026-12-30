using Silk.NET.Vulkan;
using Toy3D.Rendering;

namespace Toy3D.Vulkan;

internal sealed unsafe partial class CoastRenderer
{
    private void ResetDraws(SceneFrame frame)
    {
        // Commands are pairs of VkDrawIndirectCommand and VkDrawMeshTasksIndirectCommandEXT, padded to 32 bytes.
        ReadOnlySpan<uint> counts = [32 * 32 * 6 + 4 * 32 * 6, 8 * 4 * 6, 7 * 8 * 6, 6, 24, (uint)_beacon.Length];
        Span<uint> entries = stackalloc uint[CounterCount];
        entries.Clear();
        entries[96] = (uint)_world.Items.Count;
        entries[98] = (uint)frame.Instances.Length;
        entries[99] = (uint)frame.Culled;
        entries[100] = (uint)frame.Triangles;
        for (int i = 0; i < 12; i++)
        {
            entries[i * 8] = counts[i % 6];
            entries[i * 8 + 5] = entries[i * 8 + 6] = 1;
        }
        fixed (uint* start = entries)
            _vk.CmdUpdateBuffer(_cmd, _buffers[3].Buffer, _buffers[3].Offset, (ulong)entries.Length * 4, start);
    }

    private void Geometry(bool shadow, RenderSlot slot, SceneFrame frame, DrawObjects drawObjects)
    {
        var depthImage = _targets[shadow ? 14 : 12];
        var depth = new RenderingAttachmentInfo
        {
            SType = StructureType.RenderingAttachmentInfo, ImageView = depthImage.View, ImageLayout = ImageLayout.General,
            LoadOp = AttachmentLoadOp.Clear, StoreOp = AttachmentStoreOp.Store,
            ClearValue = new ClearValue { DepthStencil = new(1, 0) },
        };
        var colors = stackalloc RenderingAttachmentInfo[3];
        for (int i = 0; i < 3; i++)
            colors[i] = new()
            {
                SType = StructureType.RenderingAttachmentInfo, ImageView = _targets[i == 2 ? 13 : 10 + i].View,
                ImageLayout = ImageLayout.General, LoadOp = AttachmentLoadOp.Clear, StoreOp = AttachmentStoreOp.Store,
            };
        var info = new RenderingInfo
        {
            SType = StructureType.RenderingInfo, RenderArea = new(default, depthImage.Extent), LayerCount = 1,
            ColorAttachmentCount = shadow ? 0u : 3u, PColorAttachments = shadow ? null : colors, PDepthAttachment = &depth,
        };
        _vk.CmdBeginRendering(_cmd, &info);
        for (uint layer = 0; layer < (shadow ? AtlasCount : 1); layer++)
        {
            Viewport(shadow ? new(ShadowSide, ShadowSide) : _size, (int)layer * ShadowSide);
            for (uint kind = 0; kind < 6; kind++)
            {
                bool mesh = !shadow && kind == (int)CoastTerrain.Kind.Grass && MeshActive;
                bool coarse = !shadow && RateActive && kind == (int)CoastTerrain.Kind.Impostor;
                var pipeline = Program(shadow ? "Shadow" : mesh ? "Meadow" : coarse ? "Coarse" : "Geometry");
                _vk.CmdBindPipeline(_cmd, PipelineBindPoint.Graphics, pipeline);
                uint group = kind + (shadow ? 6u : 0u);
                Push(kind, layer, group);
                var buffer = _buffers[3];
                ulong offset = buffer.Offset + group * 32;
                if (mesh) _mesh!.CmdDrawMeshTasksIndirect(_cmd, buffer.Buffer, offset + 16, 1, 12);
                else _vk.CmdDrawIndirect(_cmd, buffer.Buffer, offset, 1, 16);
                Draws++;
            }
            if (frame.Batches.Count > 0)
            {
                _vk.CmdBindPipeline(_cmd, PipelineBindPoint.Graphics, Program(shadow ? "ObjectShadow" : "SceneObject"));
                Push(0, layer);
                drawObjects(slot, frame, _layout, _materialLayout);
                Draws += frame.Batches.Count;
            }
        }
        _vk.CmdEndRendering(_cmd);
    }

    private void Viewport(Extent2D size, int x)
    {
        var viewport = new Viewport { X = x, Width = size.Width, Height = size.Height, MaxDepth = 1 };
        var scissor = new Rect2D(new(x, 0), size);
        _vk.CmdSetViewport(_cmd, 0, 1, &viewport);
        _vk.CmdSetScissor(_cmd, 0, 1, &scissor);
    }

    private void Composite(ImageView target)
    {
        var attachment = new RenderingAttachmentInfo
        {
            SType = StructureType.RenderingAttachmentInfo, ImageView = target, ImageLayout = ImageLayout.ColorAttachmentOptimal,
            LoadOp = AttachmentLoadOp.DontCare, StoreOp = AttachmentStoreOp.Store,
        };
        var info = new RenderingInfo
        {
            SType = StructureType.RenderingInfo, RenderArea = new(default, _display), LayerCount = 1,
            ColorAttachmentCount = 1, PColorAttachments = &attachment,
        };
        _vk.CmdBeginRendering(_cmd, &info);
        Viewport(_display, 0);
        _vk.CmdBindPipeline(_cmd, PipelineBindPoint.Graphics, Program("Output"));
        Push(GeneratedFrame ? 1u : 0u);
        _vk.CmdDraw(_cmd, 3, 1, 0, 0);
        _vk.CmdEndRendering(_cmd);
        Draws++;
    }
}
