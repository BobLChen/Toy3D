#if DEBUG
using System.Runtime.InteropServices;
using Silk.NET.Core.Native;
using Silk.NET.Vulkan;
using Silk.NET.Vulkan.Extensions.EXT;

namespace Toy3D;

internal sealed unsafe partial class TriangleRenderer
{
    private const string ValidationLayer = "VK_LAYER_KHRONOS_validation";
    private const string LayerSettingsExtension = "VK_EXT_layer_settings";
    private const string MemoryReportExtension = "VK_EXT_device_memory_report";
    private const string AddressBindingExtension = "VK_EXT_device_address_binding_report";
    private const string MemoryBudgetExtension = "VK_EXT_memory_budget";

    private static readonly string[] ValidationSettings =
    [
        "validate_core",
        "stateless_param",
        "object_lifetime",
        "thread_safety",
        "check_shaders",
        "validate_sync",
        "validate_best_practices",
        "gpuav_enable",
        "printf_enable",
    ];
    private static readonly string[] ValidationReportFlags = ["info", "warn", "error"];

    private readonly bool _enableDiagnostics;
    private bool _instanceDiagnosticsActive;
    private bool _deviceDiagnosticsActive;
    private ExtDebugUtils? _debugUtils;
    private DebugUtilsMessengerEXT _debugMessenger;
    private DebugUtilsMessengerEXT _addressMessenger;
    private PfnDebugUtilsMessengerCallbackEXT _debugCallback;
    private PfnDeviceMemoryReportCallbackEXT _memoryCallback;
    private bool _memoryBudgetEnabled;

    private Result CreateDebugInstance(in InstanceCreateInfo original, out Instance instance)
    {
        var validationAvailable = HasValidationLayer();
        fixed (byte* validationLayer = "VK_LAYER_KHRONOS_validation\0"u8)
        fixed (byte* debugUtilsName = "VK_EXT_debug_utils\0"u8)
        fixed (byte* layerSettingsName = "VK_EXT_layer_settings\0"u8)
        {
            var extensions = GetInstanceExtensions(null);
            if (validationAvailable)
            {
                extensions.UnionWith(GetInstanceExtensions(validationLayer));
            }
            var useLayerSettings = validationAvailable && extensions.Contains(LayerSettingsExtension);
            var useDebugUtils = extensions.Contains(ExtDebugUtils.ExtensionName);
            _instanceDiagnosticsActive = validationAvailable || useDebugUtils;

            var info = original;
            var extensionCount = checked((int)info.EnabledExtensionCount);
            nint* extensionNames = stackalloc nint[extensionCount + 2];
            new ReadOnlySpan<nint>(info.PpEnabledExtensionNames, extensionCount)
                .CopyTo(new Span<nint>(extensionNames, extensionCount));

            var messengerInfo = default(DebugUtilsMessengerCreateInfoEXT);
            if (useDebugUtils)
            {
                extensionNames[extensionCount++] = (nint)debugUtilsName;
                _debugCallback = new PfnDebugUtilsMessengerCallbackEXT(WriteDebugMessage);
                messengerInfo = DebugMessengerInfo();
                messengerInfo.PNext = info.PNext;
                info.PNext = &messengerInfo;
            }

            var layerName = validationLayer;
            if (validationAvailable)
            {
                info.EnabledLayerCount = 1;
                info.PpEnabledLayerNames = &layerName;
            }
            if (useLayerSettings)
            {
                extensionNames[extensionCount++] = (nint)layerSettingsName;
            }
            info.EnabledExtensionCount = (uint)extensionCount;
            info.PpEnabledExtensionNames = (byte**)extensionNames;

            if (useLayerSettings)
            {
                return CreateInstanceWithValidationSettings(in info, layerName, out instance);
            }

            Console.Error.WriteLine(validationAvailable
                ? "[Vulkan diagnostics] Using the installed validation layer's default settings."
                : "[Vulkan diagnostics] Vulkan 1.4 validation layer unavailable. Using available driver diagnostics.");
            return _vk.CreateInstance(in info, null, out instance);
        }
    }

    private Result CreateInstanceWithValidationSettings(in InstanceCreateInfo original, byte* layerName,
        out Instance instance)
    {
        var nativeNames = SilkMarshal.StringArrayToPtr(ValidationSettings, NativeStringEncoding.UTF8);
        nint reportFlags = 0;
        try
        {
            reportFlags = SilkMarshal.StringArrayToPtr(ValidationReportFlags, NativeStringEncoding.UTF8);
            var names = (byte**)nativeNames;
            uint enabled = 1;
            LayerSettingEXT* settings = stackalloc LayerSettingEXT[ValidationSettings.Length + 1];
            for (var i = 0; i < ValidationSettings.Length; i++)
            {
                settings[i] = new LayerSettingEXT
                {
                    PLayerName = layerName,
                    PSettingName = names[i],
                    Type = LayerSettingTypeEXT.Bool32Ext,
                    ValueCount = 1,
                    PValues = &enabled,
                };
            }
            fixed (byte* reportFlagsName = "report_flags\0"u8)
            {
                settings[ValidationSettings.Length] = new LayerSettingEXT
                {
                    PLayerName = layerName,
                    PSettingName = reportFlagsName,
                    Type = LayerSettingTypeEXT.StringExt,
                    ValueCount = (uint)ValidationReportFlags.Length,
                    PValues = (void*)reportFlags,
                };
                var info = original;
                var layerSettings = new LayerSettingsCreateInfoEXT
                {
                    SType = StructureType.LayerSettingsCreateInfoExt,
                    PNext = info.PNext,
                    SettingCount = (uint)ValidationSettings.Length + 1,
                    PSettings = settings,
                };
                info.PNext = &layerSettings;
                return _vk.CreateInstance(in info, null, out instance);
            }
        }
        finally
        {
            if (reportFlags != 0)
            {
                SilkMarshal.Free(reportFlags);
            }
            SilkMarshal.Free(nativeNames);
        }
    }

    private bool HasValidationLayer()
    {
        uint count = 0;
        if (_vk.EnumerateInstanceLayerProperties(&count, null) != Result.Success || count == 0)
        {
            return false;
        }
        var layers = new LayerProperties[count];
        fixed (LayerProperties* list = layers)
        {
            var result = _vk.EnumerateInstanceLayerProperties(&count, list);
            if (result is not (Result.Success or Result.Incomplete))
            {
                return false;
            }
            for (var i = 0; i < count; i++)
            {
                if (list[i].SpecVersion >= _profileConfiguration.ApiVersion &&
                    Marshal.PtrToStringUTF8((nint)list[i].LayerName) == ValidationLayer)
                {
                    return true;
                }
            }
        }
        return false;
    }

    private HashSet<string> GetInstanceExtensions(byte* layerName)
    {
        uint count = 0;
        if (_vk.EnumerateInstanceExtensionProperties(layerName, &count, null) != Result.Success || count == 0)
        {
            return [];
        }
        var extensions = new ExtensionProperties[count];
        fixed (ExtensionProperties* list = extensions)
        {
            var result = _vk.EnumerateInstanceExtensionProperties(layerName, &count, list);
            return result is Result.Success or Result.Incomplete ? ReadExtensionNames(list, count) : [];
        }
    }

    private DebugUtilsMessengerCreateInfoEXT DebugMessengerInfo() => new()
    {
        SType = StructureType.DebugUtilsMessengerCreateInfoExt,
        MessageSeverity = DebugUtilsMessageSeverityFlagsEXT.VerboseBitExt |
                          DebugUtilsMessageSeverityFlagsEXT.InfoBitExt |
                          DebugUtilsMessageSeverityFlagsEXT.WarningBitExt |
                          DebugUtilsMessageSeverityFlagsEXT.ErrorBitExt,
        MessageType = DebugUtilsMessageTypeFlagsEXT.GeneralBitExt |
                      DebugUtilsMessageTypeFlagsEXT.ValidationBitExt |
                      DebugUtilsMessageTypeFlagsEXT.PerformanceBitExt,
        PfnUserCallback = _debugCallback,
    };

    private void CreateDebugMessenger()
    {
        if ((nint)_debugCallback == 0)
        {
            return;
        }
        if ((nint)_vk.GetInstanceProcAddr(_instance, "vkCreateDebugUtilsMessengerEXT") == 0 ||
            (nint)_vk.GetInstanceProcAddr(_instance, "vkDestroyDebugUtilsMessengerEXT") == 0 ||
            !_vk.TryGetInstanceExtension(_instance, out ExtDebugUtils debugUtils))
        {
            Console.Error.WriteLine("[Vulkan diagnostics] Debug messenger entry points unavailable.");
            return;
        }
        _debugUtils = debugUtils;
        var info = DebugMessengerInfo();
        TryRegisterDebugMessenger(in info, out _debugMessenger);
    }

    private bool TryRegisterDebugMessenger(in DebugUtilsMessengerCreateInfoEXT info,
        out DebugUtilsMessengerEXT messenger)
    {
        var result = _debugUtils!.CreateDebugUtilsMessenger(_instance, in info, null, out var created);
        if (result == Result.Success && created.Handle != 0)
        {
            messenger = created;
            return true;
        }
        messenger = default;
        Console.Error.WriteLine($"[Vulkan diagnostics] Messenger for {info.MessageType} unavailable ({result}).");
        return false;
    }

    private Result CreateDebugDevice(in DeviceCreateInfo original, IReadOnlySet<string> extensions, out Device device)
    {
        var memory = new PhysicalDeviceDeviceMemoryReportFeaturesEXT
        {
            SType = StructureType.PhysicalDeviceDeviceMemoryReportFeaturesExt,
        };
        var addresses = new PhysicalDeviceAddressBindingReportFeaturesEXT
        {
            SType = StructureType.PhysicalDeviceAddressBindingReportFeaturesExt,
        };
        var features = new PhysicalDeviceFeatures2 { SType = StructureType.PhysicalDeviceFeatures2 };
        if (extensions.Contains(MemoryReportExtension))
        {
            features.PNext = &memory;
        }
        if (_debugMessenger.Handle != 0 && extensions.Contains(AddressBindingExtension))
        {
            addresses.PNext = features.PNext;
            features.PNext = &addresses;
        }
        if (features.PNext != null)
        {
            _vk.GetPhysicalDeviceFeatures2(_physicalDevice, &features);
        }

        fixed (byte* memoryName = "VK_EXT_device_memory_report\0"u8)
        fixed (byte* addressName = "VK_EXT_device_address_binding_report\0"u8)
        fixed (byte* budgetName = "VK_EXT_memory_budget\0"u8)
        {
            var info = original;
            var extensionCount = checked((int)info.EnabledExtensionCount);
            nint* extensionNames = stackalloc nint[extensionCount + 3];
            new ReadOnlySpan<nint>(info.PpEnabledExtensionNames, extensionCount)
                .CopyTo(new Span<nint>(extensionNames, extensionCount));

            var memoryInfo = default(DeviceDeviceMemoryReportCreateInfoEXT);
            if (memory.DeviceMemoryReport)
            {
                extensionNames[extensionCount++] = (nint)memoryName;
                _memoryCallback = new PfnDeviceMemoryReportCallbackEXT(WriteMemoryReport);
                memoryInfo = new DeviceDeviceMemoryReportCreateInfoEXT
                {
                    SType = StructureType.DeviceDeviceMemoryReportCreateInfoExt,
                    PNext = info.PNext,
                    PfnUserCallback = _memoryCallback,
                };
                memory.PNext = &memoryInfo;
                info.PNext = &memory;
            }
            var addressBindingEnabled = false;
            if (addresses.ReportAddressBinding)
            {
                var addressMessengerInfo = DebugMessengerInfo();
                addressMessengerInfo.MessageType = DebugUtilsMessageTypeFlagsEXT.DeviceAddressBindingBitExt;
                addressBindingEnabled = TryRegisterDebugMessenger(in addressMessengerInfo, out _addressMessenger);
                if (addressBindingEnabled)
                {
                    extensionNames[extensionCount++] = (nint)addressName;
                    addresses.PNext = info.PNext;
                    info.PNext = &addresses;
                }
            }
            _memoryBudgetEnabled = extensions.Contains(MemoryBudgetExtension);
            if (_memoryBudgetEnabled)
            {
                extensionNames[extensionCount++] = (nint)budgetName;
            }
            info.EnabledExtensionCount = (uint)extensionCount;
            info.PpEnabledExtensionNames = (byte**)extensionNames;
            _deviceDiagnosticsActive = info.EnabledExtensionCount > original.EnabledExtensionCount;

            var result = _vk.CreateDevice(_physicalDevice, in info, null, out device);
            if (result == Result.Success)
            {
                Console.Error.WriteLine(
                    $"[Vulkan diagnostics] Device memory report={(bool)memory.DeviceMemoryReport}, " +
                    $"address bindings={addressBindingEnabled}, heap budget={_memoryBudgetEnabled}");
            }
            return result;
        }
    }

    private void ReportMemoryBudget()
    {
        if (!_memoryBudgetEnabled)
        {
            return;
        }

        var budget = new PhysicalDeviceMemoryBudgetPropertiesEXT
        {
            SType = StructureType.PhysicalDeviceMemoryBudgetPropertiesExt,
        };
        var properties = new PhysicalDeviceMemoryProperties2
        {
            SType = StructureType.PhysicalDeviceMemoryProperties2,
            PNext = &budget,
        };
        _vk.GetPhysicalDeviceMemoryProperties2(_physicalDevice, &properties);
        const ulong bytesPerMiB = 1024 * 1024;
        for (var i = 0; i < properties.MemoryProperties.MemoryHeapCount; i++)
        {
            Console.Error.WriteLine($"[Vulkan budget] heap={i} usage={budget.HeapUsage[i] / bytesPerMiB} MiB " +
                                    $"budget={budget.HeapBudget[i] / bytesPerMiB} MiB");
        }
    }

    private static uint WriteDebugMessage(DebugUtilsMessageSeverityFlagsEXT severity,
        DebugUtilsMessageTypeFlagsEXT type, DebugUtilsMessengerCallbackDataEXT* data, void* _)
    {
        try
        {
            if ((type & DebugUtilsMessageTypeFlagsEXT.DeviceAddressBindingBitExt) != 0)
            {
                for (var entry = (BaseInStructure*)data->PNext; entry != null; entry = entry->PNext)
                {
                    if (entry->SType == StructureType.DeviceAddressBindingCallbackDataExt)
                    {
                        var binding = (DeviceAddressBindingCallbackDataEXT*)entry;
                        Console.Error.WriteLine($"[Vulkan address] {binding->BindingType} " +
                                                $"address=0x{binding->BaseAddress:X} bytes={binding->Size}");
                        return 0;
                    }
                }
            }
            var id = Marshal.PtrToStringUTF8((nint)data->PMessageIdName);
            var message = Marshal.PtrToStringUTF8((nint)data->PMessage);
            Console.Error.WriteLine($"[Vulkan {severity} {type}] {id} {message}");
        }
        catch (Exception)
        {
            // Keep logging failures inside the native callback.
        }
        return 0;
    }

    private static void WriteMemoryReport(DeviceMemoryReportCallbackDataEXT* data, void* _)
    {
        try
        {
            Console.Error.WriteLine($"[Vulkan memory] {data->Type} id={data->MemoryObjectId} bytes={data->Size} " +
                                    $"object={data->ObjectType} heap={data->HeapIndex}");
        }
        catch (Exception)
        {
            // Keep logging failures inside the native callback.
        }
    }

    private void DestroyDebugMessenger()
    {
        if (_addressMessenger.Handle != 0)
        {
            _debugUtils!.DestroyDebugUtilsMessenger(_instance, _addressMessenger, null);
        }
        if (_debugMessenger.Handle != 0)
        {
            _debugUtils!.DestroyDebugUtilsMessenger(_instance, _debugMessenger, null);
        }
        _debugUtils?.Dispose();
    }

    private void ReleaseDebugCallbacks()
    {
        if ((nint)_memoryCallback != 0)
        {
            _memoryCallback.Dispose();
        }
        if ((nint)_debugCallback != 0)
        {
            _debugCallback.Dispose();
        }
    }

    private static void CheckDebugInitialization(Result result, string operation, bool diagnosticsActive)
    {
        // The Windows loader can report host memory exhaustion when a layer DLL fails to load.
        if (diagnosticsActive && result is (Result.ErrorLayerNotPresent or Result.ErrorExtensionNotPresent or
                Result.ErrorFeatureNotPresent or Result.ErrorIncompatibleDriver or Result.ErrorInitializationFailed or
                Result.ErrorOutOfHostMemory))
        {
            throw new DebugInitializationException($"{operation} returned {result} with optional diagnostics.");
        }
        Check(result, operation);
    }

    private sealed class DebugInitializationException(string message) : InvalidOperationException(message)
    {
    }
}
#endif
