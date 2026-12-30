using System.Runtime.InteropServices;
using Silk.NET.Vulkan;
using Toy3D.Assets;
using Toy3D.Rendering;
using Toy3D.Vulkan;
using VulkanMemory;
using static Toy3D.Vulkan.VulkanApi;

namespace Toy3D;

public sealed unsafe partial class SceneRenderer
{
    private sealed class Mesh(BufferSlice slice, ulong indexOffset)
    {
        public BufferSlice Slice => slice;
        public ulong IndexOffset => indexOffset;
        public ulong LastUse;
    }

    private sealed class Texture(ImageTarget target)
    {
        public ImageTarget Target => target;
        public ulong LastUse;
    }

    private readonly Dictionary<MeshData, Mesh> _meshes = [];
    private readonly Dictionary<TextureData, Texture> _textures = [];
    private readonly Dictionary<Sampling, Sampler> _samplers = [];
    private readonly List<(BufferSlice Source, BufferSlice Target, ulong Relative)> _copies = [];
    private readonly List<(BufferSlice Source, ImageTarget Target, int Levels)> _transfers = [];
    private readonly List<ImageTarget> _newImages = [];
    private ulong _imageBytes;

    private void Prepare(RenderSlot slot, SceneFrame frame, bool trace, Extent2D extent, Format format, bool drawScene)
    {
        _copies.Clear();
        _transfers.Clear();
        _newImages.Clear();
        if (trace)
        {
            var film = PathTracer.Film(extent, frame.Trace!.Value.Aspect);
            bool replace = _tracer?.Matches(format, Strategy) != true;
            bool resize = replace || !_tracer!.Matches(film);
            bool rebuild = replace || !_tracer!.Matches(frame.TraceObjects);
            if (resize || rebuild)
            {
                // Descriptors and scene buffers can still be in use by another frame slot.
                foreach (var other in _slots) Wait(other);
            }
            if (replace)
            {
                _tracer?.Dispose();
                _tracer = null;
                _tracer = new(_context, Strategy, format);
            }
            if (resize) _tracer!.Resize(film);
            if (rebuild)
            {
                var scene = new TraceScene(_context, frame.TraceObjects, Strategy,
                    (target, bytes) => _copies.Add((StageUpload(bytes), target, 0)));
                _tracer!.SetScene(scene, map => new(GetSampler(map.Sampler), PrepareTexture(map.Image).View,
                    ImageLayout.ShaderReadOnlyOptimal));
            }
            else
            {
                foreach (var item in frame.TraceObjects)
                {
                    _textures[item.Color].LastUse = _serial;
                    if (item.Height != null) _textures[item.Height].LastUse = _serial;
                    if (item.Opacity != null) _textures[item.Opacity].LastUse = _serial;
                    if (item.Normal != null) _textures[item.Normal].LastUse = _serial;
                }
            }
        }
        else
        {
            if (_tracer != null)
            {
                foreach (var other in _slots) Wait(other);
                _tracer.Dispose();
                _tracer = null;
            }
            if (drawScene) PrepareMeshes(slot, frame);
        }
        foreach (var (key, mesh) in _meshes)
        {
            if (mesh.LastUse == _serial) continue;
            _geometry.Retire(mesh.Slice, mesh.LastUse);
            _meshes.Remove(key);
        }
        foreach (var (key, image) in _textures)
        {
            if (image.LastUse > _completed) continue;
            _imageBytes -= image.Target.Bytes;
            image.Target.Dispose();
            _textures.Remove(key);
        }
    }

    private void PrepareMeshes(RenderSlot slot, SceneFrame frame)
    {
        if (!frame.UploadInstances.IsEmpty)
        {
            var bytes = MemoryMarshal.AsBytes(frame.UploadInstances);
            if (slot.Instances.Size < (ulong)bytes.Length)
            {
                if (slot.Instances.Size != 0) _uploads.Retire(slot.Instances, slot.Submission);
                slot.Instances = default;
                slot.Instances = _uploads.Allocate(System.Numerics.BitOperations.RoundUpToPowerOf2((ulong)bytes.Length), 16);
            }
            _uploads.Write(slot.Instances, bytes);
        }
        foreach (var batch in frame.UploadBatches)
        {
            if (!_meshes.TryGetValue(batch.Mesh, out var mesh))
            {
                var vertices = MemoryMarshal.AsBytes(batch.Mesh.Vertices.AsSpan());
                var indices = MemoryMarshal.AsBytes(batch.Mesh.Indices.AsSpan());
                var allocation = _geometry.Allocate((ulong)vertices.Length + (ulong)indices.Length, 16);
                _meshes.Add(batch.Mesh, mesh = new(allocation, (ulong)vertices.Length));
                _copies.Add((StageUpload(vertices), allocation, 0));
                _copies.Add((StageUpload(indices), allocation, mesh.IndexOffset));
            }
            mesh.LastUse = _serial;
            PrepareTexture(batch.Texture);
        }
    }

    private ImageTarget PrepareTexture(TextureData image)
    {
        if (!_textures.TryGetValue(image, out var texture))
        {
            var target = new ImageTarget(_context, new((uint)image.Width, (uint)image.Height),
                image.Srgb ? Format.R8G8B8A8Srgb : Format.R8G8B8A8Unorm, (uint)image.Levels, false);
            _textures.Add(image, texture = new(target));
            _newImages.Add(target);
            _imageBytes += target.Bytes;
            _transfers.Add((StageUpload(image.Pixels), target, image.Levels));
        }
        texture.LastUse = _serial;
        return texture.Target;
    }

    private BufferSlice StageUpload(ReadOnlySpan<byte> bytes)
    {
        var slice = _uploads.Allocate((ulong)bytes.Length, 16);
        try { _uploads.Write(slice, bytes); }
        finally { _uploads.Retire(slice, _serial); }
        return slice;
    }

    private void Upload(CommandBuffer command)
    {
        foreach (var (source, target, relative) in _copies)
        {
            var copy = new BufferCopy(source.Offset, target.Offset + relative, source.Size);
            _vk.CmdCopyBuffer(command, source.Buffer, target.Buffer, 1, &copy);
        }
        foreach (var (source, target, levels) in _transfers)
        {
            uint w = target.Extent.Width, h = target.Extent.Height;
            ulong position = source.Offset;
            for (uint i = 0; i < levels; i++)
            {
                var copy = new BufferImageCopy
                {
                    BufferOffset = position,
                    ImageSubresource = new() { AspectMask = ImageAspectFlags.ColorBit, MipLevel = i, LayerCount = 1 },
                    ImageExtent = new(w, h, 1),
                };
                _vk.CmdCopyBufferToImage(command, source.Buffer, target.Image, ImageLayout.TransferDstOptimal, 1, &copy);
                position += 4UL * w * h;
                w = Math.Max(1u, w / 2);
                h = Math.Max(1u, h / 2);
            }
        }
    }

    private Sampler GetSampler(Sampling sampling)
    {
        if (_samplers.TryGetValue(sampling, out var sampler)) return sampler;
        var info = new SamplerCreateInfo
        {
            SType = StructureType.SamplerCreateInfo,
            MagFilter = sampling.Nearest ? Filter.Nearest : Filter.Linear,
            MinFilter = sampling.NearestMin ? Filter.Nearest : Filter.Linear,
            MipmapMode = sampling.NearestMip ? SamplerMipmapMode.Nearest : SamplerMipmapMode.Linear,
            MaxLod = sampling.DisableMips ? 0 : Vk.LodClampNone,
            AddressModeU = Wrap(sampling.U), AddressModeV = Wrap(sampling.V), AddressModeW = SamplerAddressMode.Repeat,
        };
        Check(_vk.CreateSampler(_device, &info, null, out sampler), "vkCreateSampler");
        _samplers.Add(sampling, sampler);
        return sampler;

        static SamplerAddressMode Wrap(WrapMode mode) => mode switch
        {
            WrapMode.Mirror => SamplerAddressMode.MirroredRepeat,
            WrapMode.Clamp => SamplerAddressMode.ClampToEdge,
            _ => SamplerAddressMode.Repeat,
        };
    }
}
