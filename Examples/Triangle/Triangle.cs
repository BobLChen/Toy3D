using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using Silk.NET.Core.Native;
using Silk.NET.Maths;
using Silk.NET.Shaderc;
using Silk.NET.Vulkan;
using Silk.NET.Vulkan.Extensions.KHR;
using Silk.NET.Windowing;
using Semaphore = Silk.NET.Vulkan.Semaphore;

namespace Toy3D.Examples;

// 从 Run 看初始化顺序，再从 DrawFrame 跟踪一帧怎样到达屏幕。
// 在本目录运行 dotnet run -c Release。两个 GLSL 着色器也在本文件中。
internal sealed unsafe class Triangle : IDisposable
{
    private static readonly uint VulkanVersion = Vk.MakeVersion(1, 4, 0);

    private readonly Vk _vk = Vk.GetApi();
    private Instance _instance;
    private KhrSurface _surfaceApi = null!;
    private SurfaceKHR _surface;
    private PhysicalDevice _physicalDevice;
    private uint _graphicsFamily;
    private uint _presentFamily;
    private Device _device;
    private Queue _graphicsQueue;
    private Queue _presentQueue;

    private KhrSwapchain _swapchainApi = null!;
    private SwapchainKHR _swapchain;
    private SwapchainImage[] _images = [];
    private Extent2D _extent;
    private bool _resizePending = true;

    // 一次只提交一帧，因此一套命令缓冲区、取图信号量和栅栏就够用。
    private CommandPool _commandPool;
    private CommandBuffer _commandBuffer;
    private Semaphore _imageAvailable;
    private Fence _submissionFence;
    private PipelineLayout _pipelineLayout;
    private Pipeline _pipeline;
    private Format _pipelineFormat;
    private bool _disposed;

    private static int Main()
    {
        try
        {
            var options = WindowOptions.DefaultVulkan;
            options.Title = "Toy3D Vulkan Triangle";
            options.Size = new Vector2D<int>(960, 540);
            options.FramesPerSecond = 60;
            options.UpdatesPerSecond = 60;

            using var window = Window.Create(options);
            window.Initialize();
            using var triangle = new Triangle();
            triangle.Run(window);
            return 0;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine(exception);
            return 1;
        }
    }

    private void Run(IWindow window)
    {
        CreateInstanceAndSurface(window);
        SelectPhysicalDevice();
        CreateDevice();
        CreateFrameResources();
        CreatePipelineLayout();

        // 首帧和窗口缩放共用同一条交换链创建路径。
        window.FramebufferResize += _ => _resizePending = true;
        window.Render += _ => DrawFrame(window);
        ExceptionDispatchInfo? frameError = null;
        window.Run(() =>
        {
            try
            {
                window.IsEventDriven = window.WindowState == WindowState.Minimized;
                window.DoEvents();
                if (!window.IsClosing)
                {
                    window.DoUpdate();
                    window.DoRender();
                }
            }
            catch (Exception exception)
            {
                // GLFW 可能从原生刷新回调进入这里。先退出事件循环，再抛出托管异常。
                frameError = ExceptionDispatchInfo.Capture(exception);
                window.Close();
            }
        });
        frameError?.Throw();
    }

    private void DrawFrame(IWindow window)
    {
        var size = window.FramebufferSize;
        if (window.WindowState == WindowState.Minimized || size.X <= 0 || size.Y <= 0)
        {
            return;
        }

        var fence = _submissionFence;
        Check(_vk.WaitForFences(_device, 1, &fence, true, ulong.MaxValue), "vkWaitForFences");
        if (_resizePending && !RecreateSwapchain(size))
        {
            return;
        }

        // 取图超时就让窗口先处理事件。只有确定要提交时才重置栅栏。
        const ulong timeoutNanoseconds = 100_000_000;
        uint imageIndex = 0;
        var result = _swapchainApi.AcquireNextImage(
            _device, _swapchain, timeoutNanoseconds, _imageAvailable, default, ref imageIndex);
        if (result is Result.Timeout or Result.NotReady)
        {
            return;
        }
        if (result == Result.ErrorOutOfDateKhr)
        {
            _resizePending = true;
            return;
        }
        if (result == Result.SuboptimalKhr)
        {
            // 已经取到图像，先完成这一帧，下一帧再重建。
            _resizePending = true;
        }
        else
        {
            Check(result, "vkAcquireNextImageKHR");
        }

        var image = _images[imageIndex];
        RecordCommands(image);
        Submit(fence, image.ReadyToPresent);
        Present(imageIndex);
    }

    #region Vulkan 实例与窗口表面

    private void CreateInstanceAndSurface(IWindow window)
    {
        var provider = window.VkSurface ?? throw new InvalidOperationException("The window has no Vulkan surface provider.");
        var extensions = provider.GetRequiredExtensions(out var extensionCount);
        var appInfo = new ApplicationInfo
        {
            SType = StructureType.ApplicationInfo,
            ApiVersion = VulkanVersion,
        };
        var createInfo = new InstanceCreateInfo
        {
            SType = StructureType.InstanceCreateInfo,
            PApplicationInfo = &appInfo,
            EnabledExtensionCount = extensionCount,
            PpEnabledExtensionNames = extensions,
        };
        _instance = CreateInstance(createInfo);

        if (!_vk.TryGetInstanceExtension(_instance, out _surfaceApi))
        {
            throw new InvalidOperationException("VK_KHR_surface is required.");
        }
        _surface = provider.Create<AllocationCallbacks>(_instance.ToHandle(), null).ToSurface();
        if (_surface.Handle == 0)
        {
            throw new InvalidOperationException("Failed to create the window's Vulkan surface.");
        }
    }

    private Instance CreateInstance(InstanceCreateInfo info)
    {
#if DEBUG
        // 校验层随 SDK 安装。检查版本后再启用，加载失败时仍可运行示例。
        var layers = Enumerate<LayerProperties>("vkEnumerateInstanceLayerProperties",
            (count, list) => _vk.EnumerateInstanceLayerProperties(count, list), optional: true);
        foreach (var layer in layers)
        {
            var name = Marshal.PtrToStringUTF8((nint)layer.LayerName);
            if (name != "VK_LAYER_KHRONOS_validation" || layer.SpecVersion < VulkanVersion)
            {
                continue;
            }

            var debugInfo = info;
            var layerName = layer.LayerName;
            debugInfo.EnabledLayerCount = 1;
            debugInfo.PpEnabledLayerNames = &layerName;
            var result = _vk.CreateInstance(in debugInfo, null, out var debugInstance);
            if (result == Result.Success)
            {
                Console.WriteLine($"Enabled {name}.");
                return debugInstance;
            }
            Console.Error.WriteLine($"Could not enable {name} ({result}).");
            break;
        }
#endif
        Check(_vk.CreateInstance(in info, null, out var instance), "vkCreateInstance");
        return instance;
    }

    #endregion

    #region 物理设备、逻辑设备与队列

    private void SelectPhysicalDevice()
    {
        var devices = Enumerate<PhysicalDevice>("vkEnumeratePhysicalDevices",
            (count, list) => _vk.EnumeratePhysicalDevices(_instance, count, list));
        foreach (var device in devices)
        {
            _vk.GetPhysicalDeviceProperties(device, out var properties);
            if (properties.ApiVersion < VulkanVersion || !SupportsTriangle(device) ||
                !TryFindQueues(device, out var graphics, out var present))
            {
                continue;
            }

            var discrete = properties.DeviceType == PhysicalDeviceType.DiscreteGpu;
            if (_physicalDevice.Handle == 0 || discrete)
            {
                _physicalDevice = device;
                _graphicsFamily = graphics;
                _presentFamily = present;
            }
            if (discrete)
            {
                break;
            }
        }

        if (_physicalDevice.Handle == 0)
        {
            throw new InvalidOperationException("No Vulkan 1.4 device supports the triangle and window presentation.");
        }
        _vk.GetPhysicalDeviceProperties(_physicalDevice, out var selected);
        Console.WriteLine($"Vulkan 1.4 | {Marshal.PtrToStringUTF8((nint)selected.DeviceName)}");
    }

    private bool SupportsTriangle(PhysicalDevice device)
    {
        var extensions = Enumerate<ExtensionProperties>("vkEnumerateDeviceExtensionProperties",
            (count, list) => _vk.EnumerateDeviceExtensionProperties(device, (byte*)null, count, list));
        if (!extensions.Any(extension => Marshal.PtrToStringUTF8((nint)extension.ExtensionName) == KhrSwapchain.ExtensionName))
        {
            return false;
        }

        // pNext 将不同版本的特性结构串起来。查询返回显卡支持的能力。
        var features14 = new PhysicalDeviceVulkan14Features
        {
            SType = StructureType.PhysicalDeviceVulkan14Features,
        };
        var features13 = new PhysicalDeviceVulkan13Features
        {
            SType = StructureType.PhysicalDeviceVulkan13Features,
            PNext = &features14,
        };
        var features = new PhysicalDeviceFeatures2
        {
            SType = StructureType.PhysicalDeviceFeatures2,
            PNext = &features13,
        };
        _vk.GetPhysicalDeviceFeatures2(device, &features);
        return features13.DynamicRendering && features13.Synchronization2 &&
               features14.Maintenance5 && features14.Maintenance6;
    }

    private bool TryFindQueues(PhysicalDevice device, out uint graphics, out uint present)
    {
        graphics = present = Vk.QueueFamilyIgnored;
        uint count = 0;
        _vk.GetPhysicalDeviceQueueFamilyProperties(device, &count, null);
        var families = new QueueFamilyProperties[count];
        fixed (QueueFamilyProperties* properties = families)
        {
            _vk.GetPhysicalDeviceQueueFamilyProperties(device, &count, properties);
        }

        // 优先找既能绘制又能呈现的队列族，也允许两种工作分属不同队列族。
        for (uint i = 0; i < count; i++)
        {
            if (families[i].QueueCount == 0)
            {
                continue;
            }

            Check(_surfaceApi.GetPhysicalDeviceSurfaceSupport(device, i, _surface, out var canPresent),
                "vkGetPhysicalDeviceSurfaceSupportKHR");
            var canDraw = (families[i].QueueFlags & QueueFlags.GraphicsBit) != 0;
            if (canDraw && canPresent)
            {
                graphics = present = i;
                return true;
            }
            if (canDraw && graphics == Vk.QueueFamilyIgnored)
            {
                graphics = i;
            }
            if (canPresent && present == Vk.QueueFamilyIgnored)
            {
                present = i;
            }
        }

        return graphics != Vk.QueueFamilyIgnored && present != Vk.QueueFamilyIgnored;
    }

    private void CreateDevice()
    {
        float priority = 1;
        DeviceQueueCreateInfo* queues = stackalloc DeviceQueueCreateInfo[2];
        queues[0] = new DeviceQueueCreateInfo
        {
            SType = StructureType.DeviceQueueCreateInfo,
            QueueFamilyIndex = _graphicsFamily,
            QueueCount = 1,
            PQueuePriorities = &priority,
        };
        queues[1] = queues[0];
        queues[1].QueueFamilyIndex = _presentFamily;

        // 创建设备时用一条新的特性链，只请求绘制路径实际用到的四项。
        var features14 = new PhysicalDeviceVulkan14Features
        {
            SType = StructureType.PhysicalDeviceVulkan14Features,
            Maintenance5 = true,
            Maintenance6 = true,
        };
        var features13 = new PhysicalDeviceVulkan13Features
        {
            SType = StructureType.PhysicalDeviceVulkan13Features,
            PNext = &features14,
            DynamicRendering = true,
            Synchronization2 = true,
        };
        fixed (byte* swapchainName = "VK_KHR_swapchain\0"u8)
        {
            var extension = swapchainName;
            var info = new DeviceCreateInfo
            {
                SType = StructureType.DeviceCreateInfo,
                PNext = &features13,
                QueueCreateInfoCount = _graphicsFamily == _presentFamily ? 1u : 2u,
                PQueueCreateInfos = queues,
                EnabledExtensionCount = 1,
                PpEnabledExtensionNames = &extension,
            };
            Check(_vk.CreateDevice(_physicalDevice, in info, null, out var device), "vkCreateDevice");
            _device = device;
        }

        if (!_vk.TryGetDeviceExtension(_instance, _device, out _swapchainApi))
        {
            throw new InvalidOperationException("Failed to load VK_KHR_swapchain.");
        }
        _vk.GetDeviceQueue(_device, _graphicsFamily, 0, out _graphicsQueue);
        _vk.GetDeviceQueue(_device, _presentFamily, 0, out _presentQueue);
    }

    #endregion

    #region 命令缓冲区与同步对象

    private void CreateFrameResources()
    {
        var poolInfo = new CommandPoolCreateInfo
        {
            SType = StructureType.CommandPoolCreateInfo,
            Flags = CommandPoolCreateFlags.ResetCommandBufferBit,
            QueueFamilyIndex = _graphicsFamily,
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
        _imageAvailable = CreateSemaphore();

        var fenceInfo = new FenceCreateInfo
        {
            SType = StructureType.FenceCreateInfo,
            Flags = FenceCreateFlags.SignaledBit,
        };
        Check(_vk.CreateFence(_device, in fenceInfo, null, out var fence), "vkCreateFence");
        _submissionFence = fence;
    }

    private Semaphore CreateSemaphore()
    {
        var info = new SemaphoreCreateInfo { SType = StructureType.SemaphoreCreateInfo };
        Check(_vk.CreateSemaphore(_device, in info, null, out var semaphore), "vkCreateSemaphore");
        return semaphore;
    }

    #endregion

    #region 交换链与图像视图

    private struct SwapchainImage
    {
        public Image Handle;
        public ImageView View;
        public Semaphore ReadyToPresent;
    }

    private static ImageSubresourceRange ColorRange => new()
    {
        AspectMask = ImageAspectFlags.ColorBit,
        LevelCount = 1,
        LayerCount = 1,
    };

    private static readonly CompositeAlphaFlagsKHR[] AlphaModes =
    [
        CompositeAlphaFlagsKHR.OpaqueBitKhr,
        CompositeAlphaFlagsKHR.PreMultipliedBitKhr,
        CompositeAlphaFlagsKHR.PostMultipliedBitKhr,
        CompositeAlphaFlagsKHR.InheritBitKhr,
    ];

    private bool RecreateSwapchain(Vector2D<int> size)
    {
        Check(_surfaceApi.GetPhysicalDeviceSurfaceCapabilities(_physicalDevice, _surface, out var capabilities),
            "vkGetPhysicalDeviceSurfaceCapabilitiesKHR");
        var extent = capabilities.CurrentExtent;
        if (extent.Width == uint.MaxValue)
        {
            extent.Width = Math.Clamp((uint)size.X, capabilities.MinImageExtent.Width, capabilities.MaxImageExtent.Width);
            extent.Height = Math.Clamp((uint)size.Y, capabilities.MinImageExtent.Height, capabilities.MaxImageExtent.Height);
        }
        if (extent.Width == 0 || extent.Height == 0)
        {
            return false;
        }

        var formats = Enumerate<SurfaceFormatKHR>("vkGetPhysicalDeviceSurfaceFormatsKHR",
            (count, list) => _surfaceApi.GetPhysicalDeviceSurfaceFormats(_physicalDevice, _surface, count, list));
        var format = ChooseSurfaceFormat(formats);
        var imageCount = capabilities.MinImageCount + 1;
        if (capabilities.MaxImageCount != 0)
        {
            imageCount = Math.Min(imageCount, capabilities.MaxImageCount);
        }

        var alpha = AlphaModes.First(mode => (capabilities.SupportedCompositeAlpha & mode) != 0);
        uint* queueFamilies = stackalloc uint[] { _graphicsFamily, _presentFamily };
        var shared = _graphicsFamily != _presentFamily;
        var createInfo = new SwapchainCreateInfoKHR
        {
            SType = StructureType.SwapchainCreateInfoKhr,
            Surface = _surface,
            OldSwapchain = _swapchain,
            MinImageCount = imageCount,
            ImageFormat = format.Format,
            ImageColorSpace = format.ColorSpace,
            ImageExtent = extent,
            ImageArrayLayers = 1,
            ImageUsage = ImageUsageFlags.ColorAttachmentBit,
            ImageSharingMode = shared ? SharingMode.Concurrent : SharingMode.Exclusive,
            QueueFamilyIndexCount = shared ? 2u : 0u,
            PQueueFamilyIndices = shared ? queueFamilies : null,
            PreTransform = capabilities.CurrentTransform,
            CompositeAlpha = alpha,
            PresentMode = PresentModeKHR.FifoKhr,
            Clipped = true,
        };

        if (_swapchain.Handle != 0)
        {
            Check(_vk.DeviceWaitIdle(_device), "vkDeviceWaitIdle");
        }

        var result = _swapchainApi.CreateSwapchain(_device, in createInfo, null, out var replacement);
        // 传入 OldSwapchain 后，即使新交换链创建失败，旧交换链也已经退役。
        DestroySwapchain();
        if (result == Result.ErrorOutOfDateKhr)
        {
            return false;
        }
        Check(result, "vkCreateSwapchainKHR");

        _swapchain = replacement;
        _extent = extent;
        CreateSwapchainImages(format.Format);
        // 视口和裁剪区域在录制命令时设置。只改变尺寸可以复用同一条管线。
        EnsurePipeline(format.Format);
        _resizePending = false;
        return true;
    }

    private static SurfaceFormatKHR ChooseSurfaceFormat(SurfaceFormatKHR[] formats)
    {
        if (formats.Length == 0)
        {
            throw new InvalidOperationException("The surface has no supported Vulkan formats.");
        }

        foreach (var format in formats)
        {
            if (format.Format == Format.B8G8R8A8Srgb && format.ColorSpace == ColorSpaceKHR.SpaceSrgbNonlinearKhr)
            {
                return format;
            }
        }
        var fallback = formats[0];
        if (fallback.Format == Format.Undefined)
        {
            fallback.Format = Format.B8G8R8A8Srgb;
        }
        return fallback;
    }

    private void CreateSwapchainImages(Format format)
    {
        var images = Enumerate<Image>("vkGetSwapchainImagesKHR",
            (count, list) => _swapchainApi.GetSwapchainImages(_device, _swapchain, count, list));
        _images = new SwapchainImage[images.Length];
        for (var i = 0; i < images.Length; i++)
        {
            ref var image = ref _images[i];
            image.Handle = images[i];
            var info = new ImageViewCreateInfo
            {
                SType = StructureType.ImageViewCreateInfo,
                Image = image.Handle,
                ViewType = ImageViewType.Type2D,
                Format = format,
                SubresourceRange = ColorRange,
            };
            Check(_vk.CreateImageView(_device, in info, null, out var view), "vkCreateImageView");
            image.View = view;
            // 每张图像单独持有呈现信号量，下次取回这张图像时才能安全复用。
            image.ReadyToPresent = CreateSemaphore();
        }
    }

    #endregion

    #region GLSL 与 SPIR-V

    // gl_VertexIndex 依次为 0、1、2。三个顶点的位置和颜色直接保存在着色器中。
    private static ReadOnlySpan<byte> VertexSource => """
        #version 450

        layout(location = 0) out vec3 vertexColor;

        layout(push_constant, std430) uniform DrawConstants
        {
            vec2 positionScale;
        } drawConstants;

        const vec2 positions[] = vec2[](
            vec2(0.00, -0.69),
            vec2(0.71, 0.54),
            vec2(-0.71, 0.54)
        );

        const vec3 colors[] = vec3[](
            vec3(0.20, 0.53, 1.00),
            vec3(0.13, 0.88, 0.49),
            vec3(1.00, 0.16, 0.31)
        );

        void main()
        {
            gl_Position = vec4(positions[gl_VertexIndex] * drawConstants.positionScale, 0.0, 1.0);
            vertexColor = colors[gl_VertexIndex];
        }
        """u8;

    // 光栅化阶段对三个顶点的颜色插值，片元着色器把结果写入颜色附件。
    private static ReadOnlySpan<byte> FragmentSource => """
        #version 450

        layout(location = 0) in vec3 vertexColor;
        layout(location = 0) out vec4 outputColor;

        void main()
        {
            outputColor = vec4(vertexColor, 1.0);
        }
        """u8;

    private static uint[] CompileShader(ReadOnlySpan<byte> source, ShaderKind stage, string name)
    {
        using var shaderc = Shaderc.GetApi();
        var compiler = shaderc.CompilerInitialize();
        var options = shaderc.CompileOptionsInitialize();
        CompilationResult* result = null;
        try
        {
            if (compiler == null || options == null)
            {
                throw new InvalidOperationException("Failed to initialize Shaderc.");
            }

            shaderc.CompileOptionsSetTargetEnv(options, TargetEnv.Vulkan, VulkanVersion);
            fixed (byte* text = source)
            {
                result = shaderc.CompileIntoSpv(compiler, text, (nuint)source.Length, stage, name, "main", options);
            }
            if (result == null)
            {
                throw new InvalidOperationException($"Shaderc returned no result for {name}.");
            }
            if (shaderc.ResultGetCompilationStatus(result) != CompilationStatus.Success)
            {
                throw new InvalidOperationException(shaderc.ResultGetErrorMessageS(result));
            }

            // Shaderc 拥有结果内存。释放之前把 SPIR-V 复制为 Vulkan 使用的 32 位字序列。
            int wordCount = checked((int)(shaderc.ResultGetLength(result) / sizeof(uint)));
            return new ReadOnlySpan<uint>(shaderc.ResultGetBytes(result), wordCount).ToArray();
        }
        finally
        {
            if (result != null)
            {
                shaderc.ResultRelease(result);
            }
            if (options != null)
            {
                shaderc.CompileOptionsRelease(options);
            }
            if (compiler != null)
            {
                shaderc.CompilerRelease(compiler);
            }
        }
    }

    #endregion

    #region 图形管线

    private void CreatePipelineLayout()
    {
        var pushConstantRange = new PushConstantRange
        {
            StageFlags = ShaderStageFlags.VertexBit,
            Size = (uint)sizeof(Vector2D<float>),
        };
        var layoutInfo = new PipelineLayoutCreateInfo
        {
            SType = StructureType.PipelineLayoutCreateInfo,
            PushConstantRangeCount = 1,
            PPushConstantRanges = &pushConstantRange,
        };
        Check(_vk.CreatePipelineLayout(_device, in layoutInfo, null, out var layout), "vkCreatePipelineLayout");
        _pipelineLayout = layout;
    }

    private void EnsurePipeline(Format format)
    {
        if (_pipeline.Handle != 0 && _pipelineFormat == format)
        {
            return;
        }

        var pipeline = CreatePipeline(format);
        if (_pipeline.Handle != 0)
        {
            _vk.DestroyPipeline(_device, _pipeline, null);
        }
        _pipeline = pipeline;
        _pipelineFormat = format;
    }

    private Pipeline CreatePipeline(Format format)
    {
        var vertexWords = CompileShader(VertexSource, ShaderKind.VertexShader, "triangle.vert");
        var fragmentWords = CompileShader(FragmentSource, ShaderKind.FragmentShader, "triangle.frag");
        fixed (uint* vertexCode = vertexWords, fragmentCode = fragmentWords)
        fixed (byte* entry = "main\0"u8)
        {
            var vertexShader = new ShaderModuleCreateInfo
            {
                SType = StructureType.ShaderModuleCreateInfo,
                CodeSize = (nuint)vertexWords.Length * sizeof(uint),
                PCode = vertexCode,
            };
            var fragmentShader = vertexShader;
            fragmentShader.CodeSize = (nuint)fragmentWords.Length * sizeof(uint);
            fragmentShader.PCode = fragmentCode;

            PipelineShaderStageCreateInfo* stages = stackalloc PipelineShaderStageCreateInfo[2];
            // Maintenance5 允许通过各阶段的 pNext 直接传递 SPIR-V。
            stages[0] = new PipelineShaderStageCreateInfo
            {
                SType = StructureType.PipelineShaderStageCreateInfo,
                PNext = &vertexShader,
                Stage = ShaderStageFlags.VertexBit,
                PName = entry,
            };
            stages[1] = stages[0];
            stages[1].Stage = ShaderStageFlags.FragmentBit;
            stages[1].PNext = &fragmentShader;

            var vertexInput = new PipelineVertexInputStateCreateInfo
            {
                SType = StructureType.PipelineVertexInputStateCreateInfo,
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
            DynamicState* states = stackalloc DynamicState[] { DynamicState.Viewport, DynamicState.Scissor };
            var dynamicState = new PipelineDynamicStateCreateInfo
            {
                SType = StructureType.PipelineDynamicStateCreateInfo,
                DynamicStateCount = 2,
                PDynamicStates = states,
            };
            // 动态渲染只需在管线中声明附件格式，具体的图像视图在绘制时绑定。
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
                PStages = stages,
                PVertexInputState = &vertexInput,
                PInputAssemblyState = &assembly,
                PViewportState = &viewportState,
                PRasterizationState = &rasterization,
                PMultisampleState = &multisample,
                PColorBlendState = &blend,
                PDynamicState = &dynamicState,
                Layout = _pipelineLayout,
                BasePipelineIndex = -1,
            };
            Check(_vk.CreateGraphicsPipelines(_device, default, 1, in info, null, out var pipeline),
                "vkCreateGraphicsPipelines");
            return pipeline;
        }
    }

    #endregion

    #region 录制、提交与呈现

    private void RecordCommands(SwapchainImage image)
    {
        Check(_vk.ResetCommandBuffer(_commandBuffer, 0), "vkResetCommandBuffer");
        var beginInfo = new CommandBufferBeginInfo
        {
            SType = StructureType.CommandBufferBeginInfo,
            Flags = CommandBufferUsageFlags.OneTimeSubmitBit,
        };
        Check(_vk.BeginCommandBuffer(_commandBuffer, in beginInfo), "vkBeginCommandBuffer");

        // 每帧都清屏，可以丢弃旧内容。先将图像切到颜色附件布局。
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
            Image = image.Handle,
            SubresourceRange = ColorRange,
        };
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
            ImageView = image.View,
            ImageLayout = ImageLayout.ColorAttachmentOptimal,
            LoadOp = AttachmentLoadOp.Clear,
            StoreOp = AttachmentStoreOp.Store,
            ClearValue = new ClearValue { Color = new ClearColorValue(0.012f, 0.020f, 0.033f, 1) },
        };
        var scissor = new Rect2D { Extent = _extent };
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
            Width = _extent.Width,
            Height = _extent.Height,
            MaxDepth = 1,
        };
        _vk.CmdSetViewport(_commandBuffer, 0, 1, &viewport);
        _vk.CmdSetScissor(_commandBuffer, 0, 1, &scissor);
        _vk.CmdBindPipeline(_commandBuffer, PipelineBindPoint.Graphics, _pipeline);

        // 把三角形限制在居中的正方形内。Maintenance6 将缩放比例传给顶点着色器。
        var side = (float)Math.Min(_extent.Width, _extent.Height);
        var positionScale = new Vector2D<float>(side / _extent.Width, side / _extent.Height);
        var pushConstants = new PushConstantsInfo
        {
            SType = StructureType.PushConstantsInfo,
            Layout = _pipelineLayout,
            StageFlags = ShaderStageFlags.VertexBit,
            Size = (uint)sizeof(Vector2D<float>),
            PValues = &positionScale,
        };
        _vk.CmdPushConstants2(_commandBuffer, &pushConstants);
        _vk.CmdDraw(_commandBuffer, 3, 1, 0, 0);
        _vk.CmdEndRendering(_commandBuffer);

        // 颜色写入完成后切到呈现布局，呈现队列会等待本次提交发出的信号量。
        barrier.SrcAccessMask = AccessFlags2.ColorAttachmentWriteBit;
        barrier.DstStageMask = PipelineStageFlags2.None;
        barrier.DstAccessMask = AccessFlags2.None;
        barrier.OldLayout = ImageLayout.ColorAttachmentOptimal;
        barrier.NewLayout = ImageLayout.PresentSrcKhr;
        _vk.CmdPipelineBarrier2(_commandBuffer, &dependency);
        Check(_vk.EndCommandBuffer(_commandBuffer), "vkEndCommandBuffer");
    }

    private void Submit(Fence fence, Semaphore readyToPresent)
    {
        Check(_vk.ResetFences(_device, 1, &fence), "vkResetFences");

        var wait = new SemaphoreSubmitInfo
        {
            SType = StructureType.SemaphoreSubmitInfo,
            Semaphore = _imageAvailable,
            StageMask = PipelineStageFlags2.ColorAttachmentOutputBit,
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
            WaitSemaphoreInfoCount = 1,
            PWaitSemaphoreInfos = &wait,
            CommandBufferInfoCount = 1,
            PCommandBufferInfos = &command,
            SignalSemaphoreInfoCount = 1,
            PSignalSemaphoreInfos = &signal,
        };
        Check(_vk.QueueSubmit2(_graphicsQueue, 1, &submit, fence), "vkQueueSubmit2");
    }

    private void Present(uint imageIndex)
    {
        var swapchain = _swapchain;
        var readyToPresent = _images[imageIndex].ReadyToPresent;
        var present = new PresentInfoKHR
        {
            SType = StructureType.PresentInfoKhr,
            WaitSemaphoreCount = 1,
            PWaitSemaphores = &readyToPresent,
            SwapchainCount = 1,
            PSwapchains = &swapchain,
            PImageIndices = &imageIndex,
        };
        var result = _swapchainApi.QueuePresent(_presentQueue, in present);
        if (result is Result.ErrorOutOfDateKhr or Result.SuboptimalKhr)
        {
            _resizePending = true;
            return;
        }
        Check(result, "vkQueuePresentKHR");
    }

    #endregion

    #region 资源释放

    private void DestroySwapchain()
    {
        foreach (var image in _images)
        {
            if (image.ReadyToPresent.Handle != 0)
            {
                _vk.DestroySemaphore(_device, image.ReadyToPresent, null);
            }
            if (image.View.Handle != 0)
            {
                _vk.DestroyImageView(_device, image.View, null);
            }
        }
        _images = [];

        if (_swapchain.Handle != 0)
        {
            _swapchainApi.DestroySwapchain(_device, _swapchain, null);
            _swapchain = default;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;

        // 初始化中途失败时只清理创建成功的对象。窗口在这些资源之后释放。
        if (_device.Handle != 0)
        {
            _vk.DeviceWaitIdle(_device);
            DestroySwapchain();
            if (_pipeline.Handle != 0)
            {
                _vk.DestroyPipeline(_device, _pipeline, null);
            }
            if (_pipelineLayout.Handle != 0)
            {
                _vk.DestroyPipelineLayout(_device, _pipelineLayout, null);
            }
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
            _swapchainApi?.Dispose();
            _vk.DestroyDevice(_device, null);
        }
        if (_surface.Handle != 0)
        {
            _surfaceApi.DestroySurface(_instance, _surface, null);
        }
        _surfaceApi?.Dispose();
        if (_instance.Handle != 0)
        {
            _vk.DestroyInstance(_instance, null);
        }
        _vk.Dispose();
    }

    #endregion

    #region Vulkan 返回值与列表查询

    private delegate Result Query<T>(uint* count, T* items) where T : unmanaged;

    private static void Check(Result result, string operation)
    {
        if (result != Result.Success)
        {
            throw new InvalidOperationException($"{operation} returned {result}.");
        }
    }

    private static T[] Enumerate<T>(string operation, Query<T> query, bool optional = false) where T : unmanaged
    {
        // Vulkan 先返回数量，再填充数组。两次调用之间列表可能增长，遇到 Incomplete 时重新查询。
        var result = Result.Incomplete;
        for (var attempt = 0; attempt < 3 && result == Result.Incomplete; attempt++)
        {
            uint count = 0;
            result = query(&count, null);
            if (result != Result.Success)
            {
                continue;
            }
            if (count == 0)
            {
                return [];
            }

            var items = new T[count];
            fixed (T* list = items)
            {
                result = query(&count, list);
            }
            if (result == Result.Success)
            {
                return count == items.Length ? items : items[..(int)count];
            }
        }

        if (optional)
        {
            Console.Error.WriteLine($"[Vulkan diagnostics] {operation} returned {result}.");
            return [];
        }
        throw new InvalidOperationException($"{operation} returned {result}.");
    }

    #endregion
}
