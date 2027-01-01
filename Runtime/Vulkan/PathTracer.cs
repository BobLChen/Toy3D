using System.Numerics;
using BufferRanges;
using Silk.NET.Vulkan;
using Toy3D.Rendering;
using Toy3D.Shaders;
using VulkanMemory;
using static Toy3D.Vulkan.VulkanApi;
using Access = Silk.NET.Vulkan.AccessFlags2;
using Stage = Silk.NET.Vulkan.PipelineStageFlags2;

namespace Toy3D.Vulkan;

/// <summary>Accumulate HDR radiance, filter it using first-hit features, then resolve to the target.</summary>
internal sealed unsafe class PathTracer : IDisposable
{
    internal const int SampleLimit = 1024;
    private readonly Vk _vk;
    private readonly Device _device;
    private readonly BufferPool _pool;
    private const uint PixelStride = 5 * 16; // Pixel in pathtrace.shader
    private readonly uint _storageLimit;
    private BufferSlice _history;
    private readonly Format _format;
    private Extent2D _size;
    private readonly VulkanShaderLayout _traceLayout, _resolveLayout;
    private readonly Pipeline _trace, _resolve;
    private DescriptorPool _descriptors;
    private DescriptorSet _traceSet, _resolveSet;
    private TraceScene? _scene;
    private CameraData _previous;
    private int _samples, _filtered;
    public int DrawCalls { get; private set; }
    public int Samples => _samples;
    public ulong Bytes => _pool.CapacityBytes + (_scene?.Bytes ?? 0);
    public int Triangles => _scene?.Triangles ?? 0;

    private record struct CameraData(Matrix4x4 Inverse, uint Width, uint Height, uint Frame, uint BouncesAndView,
        Vector4 SkyFog, Vector4 DirectionAperture, Vector4 SunFocus);
    private readonly record struct ResolveData(uint Width, uint Height, uint Samples, uint Denoise,
        int X, int Y, float Exposure, int View, int Iteration, float Bloom);

    public static Extent2D Film(Extent2D target, float aspect)
    {
        if (aspect <= 0) return target;
        return new(Math.Clamp((uint)MathF.Round(target.Height * aspect), 1, target.Width),
            Math.Clamp((uint)MathF.Round(target.Width / aspect), 1, target.Height));
    }

    public PathTracer(VulkanContext context, AllocationStrategy strategy, Format format)
    {
        _vk = context.Api;
        _device = context.Device;
        _format = format;
        _vk.GetPhysicalDeviceProperties(context.PhysicalDevice, out var properties);
        _storageLimit = properties.Limits.MaxStorageBufferRange;
        _pool = context.CreateBufferPool(1024 * 1024, BufferUsageFlags.StorageBufferBit, BufferAccess.Device, strategy);
        try
        {
            string stem = Path.Combine(AppContext.BaseDirectory, "resources", "pathtrace");
            var trace = ShaderVariant.Load(stem);
            var resolve = ShaderVariant.Load(stem, ["RESOLVE"]);
            _traceLayout = new(_vk, context.PhysicalDevice, _device, trace.Interface);
            _resolveLayout = new(_vk, context.PhysicalDevice, _device, resolve.Interface);
            _trace = VulkanPipeline.Create(context, trace, format, _traceLayout.Pipeline, [], []);
            _resolve = VulkanPipeline.Create(context, resolve, format, _resolveLayout.Pipeline, [], []);
            CreateDescriptors();
        }
        catch { Dispose(); throw; }
    }

    public bool Matches(Format format, AllocationStrategy strategy) => format == _format && _pool.Strategy == strategy;
    public bool Matches(Extent2D size) => size.Width == _size.Width && size.Height == _size.Height;

    // Called only after all users of the old descriptor sets have completed.
    public void Resize(Extent2D size)
    {
        ulong bytes = checked((ulong)size.Width * size.Height * PixelStride);
        if (bytes > _storageLimit)
            throw new NotSupportedException("Frame history exceeds the GPU storage buffer range.");
        if (_history.Size != 0)
        {
            _pool.Retire(_history, 0);
            _history = default;
        }
        _history = _pool.Allocate(bytes, 16);
        WriteBuffer(_traceSet, 4, _history);
        WriteBuffer(_resolveSet, 4, _history);
        _size = size;
        _samples = 0;
    }

    public bool Matches(List<TraceObject> objects) => _scene?.Matches(objects) == true;

    public bool TryUpdateMaterials(List<TraceObject> objects, TraceScene.Upload upload,
        Func<TraceGeometry.Map, DescriptorImageInfo> image)
    {
        if (_scene == null || !_scene.TryUpdateMaterials(objects, upload)) return false;
        WriteMaps(_scene, image);
        _samples = 0;
        return true;
    }

    public void SetScene(TraceScene scene, Func<TraceGeometry.Map, DescriptorImageInfo> image)
    {
        _scene?.Dispose();
        _scene = scene;
        _samples = 0;
        var acceleration = scene.TopLevel;
        var descriptor = new WriteDescriptorSetAccelerationStructureKHR
        {
            SType = StructureType.WriteDescriptorSetAccelerationStructureKhr,
            AccelerationStructureCount = 1, PAccelerationStructures = &acceleration,
        };
        var write = new WriteDescriptorSet
        {
            SType = StructureType.WriteDescriptorSet, DstSet = _traceSet, DescriptorCount = 1,
            DescriptorType = DescriptorType.AccelerationStructureKhr, PNext = &descriptor,
        };
        _vk.UpdateDescriptorSets(_device, 1, &write, 0, null);
        WriteBuffer(_traceSet, 1, scene.Vertices);
        WriteBuffer(_traceSet, 2, scene.Indices);
        WriteBuffer(_traceSet, 3, scene.Materials);
        WriteMaps(scene, image);
    }

    private void WriteMaps(TraceScene scene, Func<TraceGeometry.Map, DescriptorImageInfo> image)
    {
        var maps = stackalloc DescriptorImageInfo[TraceGeometry.MapLimit];
        for (int i = 0; i < TraceGeometry.MapLimit; i++)
            maps[i] = i < scene.Maps.Count ? image(scene.Maps[i]) : maps[0];
        var write = new WriteDescriptorSet
        {
            SType = StructureType.WriteDescriptorSet, DstSet = _traceSet, DstBinding = 5,
            DescriptorType = DescriptorType.CombinedImageSampler,
            DescriptorCount = TraceGeometry.MapLimit, PImageInfo = maps,
        };
        _vk.UpdateDescriptorSets(_device, 1, &write, 0, null);
    }

    private void CreateDescriptors()
    {
        var sizes = stackalloc DescriptorPoolSize[3];
        sizes[0] = new(DescriptorType.AccelerationStructureKhr, 1);
        sizes[1] = new(DescriptorType.StorageBuffer, 5);
        sizes[2] = new(DescriptorType.CombinedImageSampler, TraceGeometry.MapLimit);
        var info = new DescriptorPoolCreateInfo
        {
            SType = StructureType.DescriptorPoolCreateInfo, MaxSets = 2, PoolSizeCount = 3, PPoolSizes = sizes,
        };
        Check(_vk.CreateDescriptorPool(_device, &info, null, out _descriptors), "vkCreateDescriptorPool");
        var layouts = new NativePair<DescriptorSetLayout> { First = _traceLayout.Sets[0], Second = _resolveLayout.Sets[0] };
        var request = new DescriptorSetAllocateInfo
        {
            SType = StructureType.DescriptorSetAllocateInfo, DescriptorPool = _descriptors,
            DescriptorSetCount = 2, PSetLayouts = &layouts.First,
        };
        NativePair<DescriptorSet> sets = default;
        Check(_vk.AllocateDescriptorSets(_device, &request, &sets.First), "vkAllocateDescriptorSets");
        _traceSet = sets.First;
        _resolveSet = sets.Second;
    }

    private void WriteBuffer(DescriptorSet set, uint binding, BufferSlice slice)
    {
        var info = new DescriptorBufferInfo(slice.Buffer, slice.Offset, slice.Size);
        var write = new WriteDescriptorSet
        {
            SType = StructureType.WriteDescriptorSet, DstSet = set, DstBinding = binding, DescriptorCount = 1,
            DescriptorType = DescriptorType.StorageBuffer, PBufferInfo = &info,
        };
        _vk.UpdateDescriptorSets(_device, 1, &write, 0, null);
    }

    public void Collect(ulong completed) => _scene?.Collect(completed);

    public void Draw(CommandBuffer cmd, SceneFrame frame, ImageView target, Extent2D extent, ulong submission)
    {
        _scene!.Build(cmd, submission);
        var options = frame.Trace!.Value;
        var direction = frame.Scene.LightDirection;
        direction.W = options.Aperture;
        // Preserve the 128-byte push range even on devices without larger push constants.
        uint bouncesAndView = (uint)options.Bounces | ((uint)options.View << 16);
        var camera = new CameraData(frame.Camera.InverseViewProjection, _size.Width, _size.Height, 0,
            bouncesAndView, new(options.Sky, options.Fog), direction, new(options.Sun, options.Focus));
        if (_previous != camera)
        {
            _previous = camera;
            _samples = 0;
        }
        const Stage stages = Stage.FragmentShaderBit | Stage.ColorAttachmentOutputBit;
        const Access writes = Access.ShaderStorageWriteBit | Access.ColorAttachmentWriteBit;
        DrawCalls = 1;
        if (_samples < SampleLimit)
        {
            camera.Frame = (uint)_samples++;
            // Both submissions use the same graphics queue. Order the history read, update and resolve across frames.
            DrawCalls++;
            _filtered = 0;
            TraceScene.Barrier(_vk, cmd, stages, writes | Access.ShaderStorageReadBit, stages, writes | Access.ShaderStorageReadBit);
            Pass(cmd, target, _size, _trace, _traceLayout.Pipeline, _traceSet, &camera, (uint)sizeof(CameraData));
            TraceScene.Barrier(_vk, cmd, stages, writes, stages, writes | Access.ShaderStorageReadBit);
        }

        int passes = options.Denoise && options.View is Scenes.TraceView.Beauty or Scenes.TraceView.Direct or Scenes.TraceView.Indirect
            ? (_samples < 128 ? 4 : 3) : 0;
        var resolve = new ResolveData(_size.Width, _size.Height, (uint)_samples, (uint)passes,
            (int)(extent.Width - _size.Width) / 2, (int)(extent.Height - _size.Height) / 2, options.Exposure, (int)options.View, passes, options.Bloom);
        if (passes > 0 && _filtered != passes)
        {
            var filter = resolve with { X = 0, Y = 0, Iteration = 0 };
            for (int pass = 0; pass < passes; pass++)
            {
                filter = filter with { Iteration = pass };
                Pass(cmd, target, _size, _resolve, _resolveLayout.Pipeline, _resolveSet, &filter, (uint)sizeof(ResolveData));
                TraceScene.Barrier(_vk, cmd, stages, writes, stages, writes | Access.ShaderStorageReadBit);
                DrawCalls++;
            }
            _filtered = passes;
        }
        Pass(cmd, target, extent, _resolve, _resolveLayout.Pipeline, _resolveSet, &resolve, (uint)sizeof(ResolveData));
    }

    private void Pass(CommandBuffer cmd, ImageView target, Extent2D extent, Pipeline pipeline, PipelineLayout layout,
        DescriptorSet set, void* parameters, uint size)
    {
        var attachment = new RenderingAttachmentInfo
        {
            SType = StructureType.RenderingAttachmentInfo, ImageView = target,
            ImageLayout = ImageLayout.ColorAttachmentOptimal,
            LoadOp = AttachmentLoadOp.DontCare, StoreOp = AttachmentStoreOp.Store,
        };
        var area = new Rect2D { Extent = extent };
        var info = new RenderingInfo
        {
            SType = StructureType.RenderingInfo, RenderArea = area, LayerCount = 1,
            ColorAttachmentCount = 1, PColorAttachments = &attachment,
        };
        _vk.CmdBeginRendering(cmd, &info);
        var viewport = new Viewport { Width = extent.Width, Height = extent.Height, MaxDepth = 1 };
        _vk.CmdSetViewport(cmd, 0, 1, &viewport);
        _vk.CmdSetScissor(cmd, 0, 1, &area);
        _vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, pipeline);
        _vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Graphics, layout, 0, 1, &set, 0, null);
        _vk.CmdPushConstants(cmd, layout, ShaderStageFlags.FragmentBit, 0, size, parameters);
        _vk.CmdDraw(cmd, 3, 1, 0, 0);
        _vk.CmdEndRendering(cmd);
    }

    public void Dispose()
    {
        if (_descriptors.Handle != 0) _vk.DestroyDescriptorPool(_device, _descriptors, null);
        if (_trace.Handle != 0) _vk.DestroyPipeline(_device, _trace, null);
        if (_resolve.Handle != 0) _vk.DestroyPipeline(_device, _resolve, null);
        _traceLayout?.Dispose();
        _resolveLayout?.Dispose();
        _scene?.Dispose();
        if (_history.Size > 0) _pool.Retire(_history, 0);
        _pool.Collect(0);
        _pool.Dispose();
    }
}
