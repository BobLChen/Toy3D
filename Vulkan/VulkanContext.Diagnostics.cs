using System.Runtime.InteropServices;
using Silk.NET.Core.Native;
using Silk.NET.Vulkan;
using Silk.NET.Vulkan.Extensions.EXT;
using static Toy3D.Vulkan.VulkanApi;

namespace Toy3D.Vulkan;

internal sealed unsafe partial class VulkanContext
{
    private const string MemoryReportExtension = "VK_EXT_device_memory_report";
    private const string MemoryBudgetExtension = "VK_EXT_memory_budget";
    private PfnDeviceMemoryReportCallbackEXT _memoryCallback;
    private bool _memoryBudgetEnabled;
    private readonly Dictionary<ulong, (ulong Bytes, int Heap)> _allocations = [];

#if DEBUG
    private const string ValidationLayer = "VK_LAYER_KHRONOS_validation";
    private const string LayerSettingsExtension = "VK_EXT_layer_settings";
    private const string AddressBindingExtension = "VK_EXT_device_address_binding_report";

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
            return Api.CreateInstance(in info, null, out instance);
        }
    }

    private Result CreateInstanceWithValidationSettings(in InstanceCreateInfo original, byte* layerName,
        out Instance instance)
    {
        using var nativeNames = SilkMarshal.StringArrayToMemory(ValidationSettings, NativeStringEncoding.UTF8);
        using var reportFlags = SilkMarshal.StringArrayToMemory(ValidationReportFlags, NativeStringEncoding.UTF8);
        var names = (byte**)nativeNames.Handle;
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
                PValues = (void*)reportFlags.Handle,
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
            return Api.CreateInstance(in info, null, out instance);
        }
    }

    private bool HasValidationLayer()
    {
        var layers = Enumerate<LayerProperties>("vkEnumerateInstanceLayerProperties",
            (count, list) => Api.EnumerateInstanceLayerProperties(count, list), optional: true);
        foreach (var layer in layers)
        {
            if (layer.SpecVersion >= _profileConfiguration.ApiVersion &&
                Marshal.PtrToStringUTF8((nint)layer.LayerName) == ValidationLayer)
            {
                return true;
            }
        }
        return false;
    }

    private HashSet<string> GetInstanceExtensions(byte* layerName)
    {
        var extensions = Enumerate<ExtensionProperties>("vkEnumerateInstanceExtensionProperties",
            (count, list) => Api.EnumerateInstanceExtensionProperties(layerName, count, list), optional: true);
        return ReadExtensionNames(extensions);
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
        if ((nint)Api.GetInstanceProcAddr(_instance, "vkCreateDebugUtilsMessengerEXT") == 0 ||
            (nint)Api.GetInstanceProcAddr(_instance, "vkDestroyDebugUtilsMessengerEXT") == 0 ||
            !Api.TryGetInstanceExtension(_instance, out ExtDebugUtils debugUtils))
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

#endif
    private Result CreateDiagnosticDevice(in DeviceCreateInfo original, IReadOnlySet<string> extensions, out Device device)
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
#if DEBUG
        if (_debugMessenger.Handle != 0 && extensions.Contains(AddressBindingExtension))
        {
            addresses.PNext = features.PNext;
            features.PNext = &addresses;
        }
#endif
        if (features.PNext != null)
        {
            Api.GetPhysicalDeviceFeatures2(_physicalDevice, &features);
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
#if DEBUG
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
#endif
            _memoryBudgetEnabled = extensions.Contains(MemoryBudgetExtension);
            if (_memoryBudgetEnabled)
            {
                extensionNames[extensionCount++] = (nint)budgetName;
            }
            info.EnabledExtensionCount = (uint)extensionCount;
            info.PpEnabledExtensionNames = (byte**)extensionNames;
            var result = Api.CreateDevice(_physicalDevice, in info, null, out device);
#if DEBUG
            _deviceDiagnosticsActive = info.EnabledExtensionCount > original.EnabledExtensionCount;
            if (result == Result.Success)
            {
                Console.Error.WriteLine(
                    $"[Vulkan diagnostics] Device memory report={(bool)memory.DeviceMemoryReport}, " +
                    $"address bindings={addressBindingEnabled}, heap budget={_memoryBudgetEnabled}");
            }
#endif
            return result;
        }
    }

    public void ReportMemoryBudget()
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
        Api.GetPhysicalDeviceMemoryProperties2(_physicalDevice, &properties);
        for (var i = 0; i < properties.MemoryProperties.MemoryHeapCount; i++)
        {
            if (RenderTrace.Log.IsEnabled())
            {
                RenderTrace.Log.HeapBudget(i, (long)budget.HeapUsage[i], (long)budget.HeapBudget[i]);
            }
#if DEBUG
            const ulong bytesPerMiB = 1024 * 1024;
            Console.Error.WriteLine($"[Vulkan budget] heap={i} usage={budget.HeapUsage[i] / bytesPerMiB} MiB " +
                                    $"budget={budget.HeapBudget[i] / bytesPerMiB} MiB");
#endif
        }
    }

#if DEBUG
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

#endif
    private void WriteMemoryReport(DeviceMemoryReportCallbackDataEXT* data, void* userData)
    {
        try
        {
            // Free and unimport have no valid size or heap. Preserve each device's allocation record.
            lock (_allocations)
            {
                var id = data->MemoryObjectId;
                var kind = data->Type;
                (ulong Bytes, int Heap) allocation;
                switch (kind)
                {
                    case DeviceMemoryReportEventTypeEXT.AllocateExt:
                    case DeviceMemoryReportEventTypeEXT.ImportExt:
                        allocation = (data->Size, kind == DeviceMemoryReportEventTypeEXT.AllocateExt ? (int)data->HeapIndex : -1);
                        if (!_allocations.TryAdd(id, allocation))
                        {
                            RenderTrace.Log.RecordError();
                        }
                        break;
                    case DeviceMemoryReportEventTypeEXT.FreeExt:
                    case DeviceMemoryReportEventTypeEXT.UnimportExt:
                        if (!_allocations.Remove(id, out allocation))
                        {
                            allocation = (0, -1);
                            RenderTrace.Log.RecordError();
                        }
                        break;
                    case DeviceMemoryReportEventTypeEXT.AllocationFailedExt:
                        allocation = (data->Size, (int)data->HeapIndex);
                        break;
                    default:
                        return;
                }
                var trace = RenderTrace.Log;
                if (trace.IsEnabled())
                {
                    var operation = kind switch
                    {
                        DeviceMemoryReportEventTypeEXT.AllocateExt => "Allocate",
                        DeviceMemoryReportEventTypeEXT.FreeExt => "Free",
                        DeviceMemoryReportEventTypeEXT.ImportExt => "Import",
                        DeviceMemoryReportEventTypeEXT.UnimportExt => "Unimport",
                        _ => "AllocationFailed",
                    };
                    trace.DeviceMemory(operation, id, allocation.Bytes, allocation.Heap,
                        (int)data->ObjectType, data->ObjectHandle, trace.FrameId);
                }
#if DEBUG
                Console.Error.WriteLine($"[Vulkan memory] {kind} id={id} bytes={allocation.Bytes} " +
                                        $"object={data->ObjectType} heap={allocation.Heap}");
#endif
            }
        }
        catch (Exception)
        {
            RenderTrace.Log.RecordError();
        }
    }

#if DEBUG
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

#endif
    private void ReleaseDebugCallbacks()
    {
        if ((nint)_memoryCallback != 0)
        {
            _memoryCallback.Dispose();
        }
#if DEBUG
        if ((nint)_debugCallback != 0)
        {
            _debugCallback.Dispose();
        }
#endif
    }

#if DEBUG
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
#endif
}
