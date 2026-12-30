using System.Runtime.InteropServices;
using Silk.NET.Vulkan;
using Toy3D.Shaders;
using static Toy3D.Vulkan.VulkanApi;

namespace Toy3D.Vulkan;

internal enum MeshBlend { Opaque, Premultiplied, Weighted }

internal static unsafe class VulkanPipeline
{
    public static Pipeline Create(VulkanContext context, ShaderVariant variant, Format format, PipelineLayout layout,
        ReadOnlySpan<VertexInputAttributeDescription> attributes, ReadOnlySpan<VertexInputBindingDescription> bindings,
        Format depth = Format.Undefined, PipelineCache cache = default, MeshBlend mode = MeshBlend.Opaque)
    {
        // Maintenance5 consumes both modules synchronously. Keep no CPU bytecode cache.
        var memory = (uint*)NativeMemory.Alloc((nuint)(variant.VertexBytes + variant.FragmentBytes));
        try
        {
            var fragment = memory + variant.VertexBytes / sizeof(uint);
            variant.ReadVertex(new Span<uint>(memory, variant.VertexBytes / sizeof(uint)));
            variant.ReadFragment(new Span<uint>(fragment, variant.FragmentBytes / sizeof(uint)));
            return Create(context, [format], layout, attributes, bindings, depth, cache, memory,
                variant.VertexBytes, fragment, variant.FragmentBytes, false, false, mode);
        }
        finally { NativeMemory.Free(memory); }
    }

    public static Pipeline CreateGenerated(VulkanContext context, ShaderVariant variant, ReadOnlySpan<Format> colors,
        PipelineLayout layout, Format depth, bool coarse = false, ReadOnlySpan<byte> mesh = default,
        bool sceneMesh = false, MeshBlend mode = MeshBlend.Opaque)
    {
        var vertex = new uint[variant.VertexBytes / sizeof(uint)];
        var fragment = new uint[variant.FragmentBytes / sizeof(uint)];
        if (mesh.IsEmpty) variant.ReadVertex(vertex);
        variant.ReadFragment(fragment);
        fixed (uint* v = vertex, f = fragment)
        fixed (byte* m = mesh)
            return Create(context, colors, layout, sceneMesh ? MeshPipelines.Inputs(variant.Interface) : [],
                sceneMesh ? MeshPipelines.Bindings : [], depth, default, mesh.IsEmpty ? v : (uint*)m,
                mesh.IsEmpty ? variant.VertexBytes : mesh.Length, f, variant.FragmentBytes, !mesh.IsEmpty, coarse, mode);
    }

    public static Pipeline Compute(VulkanContext context, PipelineLayout layout, ReadOnlySpan<byte> code)
    {
        fixed (byte* bytes = code)
        fixed (byte* entry = "main\0"u8)
        {
            var module = new ShaderModuleCreateInfo
            {
                SType = StructureType.ShaderModuleCreateInfo, CodeSize = (nuint)code.Length, PCode = (uint*)bytes,
            };
            var info = new ComputePipelineCreateInfo
            {
                SType = StructureType.ComputePipelineCreateInfo, Layout = layout, BasePipelineIndex = -1,
                Stage = new()
                {
                    SType = StructureType.PipelineShaderStageCreateInfo, PNext = &module,
                    Stage = ShaderStageFlags.ComputeBit, PName = entry,
                },
            };
            Check(context.Api.CreateComputePipelines(context.Device, default, 1, in info, null, out var pipeline),
                "vkCreateComputePipelines");
            return pipeline;
        }
    }

    private static Pipeline Create(VulkanContext context, ReadOnlySpan<Format> colors, PipelineLayout layout,
        ReadOnlySpan<VertexInputAttributeDescription> inputs, ReadOnlySpan<VertexInputBindingDescription> streams,
        Format depth, PipelineCache cache, uint* vertexCode, int vertexBytes, uint* fragmentCode, int fragmentBytes,
        bool mesh, bool coarse, MeshBlend mode = MeshBlend.Opaque)
    {
        fixed (Format* formats = colors)
        fixed (VertexInputAttributeDescription* attributes = inputs)
        fixed (VertexInputBindingDescription* bindings = streams)
        fixed (byte* entry = "main\0"u8)
        {
            var vertexShader = new ShaderModuleCreateInfo
            {
                SType = StructureType.ShaderModuleCreateInfo,
                CodeSize = (nuint)vertexBytes,
                PCode = vertexCode,
            };
            var fragmentShader = vertexShader;
            fragmentShader.CodeSize = (nuint)fragmentBytes;
            fragmentShader.PCode = fragmentCode;

            var stages = new NativePair<PipelineShaderStageCreateInfo>();
            // Maintenance5 supplies SPIR-V through the shader stage's pNext chain.
            stages.First = new PipelineShaderStageCreateInfo
            {
                SType = StructureType.PipelineShaderStageCreateInfo,
                PNext = &vertexShader,
                Stage = mesh ? ShaderStageFlags.MeshBitExt : ShaderStageFlags.VertexBit,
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
            if (mode != MeshBlend.Opaque)
            {
                color.BlendEnable = true;
                color.SrcColorBlendFactor = color.SrcAlphaBlendFactor = BlendFactor.One;
                color.DstColorBlendFactor = color.DstAlphaBlendFactor = mode == MeshBlend.Weighted
                    ? BlendFactor.One : BlendFactor.OneMinusSrcAlpha;
            }
            var attachments = stackalloc PipelineColorBlendAttachmentState[colors.Length];
            for (int i = 0; i < colors.Length; i++) attachments[i] = color;
            var blend = new PipelineColorBlendStateCreateInfo
            {
                SType = StructureType.PipelineColorBlendStateCreateInfo,
                AttachmentCount = (uint)colors.Length,
                PAttachments = attachments,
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
            var rate = new PipelineFragmentShadingRateStateCreateInfoKHR
            {
                SType = StructureType.PipelineFragmentShadingRateStateCreateInfoKhr, FragmentSize = new(2, 2),
            };
            var rendering = new PipelineRenderingCreateInfo
            {
                SType = StructureType.PipelineRenderingCreateInfo,
                PNext = coarse ? &rate : null,
                ColorAttachmentCount = (uint)colors.Length,
                PColorAttachmentFormats = formats,
                DepthAttachmentFormat = depth,
            };
            var info = new GraphicsPipelineCreateInfo
            {
                SType = StructureType.GraphicsPipelineCreateInfo,
                PNext = &rendering,
                StageCount = 2,
                PStages = &stages.First,
                PVertexInputState = mesh ? null : &vertexInput,
                PInputAssemblyState = mesh ? null : &assembly,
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
