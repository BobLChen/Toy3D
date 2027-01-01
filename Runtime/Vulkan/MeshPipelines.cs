using System.Runtime.InteropServices;
using Silk.NET.Vulkan;
using Toy3D.Assets;
using Toy3D.Rendering;
using Toy3D.Shaders;
using static Toy3D.Vulkan.VulkanApi;

namespace Toy3D.Vulkan;

internal sealed class MeshPipelines : IDisposable
{
    internal const Format DepthFormat = Format.D32Sfloat;
    internal sealed record Program(Pipeline Pipeline, VulkanShaderLayout Layout);
    private readonly record struct Key(Format Format, string Vertex, string Fragment, bool Fullscreen);
    private sealed class Entry(Task<Program> build)
    {
        public Task<Program> Build => build;
        public ulong LastUse;
    }

    private readonly VulkanContext _context;
    private readonly PipelineCache _cache;
    private readonly Dictionary<Key, Entry> _entries = [];
    private readonly SemaphoreSlim _workers = new(2);
    public int Count => _entries.Count;

    public unsafe MeshPipelines(VulkanContext context)
    {
        _context = context;
        var info = new PipelineCacheCreateInfo { SType = StructureType.PipelineCacheCreateInfo };
        Check(context.Api.CreatePipelineCache(context.Device, &info, null, out _cache), "vkCreatePipelineCache");
    }

    public Task<Program> Request(ShaderVariant variant, Format format, ulong submission, bool fullscreen = false)
    {
        var shader = variant.Interface;
        var key = new Key(format, shader.Vertex.CodeHash, shader.Fragment.CodeHash, fullscreen);
        if (!_entries.TryGetValue(key, out var entry))
        {
            entry = new(Build(variant, format, fullscreen));
            _entries.Add(key, entry);
        }
        entry.LastUse = submission;
        return entry.Build;
    }

    // Keep the worker closure off the per-draw cache hit path.
    private Task<Program> Build(ShaderVariant variant, Format format, bool fullscreen)
    {
        var shader = variant.Interface;
        var attributes = fullscreen ? ValidateFullscreen(shader) : Validate(shader);
        return Task.Run(async () =>
        {
            await _workers.WaitAsync().ConfigureAwait(false);
            try
            {
                var layout = new VulkanShaderLayout(_context.Api, _context.PhysicalDevice, _context.Device, shader);
                try
                {
                    var pipeline = VulkanPipeline.Create(_context, variant, format, layout.Pipeline,
                        attributes, fullscreen ? [] : Bindings, fullscreen ? Format.Undefined : DepthFormat, _cache);
                    return new Program(pipeline, layout);
                }
                catch { layout.Dispose(); throw; }
            }
            finally { _workers.Release(); }
        });
    }

    public void Collect(ulong completed)
    {
        foreach (var (key, entry) in _entries)
        {
            if (!entry.Build.IsCompleted || entry.LastUse > completed ||
                !entry.Build.IsFaulted && completed - entry.LastUse < 120 && _entries.Count <= 128) continue;
            _entries.Remove(key);
            Release(entry);
        }
    }

    internal static readonly VertexInputBindingDescription[] Bindings =
    [
        new() { Binding = 0, Stride = (uint)Marshal.SizeOf<Vertex>(), InputRate = VertexInputRate.Vertex },
        new() { Binding = 1, Stride = (uint)Marshal.SizeOf<InstanceData>(), InputRate = VertexInputRate.Instance },
    ];

    private static VertexInputAttributeDescription[] ValidateFullscreen(ShaderInterface shader)
    {
        if (shader.Vertex.Inputs is not [] ||
            shader.Bindings is not [{ Set: 0, Binding: 0, Count: 1, Type: DescriptorType.CombinedImageSampler,
                Stages: ShaderStageFlags.FragmentBit }] ||
            shader.PushConstants is not [{ Offset: 0, Size: 16, Stages: ShaderStageFlags.FragmentBit,
                Fields: [{ Offset: 0, Type: "vec4" }] }] ||
            shader.Fragment.Outputs is not [{ Location: 0, Format: Format.R32G32B32A32Sfloat }])
            throw new InvalidDataException("Fullscreen passes require one source sampler, a fragment vec4 and one color output.");
        return [];
    }

    internal static VertexInputAttributeDescription[] Validate(ShaderInterface shader)
    {
        if (shader.Bindings is not [{ Set: 0, Binding: 0, Count: 1, Type: DescriptorType.CombinedImageSampler,
                Stages: ShaderStageFlags.FragmentBit }] ||
            shader.PushConstants is not [{ Offset: 0, Size: 96, Stages: ShaderStageFlags.VertexBit,
                Fields: [{ Offset: 0, Type: "mat4x4" }, { Offset: 64, Type: "vec4" }, { Offset: 80, Type: "vec4" }] }] ||
            shader.Fragment.Outputs is not [{ Location: 0, Format: Format.R32G32B32A32Sfloat }])
            throw new InvalidDataException("Shader does not match the mesh scene or albedo layout.");

        return Inputs(shader);
    }

    internal static VertexInputAttributeDescription[] Inputs(ShaderInterface shader)
    {
        return shader.Vertex.Inputs.Select(v => new VertexInputAttributeDescription
        {
            Location = v.Location,
            Binding = v.Location < 3 ? 0u : 1u,
            Format = v.Format,
            Offset = (v.Location, v.Format) switch
            {
                (0 or 1, Format.R32G32B32Sfloat) => 12 * v.Location,
                (2, Format.R32G32Sfloat) => 24,
                (>= 3 and <= 7, Format.R32G32B32A32Sfloat) => 16 * (v.Location - 3),
                (8, Format.R32G32Sfloat) => 80,
                (9, Format.R32G32Sfloat) => 88,
                (10, Format.R32G32B32Sfloat) => 96,
                (15, Format.R32Sfloat) => 172,
                (>= 11 and <= 14, Format.R32G32B32A32Sfloat) => 108 + 16 * (v.Location - 11),
                _ => throw new InvalidDataException($"Unexpected mesh vertex input at {v.Location}."),
            },
        }).ToArray();
    }

    private unsafe void Release(Entry entry)
    {
        Program program;
        try { program = entry.Build.GetAwaiter().GetResult(); }
        catch { return; } // Failed builds release their layouts on the worker.
        _context.Api.DestroyPipeline(_context.Device, program.Pipeline, null);
        program.Layout.Dispose();
    }

    public unsafe void Dispose()
    {
        foreach (var entry in _entries.Values) Release(entry);
        _entries.Clear();
        _workers.Dispose();
        _context.Api.DestroyPipelineCache(_context.Device, _cache, null);
    }
}
