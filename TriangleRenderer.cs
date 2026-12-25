using System.Runtime.InteropServices;
using System.Text.Json;
using Silk.NET.Core.Native;
using Silk.NET.Maths;
using Silk.NET.Vulkan;
using Silk.NET.Vulkan.Extensions.KHR;
using Silk.NET.Windowing;
using Semaphore = Silk.NET.Vulkan.Semaphore;

namespace Toy3D;

internal sealed unsafe partial class TriangleRenderer : IDisposable
{
    private readonly IWindow _window;
    private readonly Vk _vk;
    private readonly VulkanProfileConfiguration _profileConfiguration;
    private Instance _instance;
    private KhrSurface _surfaceApi = null!;
    private SurfaceKHR _surface;
    private PhysicalDevice _physicalDevice;
    private uint _graphicsFamily;
    private uint _presentFamily;
    private Device _device;
    private KhrSwapchain _swapchainApi = null!;
    private Queue _graphicsQueue;
    private Queue _presentQueue;

    private CommandPool _commandPool;
    private CommandBuffer _commandBuffer;
    private Semaphore _imageAvailable;
    private Fence _submissionFence;
    private PipelineLayout _pipelineLayout;
    private Pipeline _pipeline;
    private Format _pipelineFormat;

    private SwapchainKHR _swapchain;
    private Extent2D _extent;
    private SwapchainImage[] _images = [];
    private bool _resizePending = true;
    private bool _disposed;

    public string DeviceName { get; private set; } = string.Empty;

    public static TriangleRenderer Create(IWindow window)
    {
        var profileConfiguration = VulkanProfileConfiguration.Load();
#if DEBUG
        try
        {
            return new TriangleRenderer(window, profileConfiguration, enableDiagnostics: true);
        }
        catch (DebugInitializationException exception)
        {
            Console.Error.WriteLine($"[Vulkan diagnostics] {exception.Message} Retrying with diagnostics disabled.");
        }
#endif
        return new TriangleRenderer(window, profileConfiguration, enableDiagnostics: false);
    }

    private TriangleRenderer(IWindow window, VulkanProfileConfiguration profileConfiguration, bool enableDiagnostics)
    {
        _window = window;
        _profileConfiguration = profileConfiguration;
        _vk = Vk.GetApi();
#if DEBUG
        _enableDiagnostics = enableDiagnostics;
#endif

        try
        {
            CreateInstanceAndSurface();
            var (profile, availableExtensions) = SelectPhysicalDevice();
            CreateDevice(profile, availableExtensions);
            CreateFrameResources();
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public void FramebufferResized(Vector2D<int> _) => _resizePending = true;

    public void Render(double _)
    {
        var size = _window.FramebufferSize;
        if (_disposed || _window.WindowState == WindowState.Minimized || size.X <= 0 || size.Y <= 0)
        {
            return;
        }

        if (_resizePending && !RecreateSwapchain(size))
        {
            return;
        }

        var fence = _submissionFence;
        Check(_vk.WaitForFences(_device, 1, &fence, true, ulong.MaxValue), "vkWaitForFences");

        uint imageIndex = 0;
        var acquired = _swapchainApi.AcquireNextImage(
            _device, _swapchain, ulong.MaxValue, _imageAvailable, default, &imageIndex);
        if (acquired == Result.ErrorOutOfDateKhr)
        {
            _resizePending = true;
            return;
        }
        if (acquired != Result.SuboptimalKhr)
        {
            Check(acquired, "vkAcquireNextImageKHR");
        }

        var image = _images[imageIndex];
        RecordCommands(image);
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
        // A present semaphore can be reused when its swapchain image is acquired again.
        var signal = new SemaphoreSubmitInfo
        {
            SType = StructureType.SemaphoreSubmitInfo,
            Semaphore = image.ReadyToPresent,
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

        var swapchain = _swapchain;
        var readyToPresent = image.ReadyToPresent;
        var present = new PresentInfoKHR
        {
            SType = StructureType.PresentInfoKhr,
            WaitSemaphoreCount = 1,
            PWaitSemaphores = &readyToPresent,
            SwapchainCount = 1,
            PSwapchains = &swapchain,
            PImageIndices = &imageIndex,
        };
        var presented = _swapchainApi.QueuePresent(_presentQueue, in present);
        if (presented is Result.ErrorOutOfDateKhr or Result.SuboptimalKhr)
        {
            _resizePending = true;
        }
        else
        {
            Check(presented, "vkQueuePresentKHR");
            _resizePending |= acquired == Result.SuboptimalKhr;
        }
    }

    private void CreateInstanceAndSurface()
    {
        var provider = _window.VkSurface ?? throw new InvalidOperationException("The window has no Vulkan surface provider.");
        var extensions = provider.GetRequiredExtensions(out var extensionCount);
        var appInfo = new ApplicationInfo
        {
            SType = StructureType.ApplicationInfo,
            ApiVersion = _profileConfiguration.ApiVersion,
        };
        var createInfo = new InstanceCreateInfo
        {
            SType = StructureType.InstanceCreateInfo,
            PApplicationInfo = &appInfo,
            EnabledExtensionCount = extensionCount,
            PpEnabledExtensionNames = extensions,
        };
        Instance instance;
#if DEBUG
        var result = _enableDiagnostics
            ? CreateDebugInstance(in createInfo, out instance)
            : _vk.CreateInstance(in createInfo, null, out instance);
        CheckDebugInitialization(result, $"vkCreateInstance (Vulkan {_profileConfiguration.ApiVersionText})", _instanceDiagnosticsActive);
#else
        Check(_vk.CreateInstance(in createInfo, null, out instance), $"vkCreateInstance (Vulkan {_profileConfiguration.ApiVersionText})");
#endif
        _instance = instance;
#if DEBUG
        if (_enableDiagnostics)
        {
            CreateDebugMessenger();
        }
#endif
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

    private (VulkanDeviceProfile Profile, HashSet<string> Extensions) SelectPhysicalDevice()
    {
        uint count = 0;
        Check(_vk.EnumeratePhysicalDevices(_instance, &count, null), "vkEnumeratePhysicalDevices");
        var devices = new PhysicalDevice[count];
        fixed (PhysicalDevice* deviceList = devices)
        {
            Check(_vk.EnumeratePhysicalDevices(_instance, &count, deviceList), "vkEnumeratePhysicalDevices");
        }

        (VulkanDeviceProfile, HashSet<string>)? selected = null;
        foreach (var device in devices.AsSpan(0, (int)count))
        {
            _vk.GetPhysicalDeviceProperties(device, out var properties);
            if (properties.ApiVersion < _profileConfiguration.ApiVersion)
            {
                continue;
            }

            var extensions = GetDeviceExtensions(device);
            var name = Marshal.PtrToStringUTF8((nint)properties.DeviceName) ?? "Vulkan GPU";
            var profile = SelectDeviceProfile(device, name, extensions);
            if (profile is null || !TryFindQueues(device, out var graphicsFamily, out var presentFamily))
            {
                continue;
            }

            uint formatCount = 0;
            Check(_surfaceApi.GetPhysicalDeviceSurfaceFormats(device, _surface, ref formatCount, null),
                "vkGetPhysicalDeviceSurfaceFormatsKHR");
            if (formatCount == 0)
            {
                continue;
            }

            var discrete = properties.DeviceType == PhysicalDeviceType.DiscreteGpu;
            if (_physicalDevice.Handle == 0 || discrete)
            {
                _physicalDevice = device;
                _graphicsFamily = graphicsFamily;
                _presentFamily = presentFamily;
                DeviceName = name;
                selected = (profile, extensions);
            }
            if (discrete)
            {
                break;
            }
        }

        return selected ?? throw new InvalidOperationException(
            $"A Vulkan {_profileConfiguration.ApiVersionText} device with presentation and a configured profile is required.");
    }

    private VulkanDeviceProfile? SelectDeviceProfile(PhysicalDevice device, string name, IReadOnlySet<string> extensions)
    {
        var features = default(VulkanFeatureChain);
        VulkanFeatureChain.Link(&features, extensions);
        _vk.GetPhysicalDeviceFeatures2(device, &features.Core);

        var mesh = new PhysicalDeviceMeshShaderPropertiesEXT { SType = StructureType.PhysicalDeviceMeshShaderPropertiesExt };
        var vulkan14 = new PhysicalDeviceVulkan14Properties
        {
            SType = StructureType.PhysicalDeviceVulkan14Properties,
            PNext = extensions.Contains(VulkanFeatureChain.MeshShaderExtension) ? &mesh : null,
        };
        var properties = new PhysicalDeviceProperties2 { SType = StructureType.PhysicalDeviceProperties2, PNext = &vulkan14 };
        _vk.GetPhysicalDeviceProperties2(device, &properties);
        var limits = new VulkanLimits(properties.Properties.Limits.MaxBoundDescriptorSets,
            properties.Properties.Limits.TimestampComputeAndGraphics, mesh.MaxMeshWorkGroupInvocations, vulkan14.MaxPushDescriptors);

        foreach (var profile in _profileConfiguration.Profiles)
        {
            var missing = profile.MissingRequirement(extensions, &features, limits);
            if (missing is null)
            {
                return profile;
            }
            Console.WriteLine($"[Vulkan profiles] {name} does not satisfy {profile.Name}: {missing}.");
        }
        return null;
    }

    private HashSet<string> GetDeviceExtensions(PhysicalDevice device)
    {
        uint count = 0;
        Check(_vk.EnumerateDeviceExtensionProperties(device, (byte*)null, &count, null),
            "vkEnumerateDeviceExtensionProperties");
        var extensions = new ExtensionProperties[count];
        fixed (ExtensionProperties* extensionList = extensions)
        {
            Check(_vk.EnumerateDeviceExtensionProperties(device, (byte*)null, &count, extensionList),
                "vkEnumerateDeviceExtensionProperties");
            return ReadExtensionNames(extensionList, count);
        }
    }

    private static HashSet<string> ReadExtensionNames(ExtensionProperties* extensions, uint count)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < count; i++)
        {
            var name = Marshal.PtrToStringUTF8((nint)extensions[i].ExtensionName);
            if (name is not null)
            {
                names.Add(name);
            }
        }
        return names;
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

    private void CreateDevice(VulkanDeviceProfile profile, IReadOnlySet<string> availableExtensions)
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
        var features = default(VulkanFeatureChain);
        VulkanFeatureChain.Link(&features, profile.Extensions);
        foreach (var feature in profile.Features)
        {
            VulkanFeatureChain.Get(&features, feature) = true;
        }

        var extensions = profile.Extensions.ToArray();
        var nativeExtensions = SilkMarshal.StringArrayToPtr(extensions, NativeStringEncoding.UTF8);
        try
        {
            var createInfo = new DeviceCreateInfo
            {
                SType = StructureType.DeviceCreateInfo,
                PNext = &features.Core,
                QueueCreateInfoCount = _graphicsFamily == _presentFamily ? 1u : 2u,
                PQueueCreateInfos = queues,
                EnabledExtensionCount = (uint)extensions.Length,
                PpEnabledExtensionNames = (byte**)nativeExtensions,
            };
            Device device;
#if DEBUG
            var result = _enableDiagnostics
                ? CreateDebugDevice(in createInfo, availableExtensions, out device)
                : _vk.CreateDevice(_physicalDevice, in createInfo, null, out device);
            CheckDebugInitialization(result, "vkCreateDevice", _instanceDiagnosticsActive || _deviceDiagnosticsActive);
#else
            Check(_vk.CreateDevice(_physicalDevice, in createInfo, null, out device), "vkCreateDevice");
#endif
            _device = device;
        }
        finally
        {
            SilkMarshal.Free(nativeExtensions);
        }

        if (!_vk.TryGetDeviceExtension(_instance, _device, out _swapchainApi))
        {
            throw new InvalidOperationException("Failed to load VK_KHR_swapchain.");
        }
        _vk.GetDeviceQueue(_device, _graphicsFamily, 0, out _graphicsQueue);
        _vk.GetDeviceQueue(_device, _presentFamily, 0, out _presentQueue);

        Console.WriteLine($"[Vulkan profiles] Using {profile.Name} (Vulkan {_profileConfiguration.ApiVersionText}) on {DeviceName}.");
        Console.WriteLine($"[Vulkan profiles] Enabled features: {string.Join(", ",
            profile.Features.Select(feature => JsonNamingPolicy.CamelCase.ConvertName(feature.ToString())))}");
        Console.WriteLine($"[Vulkan profiles] Enabled extensions: {string.Join(", ", extensions)}");
    }

    private void CreateFrameResources()
    {
        var poolInfo = new CommandPoolCreateInfo
        {
            SType = StructureType.CommandPoolCreateInfo,
            Flags = CommandPoolCreateFlags.ResetCommandBufferBit,
            QueueFamilyIndex = _graphicsFamily,
        };
        Check(_vk.CreateCommandPool(_device, in poolInfo, null, out _commandPool), "vkCreateCommandPool");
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
        Check(_vk.CreateFence(_device, in fenceInfo, null, out _submissionFence), "vkCreateFence");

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
        Check(_vk.CreatePipelineLayout(_device, in layoutInfo, null, out _pipelineLayout), "vkCreatePipelineLayout");
    }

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

        var format = ChooseSurfaceFormat();
        var imageCount = capabilities.MinImageCount + 1;
        if (capabilities.MaxImageCount != 0)
        {
            imageCount = Math.Min(imageCount, capabilities.MaxImageCount);
        }

        CompositeAlphaFlagsKHR[] alphaModes =
        [
            CompositeAlphaFlagsKHR.OpaqueBitKhr,
            CompositeAlphaFlagsKHR.PreMultipliedBitKhr,
            CompositeAlphaFlagsKHR.PostMultipliedBitKhr,
            CompositeAlphaFlagsKHR.InheritBitKhr,
        ];
        var alpha = alphaModes.First(mode => (capabilities.SupportedCompositeAlpha & mode) != 0);
        uint* queueFamilies = stackalloc uint[] { _graphicsFamily, _presentFamily };
        var shared = _graphicsFamily != _presentFamily;
        var createInfo = new SwapchainCreateInfoKHR
        {
            SType = StructureType.SwapchainCreateInfoKhr,
            Surface = _surface,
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
            DestroySwapchain();
        }
        var created = _swapchainApi.CreateSwapchain(_device, in createInfo, null, out _swapchain);
        if (created == Result.ErrorOutOfDateKhr)
        {
            _swapchain = default;
            return false;
        }
        Check(created, "vkCreateSwapchainKHR");

        CreateSwapchainImages(format.Format);
        if (_pipeline.Handle == 0 || _pipelineFormat != format.Format)
        {
            var pipeline = CreatePipeline(format.Format);
            if (_pipeline.Handle != 0)
            {
                _vk.DestroyPipeline(_device, _pipeline, null);
            }
            _pipeline = pipeline;
            _pipelineFormat = format.Format;
        }

        _extent = extent;
        _resizePending = false;
#if DEBUG
        ReportMemoryBudget();
#endif
        return true;
    }

    private SurfaceFormatKHR ChooseSurfaceFormat()
    {
        uint count = 0;
        Check(_surfaceApi.GetPhysicalDeviceSurfaceFormats(_physicalDevice, _surface, ref count, null),
            "vkGetPhysicalDeviceSurfaceFormatsKHR");
        var formats = new SurfaceFormatKHR[count];
        fixed (SurfaceFormatKHR* formatList = formats)
        {
            Check(_surfaceApi.GetPhysicalDeviceSurfaceFormats(_physicalDevice, _surface, ref count, formatList),
                "vkGetPhysicalDeviceSurfaceFormatsKHR");
        }
        if (count == 0)
        {
            throw new InvalidOperationException("The surface has no supported Vulkan formats.");
        }

        foreach (var format in formats.AsSpan(0, (int)count))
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
        uint count = 0;
        Check(_swapchainApi.GetSwapchainImages(_device, _swapchain, ref count, null), "vkGetSwapchainImagesKHR");
        var images = new Image[count];
        fixed (Image* list = images)
        {
            Check(_swapchainApi.GetSwapchainImages(_device, _swapchain, ref count, list), "vkGetSwapchainImagesKHR");
        }

        _images = new SwapchainImage[count];
        for (var i = 0; i < count; i++)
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
            Check(_vk.CreateImageView(_device, in info, null, out image.View), "vkCreateImageView");
            image.ReadyToPresent = CreateSemaphore();
        }
    }

    private Pipeline CreatePipeline(Format format)
    {
        var vertexWords = LoadShaderCode("triangle.vert.spv");
        var fragmentWords = LoadShaderCode("triangle.frag.spv");
        fixed (uint* vertexCode = vertexWords, fragmentCode = fragmentWords)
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

            fixed (byte* entry = "main\0"u8)
            {
                PipelineShaderStageCreateInfo* stages = stackalloc PipelineShaderStageCreateInfo[2];
                // Maintenance5 supplies SPIR-V through the shader stage's pNext chain.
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
    }

    private static uint[] LoadShaderCode(string fileName)
    {
        const int spirvHeaderSize = 5 * sizeof(uint);
        const uint spirvMagicNumber = 0x07230203;
        var path = Path.Combine(AppContext.BaseDirectory, "resources", fileName);
        using var stream = File.OpenRead(path);
        var length = stream.Length;
        if (length < spirvHeaderSize || length > int.MaxValue || length % sizeof(uint) != 0)
        {
            throw new InvalidDataException($"Shader file '{path}' has an invalid SPIR-V size.");
        }

        var words = new uint[(int)length / sizeof(uint)];
        stream.ReadExactly(MemoryMarshal.AsBytes(words.AsSpan()));
        if (words[0] != spirvMagicNumber)
        {
            throw new InvalidDataException($"Shader file '{path}' has an invalid SPIR-V header.");
        }
        return words;
    }

    private void RecordCommands(SwapchainImage image)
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

        barrier.SrcAccessMask = AccessFlags2.ColorAttachmentWriteBit;
        barrier.DstStageMask = PipelineStageFlags2.None;
        barrier.DstAccessMask = AccessFlags2.None;
        barrier.OldLayout = ImageLayout.ColorAttachmentOptimal;
        barrier.NewLayout = ImageLayout.PresentSrcKhr;
        _vk.CmdPipelineBarrier2(_commandBuffer, &dependency);
        Check(_vk.EndCommandBuffer(_commandBuffer), "vkEndCommandBuffer");
    }

    private Semaphore CreateSemaphore()
    {
        var info = new SemaphoreCreateInfo { SType = StructureType.SemaphoreCreateInfo };
        Check(_vk.CreateSemaphore(_device, in info, null, out var semaphore), "vkCreateSemaphore");
        return semaphore;
    }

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
#if DEBUG
            DestroyDebugMessenger();
#endif
            _vk.DestroyInstance(_instance, null);
        }
#if DEBUG
        ReleaseDebugCallbacks();
#endif
        _vk.Dispose();
    }

    private static ImageSubresourceRange ColorRange => new()
    {
        AspectMask = ImageAspectFlags.ColorBit,
        LevelCount = 1,
        LayerCount = 1,
    };

    private static void Check(Result result, string operation)
    {
        if (result != Result.Success)
        {
            throw new InvalidOperationException($"{operation} returned {result}.");
        }
    }

    private struct SwapchainImage
    {
        public Image Handle;
        public ImageView View;
        public Semaphore ReadyToPresent;
    }
}
