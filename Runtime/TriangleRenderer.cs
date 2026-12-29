using System.Numerics;
using System.Runtime.InteropServices;
using BufferRanges;
using RuntimeProfiling;
using Silk.NET.Core.Contexts;
using Silk.NET.Maths;
using Silk.NET.Vulkan;
using Toy3D.Shaders;
using Toy3D.Vulkan;
using VulkanMemory;
using static Toy3D.Vulkan.VulkanApi;
using Semaphore = Silk.NET.Vulkan.Semaphore;

namespace Toy3D;

public readonly record struct TriangleTransform(float X, float Y, float Scale, float RotationDegrees)
{
    public static TriangleTransform Identity => new(0, 0, 1, 0);
}

public sealed unsafe class TriangleRenderer : IDisposable
{
    private const uint VertexStride = 5 * sizeof(float);

    // Matches DrawConstants in triangle.shader. A local struct keeps RecordCommands editable under EnC.
    [StructLayout(LayoutKind.Sequential)]
    private struct DrawConstants
    {
        public Vector2 PositionScale;
        public Vector2 Translation;
        public Vector2 RotationScale;
    }
    private readonly FrameProfiler _frames;
    private readonly VulkanContext _context;
    private readonly VulkanSwapchain? _swapchain;
    private SharedVulkanImage? _shared;
    private readonly Vk _vk;
    private readonly Device _device;
    private readonly BufferPool _buffers;
    private BufferSlice _vertices;
    private ulong _lastSubmission;

    private CommandPool _commandPool;
    private CommandBuffer _commandBuffer;
    private Semaphore _imageAvailable;
    private Fence _submissionFence;
    private VulkanShaderLayout? _layout;
    private VertexInputAttributeDescription[] _attributes;
    private DescriptorPool _descriptorPool;
    private DescriptorSet _materialSet;
    private BufferSlice _material;
    private Pipeline _pipeline;
    private Format _pipelineFormat;
    private bool _disposed;

    public ShaderVariant Variant { get; private set; }
    public ShaderInterface Shader => Variant.Interface;
    public string DeviceName => _context.DeviceName;
    public long FramesPresented { get; private set; }
    public AllocationStrategy Strategy => _buffers.Strategy;

    public TriangleTransform Transform { get; set; } = TriangleTransform.Identity;
    public bool Visible { get; set; } = true;
    public ClearColorValue Background { get; set; } = new(0.012f, 0.020f, 0.033f, 1);

    public static ShaderVariant LoadVariant(IReadOnlyCollection<string>? keywords = null) =>
        ShaderVariant.Load(Path.Combine(AppContext.BaseDirectory, "resources", "triangle"), keywords);

    public static TriangleRenderer CreateForWindow(IVkSurface surface, FrameProfiler frames, AllocationStrategy strategy,
        ShaderVariant? variant = null)
    {
        ArgumentNullException.ThrowIfNull(surface);
        return new TriangleRenderer(surface, null, frames, strategy, variant);
    }

    public static TriangleRenderer CreateOffscreen(byte[]? deviceLuid, byte[]? deviceUuid,
        FrameProfiler frames, AllocationStrategy strategy, ShaderVariant? variant = null) =>
        new(null, new SharedAdapter(deviceLuid, deviceUuid), frames, strategy, variant);

    internal static TriangleRenderer CreateHeadless(FrameProfiler frames, AllocationStrategy strategy) =>
        new(null, null, frames, strategy, null);

    internal VulkanContext Context => _context;

    private TriangleRenderer(IVkSurface? surface, SharedAdapter? adapter, FrameProfiler frames, AllocationStrategy strategy,
        ShaderVariant? variant)
    {
        using var stage = frames.Profiler.Begin("Initialize");
        _frames = frames;
        Variant = variant ?? LoadVariant();
        _attributes = TriangleAttributes(Shader);
        var profiles = VulkanProfileConfiguration.Load(
            VulkanFeature.DynamicRendering, VulkanFeature.Synchronization2,
            VulkanFeature.Maintenance5, VulkanFeature.Maintenance6);
        if (surface == null) profiles = profiles.ForOffscreen(shared: adapter != null);
        _context = VulkanContext.Create(surface, adapter, profiles, frames.Profiler);
        _vk = _context.Api;
        _device = _context.Device;
        if (surface != null) _swapchain = new VulkanSwapchain(_context, frames);
        try
        {
            _buffers = _context.CreateBufferPool(64 * 1024, BufferUsageFlags.VertexBufferBit | BufferUsageFlags.UniformBufferBit,
                BufferAccess.Upload, strategy);
            _vertices = UploadVertices();
            CreateFrameResources();
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private BufferSlice UploadVertices()
    {
        ReadOnlySpan<float> vertices =
        [
             0.00f, -0.69f, 0.20f, 0.53f, 1.00f,
             0.71f,  0.54f, 0.13f, 0.88f, 0.49f,
            -0.71f,  0.54f, 1.00f, 0.16f, 0.31f,
        ];
        return Upload(MemoryMarshal.AsBytes(vertices));
    }

    private BufferSlice Upload(ReadOnlySpan<byte> data)
    {
        var slice = _buffers.Allocate((ulong)data.Length, sizeof(float));
        try
        {
            _buffers.Write(slice, data);
            return slice;
        }
        catch
        {
            _buffers.Retire(slice, 0);
            throw;
        }
    }

    public void SwitchStrategy(AllocationStrategy strategy)
    {
        _buffers.SwitchStrategy(strategy);
        var next = UploadVertices();
        _buffers.Retire(_vertices, _lastSubmission);
        _vertices = next;
    }

    public void SelectVariant(ShaderVariant variant)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (Variant == variant) return;
        _attributes = TriangleAttributes(variant.Interface);
        Variant = variant;
        // The previous pipeline can still be in flight. Retire it after the next fence wait.
        _pipelineFormat = Format.Undefined;
    }

    public void RequestResize() => _swapchain?.RequestResize();

    public void RenderWindow(Vector2D<int> size)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_swapchain == null) throw new InvalidOperationException("No window surface.");
        if (size.X <= 0 || size.Y <= 0) return;
        using var frame = _frames.BeginFrame();
        WaitForSubmission();
        if (!_swapchain.TryAcquire(size, _imageAvailable, out var imageIndex)) return;
        var image = _swapchain[imageIndex];
        Draw(image.Handle, image.View, _swapchain.Extent, _swapchain.Format, _imageAvailable, image.ReadyToPresent);
        if (_swapchain.Present(imageIndex)) FramesPresented++;
    }

    /// <summary>Release the previous compositor imports before replacing their underlying image.</summary>
    public SharedVulkanImage ResizeOffscreen(int width, int height)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_swapchain != null) throw new InvalidOperationException("This renderer targets a window.");
        WaitForSubmission();
        var next = new SharedVulkanImage(_context, width, height);
        _shared?.Destroy();
        return _shared = next;
    }

    /// <summary>The consumer must wait on Rendered and signal Released once for each submitted frame.</summary>
    public void RenderOffscreen()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var image = _shared ?? throw new InvalidOperationException("Create the shared image before rendering.");
        using var frame = _frames.BeginFrame();
        WaitForSubmission();
        Draw(image.Handle, image.View, image.Extent, SharedVulkanImage.ViewFormat,
            image.Submitted ? image.Released : default, image.Rendered);
        image.Submitted = true;
        FramesPresented++;
    }

    // Synchronous offscreen draws use the same pipeline and draw commands as the Player.
    // The caller owns the image and records its transfer while it is in TransferSrcOptimal.
    internal void RenderToImage(Image image, ImageView view, Extent2D extent, Format format,
        ReadOnlySpan<byte> material, Action<CommandBuffer> readback)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_swapchain != null || _shared != null) throw new InvalidOperationException("Expected a local offscreen target.");
        WaitForSubmission();
        EnsurePipeline(format);
        if (Visible && !material.IsEmpty)
        {
            if ((ulong)material.Length != _material.Size) throw new ArgumentException("Material size mismatch.", nameof(material));
            _buffers.Write(_material, material);
        }
        RecordCommands(image, view, extent, readback);
        Submit(_submissionFence, default, default);
        _lastSubmission++;
        WaitForSubmission();
        FramesPresented++;
    }

    private void WaitForSubmission()
    {
        using var stage = _frames.Profiler.Begin("WaitForFences");
        var fence = _submissionFence;
        Check(_vk.WaitForFences(_device, 1, &fence, true, ulong.MaxValue), "vkWaitForFences");
        _buffers.Collect(_lastSubmission);
    }

    private void Draw(Image image, ImageView view, Extent2D extent, Format format, Semaphore wait, Semaphore signal)
    {
        var profiler = _frames.Profiler;
        using (profiler.Begin("EnsurePipeline"))
        {
            EnsurePipeline(format);
        }
        using (profiler.Begin("RecordCommands"))
        {
            RecordCommands(image, view, extent);
        }
        using (profiler.Begin("QueueSubmit2"))
        {
            Submit(_submissionFence, wait, signal);
            _lastSubmission++;
        }
        if (profiler.IsEnabled && _frames.FrameId % 30 == 0)
        {
            _context.ReportMemoryBudget();
        }
    }

    private void CreateFrameResources()
    {
        var poolInfo = new CommandPoolCreateInfo
        {
            SType = StructureType.CommandPoolCreateInfo,
            Flags = CommandPoolCreateFlags.ResetCommandBufferBit,
            QueueFamilyIndex = _context.GraphicsFamily,
        };
        Check(_vk.CreateCommandPool(_device, in poolInfo, null, out var pool), "vkCreateCommandPool");
        _commandPool = pool;
        var allocation = new CommandBufferAllocateInfo
        {
            SType = StructureType.CommandBufferAllocateInfo,
            CommandPool = _commandPool,
            Level = CommandBufferLevel.Primary,
            CommandBufferCount = 1,
        };
        Check(_vk.AllocateCommandBuffers(_device, in allocation, out _commandBuffer), "vkAllocateCommandBuffers");
        if (_swapchain != null) _imageAvailable = _context.CreateSemaphore();

        var fenceInfo = new FenceCreateInfo
        {
            SType = StructureType.FenceCreateInfo,
            Flags = FenceCreateFlags.SignaledBit,
        };
        Check(_vk.CreateFence(_device, in fenceInfo, null, out var fence), "vkCreateFence");
        _submissionFence = fence;
    }

    private static VertexInputAttributeDescription[] TriangleAttributes(ShaderInterface shader)
    {
        // The mesh and draw data belong to the host. Check their ABI before issuing any Vulkan commands.
        if (shader.Vertex.Inputs.Length > 2 || shader.Bindings.Length != (shader.Material == null ? 0 : 1) ||
            shader.PushConstants.Length != 0 && (shader.PushConstants is not [{ Stages: ShaderStageFlags.VertexBit, Offset: 0 } draw] ||
                draw.Size != sizeof(DrawConstants) || draw.Fields is not
                [
                    { Name: "positionScale", Type: "vec2", Offset: 0 },
                    { Name: "translation", Type: "vec2", Offset: 8 },
                    { Name: "rotationScale", Type: "vec2", Offset: 16 },
                ]))
            throw new InvalidDataException("The compiled shader does not match the triangle mesh, draw or material data.");

        return shader.Vertex.Inputs.Select(input => new VertexInputAttributeDescription
        {
            Location = input.Location,
            Format = input.Format,
            Offset = (input.Name, input.Format) switch
            {
                ("position", Format.R32G32Sfloat) => 0,
                ("color", Format.R32G32B32Sfloat) => 2 * sizeof(float),
                _ => throw new InvalidDataException($"Unexpected triangle attribute '{input.Name}'."),
            },
        }).ToArray();
    }

    private void CreateMaterial()
    {
        if (Shader.Material is not { } binding) return;
        _material = Upload(Shader.CreateMaterialDefaults());
        var size = new DescriptorPoolSize { Type = binding.Type, DescriptorCount = binding.Count };
        var poolInfo = new DescriptorPoolCreateInfo
        {
            SType = StructureType.DescriptorPoolCreateInfo,
            MaxSets = 1,
            PoolSizeCount = 1,
            PPoolSizes = &size,
        };
        Check(_vk.CreateDescriptorPool(_device, in poolInfo, null, out _descriptorPool), "vkCreateDescriptorPool");
        var set = _layout!.Sets[(int)binding.Set];
        var allocate = new DescriptorSetAllocateInfo
        {
            SType = StructureType.DescriptorSetAllocateInfo,
            DescriptorPool = _descriptorPool,
            DescriptorSetCount = 1,
            PSetLayouts = &set,
        };
        Check(_vk.AllocateDescriptorSets(_device, in allocate, out _materialSet), "vkAllocateDescriptorSets");
        var buffer = new DescriptorBufferInfo
        {
            Buffer = _material.Buffer, Offset = _material.Offset, Range = _material.Size,
        };
        var write = new WriteDescriptorSet
        {
            SType = StructureType.WriteDescriptorSet,
            DstSet = _materialSet,
            DstBinding = binding.Binding,
            DescriptorType = binding.Type,
            DescriptorCount = binding.Count,
            PBufferInfo = &buffer,
        };
        _vk.UpdateDescriptorSets(_device, 1, &write, 0, null);
    }

    private void EnsurePipeline(Format format)
    {
        if (_pipeline.Handle != 0 && _pipelineFormat == format && Visible) return;
        ReleasePipeline();
        if (!Visible) return;
        try
        {
            _layout = new VulkanShaderLayout(_vk, _context.PhysicalDevice, _device, Shader);
            CreateMaterial();
            _pipeline = CreatePipeline(format);
            _pipelineFormat = format;
            var keywords = string.Join(", ", Shader.Definition.EnabledKeywords);
            Console.WriteLine($"[Shader] {Shader.Definition.Name}/{Shader.Definition.Pass} [{keywords}] · " +
                $"{Shader.Definition.Properties.Length} properties · {Shader.SetCount} sets · {Shader.PushConstants.FirstOrDefault()?.Size ?? 0} B push");
        }
        catch
        {
            ReleasePipeline();
            throw;
        }
    }

    private void ReleasePipeline()
    {
        if (_pipeline.Handle != 0) _vk.DestroyPipeline(_device, _pipeline, null);
        if (_descriptorPool.Handle != 0) _vk.DestroyDescriptorPool(_device, _descriptorPool, null);
        _layout?.Dispose();
        if (_material.Buffer.Handle != 0)
        {
            _buffers.Retire(_material, _lastSubmission);
            _buffers.Collect(_lastSubmission);
        }
        _pipeline = default;
        _descriptorPool = default;
        _materialSet = default;
        _material = default;
        _layout = null;
    }

    private Pipeline CreatePipeline(Format format)
    {
        // Maintenance5 consumes both modules synchronously. Keep no CPU bytecode cache.
        var memory = (uint*)NativeMemory.Alloc((nuint)(Variant.VertexBytes + Variant.FragmentBytes));
        try
        {
            var fragment = memory + Variant.VertexBytes / sizeof(uint);
            Variant.ReadVertex(new Span<uint>(memory, Variant.VertexBytes / sizeof(uint)));
            Variant.ReadFragment(new Span<uint>(fragment, Variant.FragmentBytes / sizeof(uint)));
            return CreatePipeline(format, memory, fragment);
        }
        finally { NativeMemory.Free(memory); }
    }

    private Pipeline CreatePipeline(Format format, uint* vertexCode, uint* fragmentCode)
    {
        fixed (VertexInputAttributeDescription* attributes = _attributes)
        fixed (byte* entry = "main\0"u8)
        {
            var vertexShader = new ShaderModuleCreateInfo
            {
                SType = StructureType.ShaderModuleCreateInfo,
                CodeSize = (nuint)Variant.VertexBytes,
                PCode = vertexCode,
            };
            var fragmentShader = vertexShader;
            fragmentShader.CodeSize = (nuint)Variant.FragmentBytes;
            fragmentShader.PCode = fragmentCode;

            var stages = new NativePair<PipelineShaderStageCreateInfo>();
            // Maintenance5 supplies SPIR-V through the shader stage's pNext chain.
            stages.First = new PipelineShaderStageCreateInfo
            {
                SType = StructureType.PipelineShaderStageCreateInfo,
                PNext = &vertexShader,
                Stage = ShaderStageFlags.VertexBit,
                PName = entry,
            };
            stages.Second = stages.First;
            stages.Second.Stage = ShaderStageFlags.FragmentBit;
            stages.Second.PNext = &fragmentShader;

            var binding = new VertexInputBindingDescription
            {
                Stride = VertexStride,
                InputRate = VertexInputRate.Vertex,
            };
            var vertexInput = new PipelineVertexInputStateCreateInfo
            {
                SType = StructureType.PipelineVertexInputStateCreateInfo,
                VertexBindingDescriptionCount = _attributes.Length == 0 ? 0u : 1u,
                PVertexBindingDescriptions = &binding,
                VertexAttributeDescriptionCount = (uint)_attributes.Length,
                PVertexAttributeDescriptions = attributes,
            };
            var assembly = new PipelineInputAssemblyStateCreateInfo
            {
                SType = StructureType.PipelineInputAssemblyStateCreateInfo,
                Topology = PrimitiveTopology.TriangleList,
            };
            var viewportState = new PipelineViewportStateCreateInfo
            {
                SType = StructureType.PipelineViewportStateCreateInfo,
                ViewportCount = 1,
                ScissorCount = 1,
            };
            var rasterization = new PipelineRasterizationStateCreateInfo
            {
                SType = StructureType.PipelineRasterizationStateCreateInfo,
                PolygonMode = PolygonMode.Fill,
                LineWidth = 1,
            };
            var multisample = new PipelineMultisampleStateCreateInfo
            {
                SType = StructureType.PipelineMultisampleStateCreateInfo,
                RasterizationSamples = SampleCountFlags.Count1Bit,
            };
            var color = new PipelineColorBlendAttachmentState
            {
                ColorWriteMask = ColorComponentFlags.RBit | ColorComponentFlags.GBit |
                                 ColorComponentFlags.BBit | ColorComponentFlags.ABit,
            };
            var blend = new PipelineColorBlendStateCreateInfo
            {
                SType = StructureType.PipelineColorBlendStateCreateInfo,
                AttachmentCount = 1,
                PAttachments = &color,
            };
            var states = new NativePair<DynamicState>
            {
                First = DynamicState.Viewport,
                Second = DynamicState.Scissor,
            };
            var dynamicState = new PipelineDynamicStateCreateInfo
            {
                SType = StructureType.PipelineDynamicStateCreateInfo,
                DynamicStateCount = 2,
                PDynamicStates = &states.First,
            };
            var rendering = new PipelineRenderingCreateInfo
            {
                SType = StructureType.PipelineRenderingCreateInfo,
                ColorAttachmentCount = 1,
                PColorAttachmentFormats = &format,
            };
            var info = new GraphicsPipelineCreateInfo
            {
                SType = StructureType.GraphicsPipelineCreateInfo,
                PNext = &rendering,
                StageCount = 2,
                PStages = &stages.First,
                PVertexInputState = &vertexInput,
                PInputAssemblyState = &assembly,
                PViewportState = &viewportState,
                PRasterizationState = &rasterization,
                PMultisampleState = &multisample,
                PColorBlendState = &blend,
                PDynamicState = &dynamicState,
                Layout = _layout!.Pipeline,
                BasePipelineIndex = -1,
            };
            Check(_vk.CreateGraphicsPipelines(_device, default, 1, in info, null, out var pipeline),
                "vkCreateGraphicsPipelines");
            return pipeline;
        }
    }

    private void RecordCommands(Image image, ImageView view, Extent2D extent, Action<CommandBuffer>? readback = null)
    {
        Check(_vk.ResetCommandBuffer(_commandBuffer, 0), "vkResetCommandBuffer");
        var beginInfo = new CommandBufferBeginInfo
        {
            SType = StructureType.CommandBufferBeginInfo,
            Flags = CommandBufferUsageFlags.OneTimeSubmitBit,
        };
        Check(_vk.BeginCommandBuffer(_commandBuffer, in beginInfo), "vkBeginCommandBuffer");

        var barrier = new ImageMemoryBarrier2
        {
            SType = StructureType.ImageMemoryBarrier2,
            SrcStageMask = PipelineStageFlags2.ColorAttachmentOutputBit,
            DstStageMask = PipelineStageFlags2.ColorAttachmentOutputBit,
            DstAccessMask = AccessFlags2.ColorAttachmentWriteBit,
            OldLayout = ImageLayout.Undefined,
            NewLayout = ImageLayout.ColorAttachmentOptimal,
            SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
            DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
            Image = image,
            SubresourceRange = VulkanSwapchain.ColorRange,
        };
        // The compositor owns the exported image between submissions. Each draw clears its contents.
        if (_shared is { Submitted: true })
        {
            barrier.SrcStageMask = PipelineStageFlags2.None;
            barrier.SrcQueueFamilyIndex = Vk.QueueFamilyExternal;
            barrier.DstQueueFamilyIndex = _context.GraphicsFamily;
        }
        var dependency = new DependencyInfo
        {
            SType = StructureType.DependencyInfo,
            ImageMemoryBarrierCount = 1,
            PImageMemoryBarriers = &barrier,
        };
        _vk.CmdPipelineBarrier2(_commandBuffer, &dependency);

        var color = new RenderingAttachmentInfo
        {
            SType = StructureType.RenderingAttachmentInfo,
            ImageView = view,
            ImageLayout = ImageLayout.ColorAttachmentOptimal,
            LoadOp = AttachmentLoadOp.Clear,
            StoreOp = AttachmentStoreOp.Store,
            ClearValue = new ClearValue { Color = Background },
        };
        var scissor = new Rect2D { Extent = extent };
        var rendering = new RenderingInfo
        {
            SType = StructureType.RenderingInfo,
            RenderArea = scissor,
            LayerCount = 1,
            ColorAttachmentCount = 1,
            PColorAttachments = &color,
        };
        _vk.CmdBeginRendering(_commandBuffer, &rendering);

        var viewport = new Viewport
        {
            Width = extent.Width,
            Height = extent.Height,
            MaxDepth = 1,
        };
        _vk.CmdSetViewport(_commandBuffer, 0, 1, &viewport);
        _vk.CmdSetScissor(_commandBuffer, 0, 1, &scissor);
        if (Visible) DrawTriangle(extent);
        _vk.CmdEndRendering(_commandBuffer);

        barrier.SrcStageMask = PipelineStageFlags2.ColorAttachmentOutputBit;
        barrier.SrcAccessMask = AccessFlags2.ColorAttachmentWriteBit;
        barrier.DstStageMask = readback == null ? PipelineStageFlags2.None : PipelineStageFlags2.CopyBit;
        barrier.DstAccessMask = readback == null ? AccessFlags2.None : AccessFlags2.TransferReadBit;
        barrier.OldLayout = ImageLayout.ColorAttachmentOptimal;
        barrier.NewLayout = _swapchain != null ? ImageLayout.PresentSrcKhr : ImageLayout.TransferSrcOptimal;
        if (_shared != null)
        {
            barrier.SrcQueueFamilyIndex = _context.GraphicsFamily;
            barrier.DstQueueFamilyIndex = Vk.QueueFamilyExternal;
        }
        _vk.CmdPipelineBarrier2(_commandBuffer, &dependency);
        readback?.Invoke(_commandBuffer);
        Check(_vk.EndCommandBuffer(_commandBuffer), "vkEndCommandBuffer");
    }

    private void DrawTriangle(Extent2D extent)
    {
        _vk.CmdBindPipeline(_commandBuffer, PipelineBindPoint.Graphics, _pipeline);
        if (Shader.Material is { } material)
        {
            var materialSet = _materialSet;
            _vk.CmdBindDescriptorSets(_commandBuffer, PipelineBindPoint.Graphics, _layout!.Pipeline,
                material.Set, 1, &materialSet, 0, null);
        }
        if (_attributes.Length != 0)
        {
            var buffer = _vertices.Buffer;
            var offset = _vertices.Offset;
            _vk.CmdBindVertexBuffers(_commandBuffer, 0, 1, &buffer, &offset);
        }
        if (Shader.PushConstants.Length != 0) PushTransform(extent);
        _vk.CmdDraw(_commandBuffer, 3, 1, 0, 0);
    }

    private void PushTransform(Extent2D extent)
    {
        var side = (float)Math.Min(extent.Width, extent.Height);
        var (sin, cos) = MathF.SinCos(Transform.RotationDegrees * (MathF.PI / 180));
        var constants = new DrawConstants
        {
            PositionScale = new(side / extent.Width, side / extent.Height),
            Translation = new(Transform.X, -Transform.Y),
            RotationScale = new(cos * Transform.Scale, sin * Transform.Scale),
        };
        var pushConstants = new PushConstantsInfo
        {
            SType = StructureType.PushConstantsInfo,
            Layout = _layout!.Pipeline,
            StageFlags = Shader.PushConstants[0].Stages,
            Size = Shader.PushConstants[0].Size,
            PValues = &constants,
        };
        _vk.CmdPushConstants2(_commandBuffer, &pushConstants);
    }

    private void Submit(Fence fence, Semaphore available, Semaphore readyToPresent)
    {
        Check(_vk.ResetFences(_device, 1, &fence), "vkResetFences");

        var wait = new SemaphoreSubmitInfo
        {
            SType = StructureType.SemaphoreSubmitInfo,
            Semaphore = available,
            StageMask = _shared == null ? PipelineStageFlags2.ColorAttachmentOutputBit : PipelineStageFlags2.AllCommandsBit,
        };
        var command = new CommandBufferSubmitInfo
        {
            SType = StructureType.CommandBufferSubmitInfo,
            CommandBuffer = _commandBuffer,
        };
        var signal = new SemaphoreSubmitInfo
        {
            SType = StructureType.SemaphoreSubmitInfo,
            Semaphore = readyToPresent,
            StageMask = PipelineStageFlags2.AllCommandsBit,
        };
        var submit = new SubmitInfo2
        {
            SType = StructureType.SubmitInfo2,
            WaitSemaphoreInfoCount = available.Handle == 0 ? 0u : 1u,
            PWaitSemaphoreInfos = &wait,
            CommandBufferInfoCount = 1,
            PCommandBufferInfos = &command,
            SignalSemaphoreInfoCount = readyToPresent.Handle == 0 ? 0u : 1u,
            PSignalSemaphoreInfos = &signal,
        };
        Check(_vk.QueueSubmit2(_context.GraphicsQueue, 1, &submit, fence), "vkQueueSubmit2");
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;

        _vk.DeviceWaitIdle(_device);
        ReleasePipeline();
        if (_buffers != null)
        {
            if (_vertices.Buffer.Handle != 0)
            {
                _buffers.Retire(_vertices, _lastSubmission);
            }
            _buffers.Collect(_lastSubmission);
            _buffers.Dispose();
        }
        _shared?.Destroy();
        _swapchain?.Dispose();
        if (_commandPool.Handle != 0)
        {
            _vk.DestroyCommandPool(_device, _commandPool, null);
        }
        if (_imageAvailable.Handle != 0)
        {
            _vk.DestroySemaphore(_device, _imageAvailable, null);
        }
        if (_submissionFence.Handle != 0)
        {
            _vk.DestroyFence(_device, _submissionFence, null);
        }
        _context.Dispose();
    }
}
