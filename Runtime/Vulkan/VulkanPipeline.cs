using System.Runtime.InteropServices;
using Silk.NET.Vulkan;
using Toy3D.Shaders;
using static Toy3D.Vulkan.VulkanApi;

namespace Toy3D.Vulkan;

internal static unsafe class VulkanPipeline
{
    public static Pipeline Create(VulkanContext context, ShaderVariant variant, Format format, PipelineLayout layout,
        ReadOnlySpan<VertexInputAttributeDescription> attributes, ReadOnlySpan<VertexInputBindingDescription> bindings,
        Format depth = Format.Undefined, PipelineCache cache = default)
    {
        // Maintenance5 consumes both modules synchronously. Keep no CPU bytecode cache.
        var memory = (uint*)NativeMemory.Alloc((nuint)(variant.VertexBytes + variant.FragmentBytes));
        try
        {
            var fragment = memory + variant.VertexBytes / sizeof(uint);
            variant.ReadVertex(new Span<uint>(memory, variant.VertexBytes / sizeof(uint)));
            variant.ReadFragment(new Span<uint>(fragment, variant.FragmentBytes / sizeof(uint)));
            return Create(context, variant, format, layout, attributes, bindings, depth, cache, memory, fragment);
        }
        finally { NativeMemory.Free(memory); }
    }

    private static Pipeline Create(VulkanContext context, ShaderVariant variant, Format format, PipelineLayout layout,
        ReadOnlySpan<VertexInputAttributeDescription> inputs, ReadOnlySpan<VertexInputBindingDescription> streams,
        Format depth, PipelineCache cache, uint* vertexCode, uint* fragmentCode)
    {
        fixed (VertexInputAttributeDescription* attributes = inputs)
        fixed (VertexInputBindingDescription* bindings = streams)
        fixed (byte* entry = "main\0"u8)
        {
            var vertexShader = new ShaderModuleCreateInfo
            {
                SType = StructureType.ShaderModuleCreateInfo,
                CodeSize = (nuint)variant.VertexBytes,
                PCode = vertexCode,
            };
            var fragmentShader = vertexShader;
            fragmentShader.CodeSize = (nuint)variant.FragmentBytes;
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

            var vertexInput = new PipelineVertexInputStateCreateInfo
            {
                SType = StructureType.PipelineVertexInputStateCreateInfo,
                VertexBindingDescriptionCount = (uint)streams.Length,
                PVertexBindingDescriptions = bindings,
                VertexAttributeDescriptionCount = (uint)inputs.Length,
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
            var depthState = new PipelineDepthStencilStateCreateInfo
            {
                SType = StructureType.PipelineDepthStencilStateCreateInfo,
                DepthTestEnable = true,
                DepthWriteEnable = true,
                DepthCompareOp = CompareOp.Less,
            };
            var rendering = new PipelineRenderingCreateInfo
            {
                SType = StructureType.PipelineRenderingCreateInfo,
                ColorAttachmentCount = 1,
                PColorAttachmentFormats = &format,
                DepthAttachmentFormat = depth,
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
                PDepthStencilState = depth == Format.Undefined ? null : &depthState,
                Layout = layout,
                BasePipelineIndex = -1,
            };
            Check(context.Api.CreateGraphicsPipelines(context.Device, cache, 1, in info, null, out var pipeline),
                "vkCreateGraphicsPipelines");
            return pipeline;
        }
    }
}
