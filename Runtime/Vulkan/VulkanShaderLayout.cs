using Silk.NET.Vulkan;
using Toy3D.Shaders;
using static Toy3D.Vulkan.VulkanApi;

namespace Toy3D.Vulkan;

public sealed unsafe class VulkanShaderLayout : IDisposable
{
    private readonly Vk _vk;
    private readonly Device _device;
    private readonly DescriptorSetLayout[] _sets;
    private bool _disposed;

    public PipelineLayout Pipeline { get; }
    public ReadOnlySpan<DescriptorSetLayout> Sets => _sets;

    public VulkanShaderLayout(Vk vk, PhysicalDevice physicalDevice, Device device, ShaderInterface shader)
    {
        _vk = vk;
        _device = device;
        vk.GetPhysicalDeviceProperties(physicalDevice, out var properties);
        var limits = properties.Limits;
        if (shader.SetCount > limits.MaxBoundDescriptorSets ||
            shader.PushConstants.Any(p => (ulong)p.Offset + p.Size > limits.MaxPushConstantsSize))
            throw new NotSupportedException("Shader exceeds the device's descriptor set or push constant limit.");

        _sets = new DescriptorSetLayout[shader.SetCount];
        try
        {
            // Set N occupies slot N even when no shader declares a binding in an earlier set.
            for (uint set = 0; set < _sets.Length; set++)
                _sets[set] = CreateSet(shader.Bindings.Where(b => b.Set == set));

            var ranges = shader.PushConstants.Select(p => new PushConstantRange
            {
                StageFlags = p.Stages, Offset = p.Offset, Size = p.Size,
            }).ToArray();
            fixed (DescriptorSetLayout* sets = _sets)
            fixed (PushConstantRange* push = ranges)
            {
                var create = new PipelineLayoutCreateInfo
                {
                    SType = StructureType.PipelineLayoutCreateInfo,
                    SetLayoutCount = (uint)_sets.Length,
                    PSetLayouts = sets,
                    PushConstantRangeCount = (uint)ranges.Length,
                    PPushConstantRanges = push,
                };
                Check(vk.CreatePipelineLayout(device, in create, null, out var layout), "vkCreatePipelineLayout");
                Pipeline = layout;
            }
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private DescriptorSetLayout CreateSet(IEnumerable<ShaderBinding> descriptors)
    {
        var bindings = descriptors.Select(b => new DescriptorSetLayoutBinding
        {
            Binding = b.Binding, DescriptorType = b.Type, DescriptorCount = b.Count, StageFlags = b.Stages,
        }).ToArray();
        fixed (DescriptorSetLayoutBinding* data = bindings)
        {
            var create = new DescriptorSetLayoutCreateInfo
            {
                SType = StructureType.DescriptorSetLayoutCreateInfo,
                BindingCount = (uint)bindings.Length,
                PBindings = data,
            };
            var support = new DescriptorSetLayoutSupport { SType = StructureType.DescriptorSetLayoutSupport };
            _vk.GetDescriptorSetLayoutSupport(_device, &create, &support);
            if (!support.Supported) throw new NotSupportedException("Descriptor set layout exceeds device limits.");
            Check(_vk.CreateDescriptorSetLayout(_device, in create, null, out var layout), "vkCreateDescriptorSetLayout");
            return layout;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (Pipeline.Handle != 0) _vk.DestroyPipelineLayout(_device, Pipeline, null);
        foreach (var set in _sets)
            if (set.Handle != 0) _vk.DestroyDescriptorSetLayout(_device, set, null);
    }
}
