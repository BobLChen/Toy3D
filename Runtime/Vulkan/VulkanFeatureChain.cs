using System.Text.Json;
using Silk.NET.Core;
using Silk.NET.Vulkan;

namespace Toy3D.Vulkan;

internal enum VulkanFeature
{
    DynamicRendering,
    ShaderDemoteToHelperInvocation,
    Synchronization2,
    Maintenance5,
    Maintenance6,
    RobustBufferAccess,
    FragmentStoresAndAtomics,
    ShaderInt64,
    BufferDeviceAddress,
    ComputeDerivativeGroupLinear,
    DescriptorBuffer,
    DescriptorIndexing,
    ShaderSampledImageArrayNonUniformIndexing,
    RuntimeDescriptorArray,
    DescriptorBindingPartiallyBound,
    DescriptorBindingUpdateUnusedWhilePending,
    DescriptorBindingVariableDescriptorCount,
    Maintenance4,
    PipelineFragmentShadingRate,
    MeshShader,
    TaskShader,
    MutableDescriptorType,
    ScalarBlockLayout,
    SeparateDepthStencilLayouts,
    ShaderBufferInt64Atomics,
    ShaderImageInt64Atomics,
    TimelineSemaphore,
    PushDescriptor,
    AccelerationStructure,
    DescriptorBindingAccelerationStructureUpdateAfterBind,
    HostQueryReset,
    RayQuery,
    RayTracingPipeline,
    RayTraversalPrimitiveCulling,
    RayTracingPositionFetch,
}

internal unsafe struct VulkanFeatureChain
{
    public const string ComputeShaderDerivativesExtension = "VK_KHR_compute_shader_derivatives";
    public const string DescriptorBufferExtension = "VK_EXT_descriptor_buffer";
    public const string ShadingRateExtension = "VK_KHR_fragment_shading_rate";
    public const string MeshShaderExtension = "VK_EXT_mesh_shader";
    public const string MutableDescriptorTypeExtension = "VK_EXT_mutable_descriptor_type";
    public const string ShaderImageAtomicInt64Extension = "VK_EXT_shader_image_atomic_int64";
    public const string AccelerationStructureExtension = "VK_KHR_acceleration_structure";
    public const string RayQueryExtension = "VK_KHR_ray_query";
    public const string RayTracingPipelineExtension = "VK_KHR_ray_tracing_pipeline";
    public const string RayTracingPositionFetchExtension = "VK_KHR_ray_tracing_position_fetch";

    public PhysicalDeviceFeatures2 Core;
    private PhysicalDeviceVulkan12Features _vulkan12;
    private PhysicalDeviceVulkan13Features _vulkan13;
    private PhysicalDeviceVulkan14Features _vulkan14;
    private PhysicalDeviceComputeShaderDerivativesFeaturesKHR _computeDerivatives;
    private PhysicalDeviceDescriptorBufferFeaturesEXT _descriptorBuffer;
    private PhysicalDeviceFragmentShadingRateFeaturesKHR _rates;
    private PhysicalDeviceMeshShaderFeaturesEXT _meshShader;
    private PhysicalDeviceMutableDescriptorTypeFeaturesEXT _mutableDescriptorType;
    private PhysicalDeviceShaderImageAtomicInt64FeaturesEXT _shaderImageAtomicInt64;
    private PhysicalDeviceAccelerationStructureFeaturesKHR _accelerationStructure;
    private PhysicalDeviceRayQueryFeaturesKHR _rayQuery;
    private PhysicalDeviceRayTracingPipelineFeaturesKHR _rayTracingPipeline;
    private PhysicalDeviceRayTracingPositionFetchFeaturesKHR _rayTracingPositionFetch;

    public static string GetName(VulkanFeature feature) => JsonNamingPolicy.CamelCase.ConvertName(feature.ToString());

    // Each pNext points into the chain itself. Keep it at the same address until the Vulkan call returns.
    public static void Link(VulkanFeatureChain* chain, IReadOnlySet<string> extensions)
    {
        chain->Core.SType = StructureType.PhysicalDeviceFeatures2;
        var core = &chain->Core;
        Prepend(core, &chain->_vulkan12, StructureType.PhysicalDeviceVulkan12Features);
        Prepend(core, &chain->_vulkan13, StructureType.PhysicalDeviceVulkan13Features);
        Prepend(core, &chain->_vulkan14, StructureType.PhysicalDeviceVulkan14Features);
        if (extensions.Contains(ComputeShaderDerivativesExtension))
        {
            Prepend(core, &chain->_computeDerivatives, StructureType.PhysicalDeviceComputeShaderDerivativesFeaturesKhr);
        }
        if (extensions.Contains(DescriptorBufferExtension))
        {
            Prepend(core, &chain->_descriptorBuffer, StructureType.PhysicalDeviceDescriptorBufferFeaturesExt);
        }
        if (extensions.Contains(ShadingRateExtension))
            Prepend(core, &chain->_rates, StructureType.PhysicalDeviceFragmentShadingRateFeaturesKhr);
        if (extensions.Contains(MeshShaderExtension))
        {
            Prepend(core, &chain->_meshShader, StructureType.PhysicalDeviceMeshShaderFeaturesExt);
        }
        if (extensions.Contains(MutableDescriptorTypeExtension))
        {
            Prepend(core, &chain->_mutableDescriptorType, StructureType.PhysicalDeviceMutableDescriptorTypeFeaturesExt);
        }
        if (extensions.Contains(ShaderImageAtomicInt64Extension))
        {
            Prepend(core, &chain->_shaderImageAtomicInt64, StructureType.PhysicalDeviceShaderImageAtomicInt64FeaturesExt);
        }
        if (extensions.Contains(AccelerationStructureExtension))
        {
            Prepend(core, &chain->_accelerationStructure, StructureType.PhysicalDeviceAccelerationStructureFeaturesKhr);
        }
        if (extensions.Contains(RayQueryExtension))
        {
            Prepend(core, &chain->_rayQuery, StructureType.PhysicalDeviceRayQueryFeaturesKhr);
        }
        if (extensions.Contains(RayTracingPipelineExtension))
        {
            Prepend(core, &chain->_rayTracingPipeline, StructureType.PhysicalDeviceRayTracingPipelineFeaturesKhr);
        }
        if (extensions.Contains(RayTracingPositionFetchExtension))
        {
            Prepend(core, &chain->_rayTracingPositionFetch, StructureType.PhysicalDeviceRayTracingPositionFetchFeaturesKhr);
        }
    }

    public static ref Bool32 Get(VulkanFeatureChain* chain, VulkanFeature feature)
    {
        switch (feature)
        {
            case VulkanFeature.ShaderDemoteToHelperInvocation: return ref chain->_vulkan13.ShaderDemoteToHelperInvocation;
            case VulkanFeature.DynamicRendering: return ref chain->_vulkan13.DynamicRendering;
            case VulkanFeature.Synchronization2: return ref chain->_vulkan13.Synchronization2;
            case VulkanFeature.Maintenance5: return ref chain->_vulkan14.Maintenance5;
            case VulkanFeature.Maintenance6: return ref chain->_vulkan14.Maintenance6;
            case VulkanFeature.RobustBufferAccess: return ref chain->Core.Features.RobustBufferAccess;
            case VulkanFeature.FragmentStoresAndAtomics: return ref chain->Core.Features.FragmentStoresAndAtomics;
            case VulkanFeature.ShaderInt64: return ref chain->Core.Features.ShaderInt64;
            case VulkanFeature.BufferDeviceAddress: return ref chain->_vulkan12.BufferDeviceAddress;
            case VulkanFeature.ComputeDerivativeGroupLinear: return ref chain->_computeDerivatives.ComputeDerivativeGroupLinear;
            case VulkanFeature.DescriptorBuffer: return ref chain->_descriptorBuffer.DescriptorBuffer;
            case VulkanFeature.ShaderSampledImageArrayNonUniformIndexing:
                return ref chain->_vulkan12.ShaderSampledImageArrayNonUniformIndexing;
            case VulkanFeature.DescriptorIndexing: return ref chain->_vulkan12.DescriptorIndexing;
            case VulkanFeature.RuntimeDescriptorArray: return ref chain->_vulkan12.RuntimeDescriptorArray;
            case VulkanFeature.DescriptorBindingPartiallyBound: return ref chain->_vulkan12.DescriptorBindingPartiallyBound;
            case VulkanFeature.DescriptorBindingUpdateUnusedWhilePending: return ref chain->_vulkan12.DescriptorBindingUpdateUnusedWhilePending;
            case VulkanFeature.DescriptorBindingVariableDescriptorCount: return ref chain->_vulkan12.DescriptorBindingVariableDescriptorCount;
            case VulkanFeature.Maintenance4: return ref chain->_vulkan13.Maintenance4;
            case VulkanFeature.PipelineFragmentShadingRate: return ref chain->_rates.PipelineFragmentShadingRate;
            case VulkanFeature.MeshShader: return ref chain->_meshShader.MeshShader;
            case VulkanFeature.TaskShader: return ref chain->_meshShader.TaskShader;
            case VulkanFeature.MutableDescriptorType: return ref chain->_mutableDescriptorType.MutableDescriptorType;
            case VulkanFeature.ScalarBlockLayout: return ref chain->_vulkan12.ScalarBlockLayout;
            case VulkanFeature.SeparateDepthStencilLayouts: return ref chain->_vulkan12.SeparateDepthStencilLayouts;
            case VulkanFeature.ShaderBufferInt64Atomics: return ref chain->_vulkan12.ShaderBufferInt64Atomics;
            case VulkanFeature.ShaderImageInt64Atomics: return ref chain->_shaderImageAtomicInt64.ShaderImageInt64Atomics;
            case VulkanFeature.TimelineSemaphore: return ref chain->_vulkan12.TimelineSemaphore;
            case VulkanFeature.PushDescriptor: return ref chain->_vulkan14.PushDescriptor;
            case VulkanFeature.AccelerationStructure: return ref chain->_accelerationStructure.AccelerationStructure;
            case VulkanFeature.DescriptorBindingAccelerationStructureUpdateAfterBind:
                return ref chain->_accelerationStructure.DescriptorBindingAccelerationStructureUpdateAfterBind;
            case VulkanFeature.HostQueryReset: return ref chain->_vulkan12.HostQueryReset;
            case VulkanFeature.RayQuery: return ref chain->_rayQuery.RayQuery;
            case VulkanFeature.RayTracingPipeline: return ref chain->_rayTracingPipeline.RayTracingPipeline;
            case VulkanFeature.RayTraversalPrimitiveCulling: return ref chain->_rayTracingPipeline.RayTraversalPrimitiveCulling;
            case VulkanFeature.RayTracingPositionFetch: return ref chain->_rayTracingPositionFetch.RayTracingPositionFetch;
            default: throw new ArgumentOutOfRangeException(nameof(feature));
        }
    }

    private static void Prepend<T>(PhysicalDeviceFeatures2* core, T* feature, StructureType type) where T : unmanaged
    {
        // Vulkan feature structures share the sType and pNext header.
        var header = (BaseOutStructure*)feature;
        header->SType = type;
        header->PNext = (BaseOutStructure*)core->PNext;
        core->PNext = header;
    }
}
