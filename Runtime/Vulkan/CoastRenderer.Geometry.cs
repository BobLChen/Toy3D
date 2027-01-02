using System.Numerics;
using System.Runtime.InteropServices;
using Silk.NET.Vulkan;
using Toy3D.Rendering;
using Toy3D.Scenes;

namespace Toy3D.Vulkan;

internal sealed unsafe partial class CoastRenderer
{
    private CoastVisibility? _cpuVisibility;

    private uint VertexCount(uint kind) => kind switch
    {
        0 => 32 * 32 * 6 + 4 * 32 * 6,
        1 => 8 * 4 * 6,
        2 => 7 * 8 * 6,
        3 => 6,
        4 => 24,
        5 => (uint)_beacon.Length,
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    private void ResetDraws(SceneFrame frame, in Uniforms parameters, Vector3 eye, StageData stage)
    {
        // Commands are pairs of VkDrawIndirectCommand and VkDrawMeshTasksIndirectCommandEXT, padded to 32 bytes.
        Span<uint> entries = stackalloc uint[CounterCount + 4 * AtlasCount];
        entries.Clear();
        entries[104] = (uint)_world.Items.Count;
        entries[107] = (uint)frame.Culled;
        if (_meshCount > 0)
        {
            // Off-camera casters re-enter the GPU frustum test. Count them only once.
            entries[107] -= (uint)(_meshCount - frame.Instances.Length);
            entries[127] = (uint)_meshCount;
            foreach (var batch in frame.TransparentBatches)
                entries[108] += (uint)(batch.Mesh.Parts[batch.Part].IndexCount / 3 * batch.Count);
        }
        else
        {
            entries[106] = (uint)frame.Instances.Length;
            entries[108] = (uint)frame.Triangles;
            entries[126] = (uint)frame.Instances.Length;
        }
        foreach (var batch in frame.TransparentBatches) entries[106] += (uint)batch.Count;
        for (int i = 0; i < CoastVisibility.GroupCount; i++)
        {
            entries[i * 8] = VertexCount((uint)i % 6);
            entries[i * 8 + 5] = entries[i * 8 + 6] = 1;
            entries[i * 8 + 7] = _objectOffsets[i]; // Last padding word, consumed by the compute culler.
        }
        // Three VkDrawIndirectCommand records follow the counters, outside the per-frame readback.
        for (int i = 0; i < AtlasCount; i++) entries[CounterCount + 4 * i] = VertexCount(0);
        bool diagnostic = _debug is RenderFeature.FrustumCulling or RenderFeature.OcclusionCulling;
        if (!_graph.Features.GpuDriven)
        {
            var coast = frame.Coast!;
            _cpuVisibility ??= new();
            ReadOnlySpan<Matrix4x4> lights = [parameters.Light0, parameters.Light1, parameters.Light2];
            _cpuVisibility.Build(_world.Items, parameters.VP, eye, coast.On(RenderFeature.FrustumCulling),
                coast.On(RenderFeature.Impostor), diagnostic, coast.On(RenderFeature.CSM) ? lights : lights[2..]);
            for (int i = 0; i < _cpuVisibility.Groups.Length; i++)
            {
                var instances = _cpuVisibility.Groups[i];
                if (i is 0 or 12)
                {
                    foreach (uint index in instances)
                    {
                        int page = (int)_world.Items[(int)index].Shape.Z;
                        entries[FeedbackStart + page / 32] |= 1u << (page % 32);
                    }
                }
                entries[i * 8 + 1] = (uint)instances.Count;
                if (instances.Count > _objectOffsets[i + 1] - _objectOffsets[i])
                    throw new InvalidDataException("CPU visibility group exceeds terrain draw index capacity.");
                if (instances.Count != 0)
                    Upload(3, MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(instances)), stage, 4UL * _objectOffsets[i]);
            }
            entries[109] = _cpuVisibility.Overlap;
            if (diagnostic)
            {
                for (int i = 0; i < frame.OpaqueCount; i++)
                    _cpuVisibility.Mark(frame.OpaqueBounds(i).Center - _world.Origin, eye, i < frame.Instances.Length);
                Upload(3, MemoryMarshal.AsBytes(_cpuVisibility.Map.AsSpan()), stage, DebugMapStart);
            }
        }
        else if (diagnostic)
            _vk.CmdFillBuffer(_cmd, _buffers[3].Buffer, _buffers[3].Offset + DebugMapStart, ParticleBinsStart - DebugMapStart, 0);
        fixed (uint* start = entries)
            _vk.CmdUpdateBuffer(_cmd, _buffers[3].Buffer, _buffers[3].Offset, (ulong)entries.Length * 4, start);
    }

    private enum GeometryPass { All, Shadows, Occluders, Detail }

    private void Geometry(GeometryPass pass, RenderSlot slot, SceneFrame frame, DrawObjects drawObjects)
    {
        bool shadow = pass == GeometryPass.Shadows;
        var load = pass == GeometryPass.Detail ? AttachmentLoadOp.Load : AttachmentLoadOp.Clear;
        var depthImage = _targets[shadow ? 14 : 12];
        var depth = new RenderingAttachmentInfo
        {
            SType = StructureType.RenderingAttachmentInfo, ImageView = depthImage.View, ImageLayout = ImageLayout.General,
            LoadOp = load, StoreOp = AttachmentStoreOp.Store,
            ClearValue = new ClearValue { DepthStencil = new(1, 0) },
        };
        var colors = stackalloc RenderingAttachmentInfo[3];
        for (int i = 0; i < 3; i++)
            colors[i] = new()
            {
                SType = StructureType.RenderingAttachmentInfo, ImageView = _targets[i == 2 ? 13 : 10 + i].View,
                ImageLayout = ImageLayout.General, LoadOp = load, StoreOp = AttachmentStoreOp.Store,
            };
        var info = new RenderingInfo
        {
            SType = StructureType.RenderingInfo, RenderArea = new(default, depthImage.Extent), LayerCount = 1,
            ColorAttachmentCount = shadow ? 0u : 3u, PColorAttachments = shadow ? null : colors, PDepthAttachment = &depth,
        };
        _vk.CmdBeginRendering(_cmd, &info);
        Pipeline bound = default;
        uint startLayer = shadow && !frame.Coast!.On(RenderFeature.CSM) ? 2u : 0u;
        for (uint layer = startLayer; layer < (shadow ? AtlasCount : 1); layer++)
        {
            Viewport(shadow ? new(ShadowSide, ShadowSide) : _size, (int)layer * ShadowSide);
            for (uint batch = 0; _world.Items.Count != 0 && batch < (shadow ? 6 : 7); batch++)
            {
                uint kind = batch % 6;
                bool occluder = kind is (uint)CoastTerrain.Kind.Ground or (uint)CoastTerrain.Kind.Building;
                if ((pass == GeometryPass.Detail && occluder) || (pass == GeometryPass.Occluders && !occluder)) continue;
                bool mesh = !shadow && kind == (int)CoastTerrain.Kind.Grass && MeshActive;
                bool coarse = batch == 6 && RateActive;
                var pipeline = Program(shadow ? "Shadow" : mesh ? "Meadow" : coarse ? "Coarse" : "Geometry");
                if (bound.Handle != pipeline.Handle)
                {
                    _vk.CmdBindPipeline(_cmd, PipelineBindPoint.Graphics, pipeline);
                    bound = pipeline;
                }
                uint group = batch == 6 ? 12u : kind + (shadow ? 6u : 0u);
                bool terrainShadow = shadow && kind == (uint)CoastTerrain.Kind.Ground && _graph.Features.GpuDriven;
                Push(kind, layer, group, _objectOffsets[group] + (terrainShadow ? layer * CoastTerrain.Capacity : 0));
                var buffer = _buffers[3];
                ulong offset = buffer.Offset + (terrainShadow ? CounterCount * 4 + layer * 16 : group * 32);
                if (!_graph.Features.GpuDriven)
                {
                    uint count = (uint)_cpuVisibility!.Groups[group].Count;
                    if (count == 0) continue;
                    if (mesh) _mesh!.CmdDrawMeshTask(_cmd, count, 1, 1);
                    else _vk.CmdDraw(_cmd, VertexCount(kind), count, 0, 0);
                }
                else if (mesh) _mesh!.CmdDrawMeshTasksIndirect(_cmd, buffer.Buffer, offset + 16, 1, 12);
                else _vk.CmdDrawIndirect(_cmd, buffer.Buffer, offset, 1, 16);
                Draws++;
            }
            bool gpuMeshes = !shadow && _meshCount > 0;
            var batches = shadow || gpuMeshes ? frame.ShadowBatches : frame.Batches;
            if ((pass != GeometryPass.Detail || gpuMeshes) && batches.Count > 0)
            {
                Push(0, layer);
                bound = DrawBatches(slot, frame, batches, drawObjects, shadow ? "ObjectShadow" : "SceneObject",
                    gpuMeshes ? MeshCommands(pass == GeometryPass.Detail) : default, gpuMeshes && pass == GeometryPass.Occluders);
            }
        }
        _vk.CmdEndRendering(_cmd);
    }

    private void Transparency(RenderSlot slot, SceneFrame frame, DrawObjects drawObjects)
    {
        // Albedo and water have had their last reads. Reuse both attachments, leaving the opaque depth intact.
        Barrier();
        var colors = stackalloc RenderingAttachmentInfo[2];
        for (int i = 0; i < 2; i++)
            colors[i] = new()
            {
                SType = StructureType.RenderingAttachmentInfo, ImageView = _targets[i == 0 ? 21 : 10].View,
                ImageLayout = ImageLayout.General, LoadOp = AttachmentLoadOp.Clear, StoreOp = AttachmentStoreOp.Store,
            };
        var info = new RenderingInfo
        {
            SType = StructureType.RenderingInfo, RenderArea = new(default, _size), LayerCount = 1,
            ColorAttachmentCount = 2, PColorAttachments = colors,
        };
        _vk.CmdBeginRendering(_cmd, &info);
        Viewport(_size, 0);
        DrawBatches(slot, frame, frame.TransparentBatches, drawObjects, frame.Coast!.On(RenderFeature.OIT) ? "Weighted" : "Alpha");
        _vk.CmdEndRendering(_cmd);
    }

    private Pipeline DrawBatches(RenderSlot slot, SceneFrame frame, IReadOnlyList<DrawBatch> batches, DrawObjects draw,
        string pass, IndirectMeshes indirect = default, bool occluders = false)
    {
        Pipeline bound = default, standard = default;
        for (int i = 0; i < batches.Count; i++)
        {
            var batch = batches[i];
            // Fully opaque generated meshes share a transform across material parts. Keep
            // independent primary draws and issue one full index range per shadow cascade.
            if (pass == "ObjectShadow" && frame.SolidMeshShadow(batch.FirstInstance))
            {
                if (batch.Part != 0) continue;
                batch = batch with { AllParts = true };
            }
            // Particle commands bypass the two-phase culler. Draw them once with the detail pass.
            if (occluders && batch.ParticleBatch != 0) continue;
            Pipeline next;
            if (frame.SurfacePrograms.TryGetValue(batch.Shader, out var shadow))
                next = SurfacePipeline(pass, pass == "ObjectShadow"
                    ? shadow ?? throw new InvalidOperationException("Missing shadow variant.") : batch.Shader);
            else
            {
                if (standard.Handle == 0) standard = Program(pass);
                next = standard;
            }
            if (next.Handle != bound.Handle)
            {
                _vk.CmdBindPipeline(_cmd, PipelineBindPoint.Graphics, next);
                bound = next;
            }
            draw(slot, batch, _layout, _materialLayout, indirect, i);
            Draws++;
        }
        return bound;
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
        Push(GeneratedFrame ? 1u : 0u, DlssActive ? 1u : 0u);
        _vk.CmdDraw(_cmd, 3, 1, 0, 0);
        _vk.CmdEndRendering(_cmd);
        Draws++;
    }
}
