using System.Text.Json;
using System.Text.Json.Serialization;
using Silk.NET.Core;
using Silk.NET.Vulkan;
using Silk.NET.Vulkan.Extensions.KHR;
using static Toy3D.VulkanFeatureChain;

namespace Toy3D;

internal sealed record VulkanProfileConfiguration(Version32 ApiVersion, VulkanDeviceProfile[] Profiles)
{
    private const string DeferredHostOperationsExtension = "VK_KHR_deferred_host_operations";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
        RespectNullableAnnotations = true,
        Converters = { new JsonStringEnumConverter<VulkanFeature>(JsonNamingPolicy.CamelCase, allowIntegerValues: false) },
    };

    private static readonly VulkanFeature[] TriangleFeatures =
    [
        VulkanFeature.DynamicRendering, VulkanFeature.Synchronization2, VulkanFeature.Maintenance5, VulkanFeature.Maintenance6,
    ];

    private static readonly Dictionary<string, VulkanFeature[]> ExtensionFeatures = new(StringComparer.Ordinal)
    {
        [KhrSwapchain.ExtensionName] = [],
        ["VK_EXT_calibrated_timestamps"] = [],
        [ComputeShaderDerivativesExtension] = [VulkanFeature.ComputeDerivativeGroupLinear],
        [DescriptorBufferExtension] = [VulkanFeature.DescriptorBuffer],
        [MeshShaderExtension] = [VulkanFeature.MeshShader, VulkanFeature.TaskShader],
        [MutableDescriptorTypeExtension] = [VulkanFeature.MutableDescriptorType],
        ["VK_KHR_pipeline_library"] = [],
        [ShaderImageAtomicInt64Extension] = [VulkanFeature.ShaderImageInt64Atomics],
        [AccelerationStructureExtension] = [VulkanFeature.AccelerationStructure, VulkanFeature.DescriptorBindingAccelerationStructureUpdateAfterBind],
        [DeferredHostOperationsExtension] = [],
        [RayQueryExtension] = [VulkanFeature.RayQuery],
        [RayTracingPipelineExtension] = [VulkanFeature.RayTracingPipeline, VulkanFeature.RayTraversalPrimitiveCulling],
        [RayTracingPositionFetchExtension] = [VulkanFeature.RayTracingPositionFetch],
    };

    private static readonly (string Extension, string Dependency)[] ExtensionDependencies =
    [
        (AccelerationStructureExtension, DeferredHostOperationsExtension),
        (RayQueryExtension, AccelerationStructureExtension),
        (RayTracingPipelineExtension, AccelerationStructureExtension),
        (RayTracingPositionFetchExtension, AccelerationStructureExtension),
    ];

    public string ApiVersionText => $"{ApiVersion.Major}.{ApiVersion.Minor}.{ApiVersion.Patch}";

    public static VulkanProfileConfiguration Load()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "resources", "vulkan-profiles.json");
        using var stream = File.OpenRead(path);
        try
        {
            var document = JsonSerializer.Deserialize<ProfileDocument>(stream, JsonOptions)
                ?? throw new InvalidDataException("A Vulkan profile document is required.");
            if (!Version.TryParse(document.ApiVersion, out var version) ||
                version is not { Major: 1, Minor: 4, Build: >= 0 and <= 4095, Revision: -1 })
            {
                throw new InvalidDataException("apiVersion must be a Vulkan 1.4 version with a patch number.");
            }

            var profiles = document.Profiles.ToDictionary(
                profile => profile.Key, profile => MergeProfile(document, profile.Key, profile.Value), StringComparer.Ordinal);
            if (document.ProfileOrder.Length == 0)
            {
                throw new InvalidDataException("profileOrder must contain at least one profile.");
            }
            var orderedProfiles = new List<VulkanDeviceProfile>();
            foreach (var name in document.ProfileOrder)
            {
                if (string.IsNullOrWhiteSpace(name) || !profiles.TryGetValue(name, out var profile))
                {
                    throw new InvalidDataException($"Unknown profile '{name}' in profileOrder.");
                }
                orderedProfiles.Add(profile);
            }

            return new VulkanProfileConfiguration(Vk.MakeVersion(1, 4, (uint)version.Build), orderedProfiles.ToArray());
        }
        catch (Exception exception) when (exception is JsonException or InvalidDataException)
        {
            throw new InvalidDataException($"Invalid Vulkan profile configuration '{path}': {exception.Message}", exception);
        }
    }

    private static VulkanDeviceProfile MergeProfile(ProfileDocument document, string name, string[]? blocks)
    {
        var extensions = new HashSet<string>(StringComparer.Ordinal);
        var features = new HashSet<VulkanFeature>();
        var limits = default(VulkanLimits);
        foreach (var block in blocks ?? [])
        {
            if (string.IsNullOrWhiteSpace(block) || !document.Capabilities.TryGetValue(block, out var capability) || capability is null)
            {
                throw new InvalidDataException($"Profile '{name}' references unknown capability '{block}'.");
            }

            foreach (var extension in capability.Extensions)
            {
                if (string.IsNullOrWhiteSpace(extension) || !ExtensionFeatures.ContainsKey(extension))
                {
                    throw new InvalidDataException($"Capability '{block}' uses unrecognized device extension '{extension}'.");
                }
                extensions.Add(extension);
            }
            features.UnionWith(capability.Features);
            limits = limits.Merge(capability.Limits);
        }

        if (!extensions.Contains(KhrSwapchain.ExtensionName) || !features.IsSupersetOf(TriangleFeatures))
        {
            throw new InvalidDataException($"Profile '{name}' must include the triangle's swapchain and rendering features.");
        }
        foreach (var (extension, extensionFeatures) in ExtensionFeatures)
        {
            if (features.Overlaps(extensionFeatures) && !extensions.Contains(extension))
            {
                throw new InvalidDataException($"Profile '{name}' needs '{extension}' for its requested features.");
            }
        }
        foreach (var (extension, dependency) in ExtensionDependencies)
        {
            if (extensions.Contains(extension) && !extensions.Contains(dependency))
            {
                throw new InvalidDataException($"Profile '{name}' needs '{dependency}' when enabling '{extension}'.");
            }
        }

        return new VulkanDeviceProfile(name, extensions, features, limits);
    }

    private sealed class ProfileDocument
    {
        public required string ApiVersion { get; init; }
        public required string[] ProfileOrder { get; init; }
        public required Dictionary<string, string[]> Profiles { get; init; }
        public required Dictionary<string, Capability> Capabilities { get; init; }
    }

    private sealed class Capability
    {
        public string[] Extensions { get; init; } = [];
        public VulkanFeature[] Features { get; init; } = [];
        public VulkanLimits Limits { get; init; }
    }
}

internal sealed record VulkanDeviceProfile(
    string Name, IReadOnlySet<string> Extensions, IReadOnlySet<VulkanFeature> Features, VulkanLimits Limits)
{
    public unsafe string? MissingRequirement(
        IReadOnlySet<string> extensions, VulkanFeatureChain* supportedFeatures, VulkanLimits limits)
    {
        foreach (var extension in Extensions)
        {
            if (!extensions.Contains(extension))
            {
                return extension;
            }
        }
        foreach (var feature in Features)
        {
            if (!Get(supportedFeatures, feature))
            {
                return JsonNamingPolicy.CamelCase.ConvertName(feature.ToString());
            }
        }
        return Limits.MissingRequirement(limits);
    }
}

internal readonly record struct VulkanLimits(
    uint MaxBoundDescriptorSets, bool TimestampComputeAndGraphics, uint MaxMeshWorkGroupInvocations, uint MaxPushDescriptors)
{
    public VulkanLimits Merge(VulkanLimits other) => new(
        Math.Max(MaxBoundDescriptorSets, other.MaxBoundDescriptorSets),
        TimestampComputeAndGraphics || other.TimestampComputeAndGraphics,
        Math.Max(MaxMeshWorkGroupInvocations, other.MaxMeshWorkGroupInvocations),
        Math.Max(MaxPushDescriptors, other.MaxPushDescriptors));

    public string? MissingRequirement(VulkanLimits supported)
    {
        if (supported.MaxBoundDescriptorSets < MaxBoundDescriptorSets)
        {
            return $"maxBoundDescriptorSets >= {MaxBoundDescriptorSets}";
        }
        if (TimestampComputeAndGraphics && !supported.TimestampComputeAndGraphics)
        {
            return "timestampComputeAndGraphics";
        }
        if (supported.MaxMeshWorkGroupInvocations < MaxMeshWorkGroupInvocations)
        {
            return $"maxMeshWorkGroupInvocations >= {MaxMeshWorkGroupInvocations}";
        }
        if (supported.MaxPushDescriptors < MaxPushDescriptors)
        {
            return $"maxPushDescriptors >= {MaxPushDescriptors}";
        }
        return null;
    }
}
