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
        public SkinInput? SkinSource;
        public InfluenceBuffer? Influences;
        public ulong PoseRevision;
    }

    private sealed class Texture(ImageTarget target)
    {
        public ImageTarget Target => target;
        public ulong LastUse;
    }

    private readonly Dictionary<MeshData, Mesh> _meshes = [];
    internal BufferSlice Geometry(MeshData mesh) => _meshes[mesh].Slice;
    private readonly Dictionary<TextureData, Texture> _textures = [];
    private readonly Dictionary<Sampling, Sampler> _samplers = [];
    private readonly List<(BufferSlice Source, BufferSlice Target, ulong Relative)> _copies = [];
    private readonly List<(BufferSlice Source, ImageTarget Target, TextureInfo Info)> _transfers = [];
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
            bool changed = replace || !_tracer!.Matches(frame.TraceObjects);
            if (resize || changed)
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
            if (changed)
            {
                void Queue(BufferSlice target, ReadOnlySpan<byte> bytes) => _copies.Add((StageUpload(bytes), target, 0));
                DescriptorImageInfo Bind(TraceGeometry.Map map) => new(GetSampler(map.Sampler),
                    PrepareTexture(map.Image).View, ImageLayout.ShaderReadOnlyOptimal);
                if (!_tracer!.TryUpdateMaterials(frame.TraceObjects, Queue, Bind))
                {
                    var scene = new TraceScene(_context, frame.TraceObjects, Strategy, Queue);
                    _tracer.SetScene(scene, Bind);
                    TraceSceneBuilds++;
                }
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
            if (drawScene)
            {
                try { PrepareMeshes(slot, frame); }
                finally
                {
                    foreach (var input in _replacedInputs) ReleaseInput(input);
                    _replacedInputs.Clear();
                }
            }
        }
        TrimParticles(all: false);
        foreach (var (key, mesh) in _meshes)
        {
            if (mesh.LastUse == _serial) continue;
            RetireMesh(mesh);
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
        foreach (var effect in frame.ParticleBatches) QueueParticles(effect);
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
            frame.Skins.TryGetValue(batch.Mesh, out var skin);
            if (!_meshes.TryGetValue(batch.Mesh, out var mesh))
            {
                var vertices = MemoryMarshal.AsBytes(batch.Mesh.Vertices.AsSpan());
                var indices = MemoryMarshal.AsBytes(batch.Mesh.Indices.AsSpan());
                var alignment = skin == null ? 16UL : Math.Max(_styleAlignment, 16);
                var allocation = _geometry.Allocate((ulong)vertices.Length + (ulong)indices.Length, alignment);
                _meshes.Add(batch.Mesh, mesh = new(allocation, (ulong)vertices.Length));
                if (skin == null) _copies.Add((StageUpload(vertices), allocation, 0));
                _copies.Add((StageUpload(indices), allocation, mesh.IndexOffset));
            }
            mesh.LastUse = _serial;
            if (skin != null && mesh.PoseRevision != skin.PoseRevision) QueueSkin(mesh, skin);
            PrepareTexture(batch.Texture);
        }
    }

    private ImageTarget PrepareTexture(TextureData image)
    {
        if (!_textures.TryGetValue(image, out var texture))
        {
            var data = _context.SupportsBC ? image : BlockCompression.Expand(image);
            var format = data.Format switch
            {
                TextureFormat.BC1 => data.Srgb ? Format.BC1RgbSrgbBlock : Format.BC1RgbUnormBlock,
                TextureFormat.BC2 => data.Srgb ? Format.BC2SrgbBlock : Format.BC2UnormBlock,
                TextureFormat.BC3 => data.Srgb ? Format.BC3SrgbBlock : Format.BC3UnormBlock,
                TextureFormat.BC4 => Format.BC4UnormBlock,
                TextureFormat.BC5 => Format.BC5UnormBlock,
                TextureFormat.BC6H => Format.BC6HUfloatBlock,
                TextureFormat.BC7 => data.Srgb ? Format.BC7SrgbBlock : Format.BC7UnormBlock,
                TextureFormat.Rgba16Float => Format.R16G16B16A16Sfloat,
                TextureFormat.Rgba8 => data.Srgb ? Format.R8G8B8A8Srgb : Format.R8G8B8A8Unorm,
                _ => throw new InvalidDataException("Unsupported texture format."),
            };
            var target = new ImageTarget(_context, new((uint)data.Width, (uint)data.Height), format, (uint)data.Levels, false);
            _textures.Add(image, texture = new(target));
            _newImages.Add(target);
            _imageBytes += target.Bytes;
            _transfers.Add((StageUpload(data.Pixels), target, data.Info));
        }
        texture.LastUse = _serial;
        return texture.Target;
    }

    private BufferSlice StageUpload(ReadOnlySpan<byte> bytes) => StageUpload(bytes, 16);

    private BufferSlice StageUpload(ReadOnlySpan<byte> bytes, ulong alignment)
    {
        var slice = _uploads.Allocate((ulong)bytes.Length, alignment);
        try { _uploads.Write(slice, bytes); }
        finally { _uploads.Retire(slice, _serial); }
        return slice;
    }

    private void Upload(CommandBuffer command)
    {
        if (_skins.Count != 0 && LastSkinning.SourceBytes != 0)
            TraceScene.Barrier(_vk, command, PipelineStageFlags2.ComputeShaderBit, AccessFlags2.ShaderStorageReadBit,
                PipelineStageFlags2.CopyBit, AccessFlags2.TransferWriteBit);
        foreach (var (source, target, relative) in _copies)
        {
            var copy = new BufferCopy(source.Offset, target.Offset + relative, source.Size);
            _vk.CmdCopyBuffer(command, source.Buffer, target.Buffer, 1, &copy);
        }
        foreach (var (source, target, info) in _transfers)
        {
            uint w = target.Extent.Width, h = target.Extent.Height;
            ulong position = source.Offset;
            for (uint i = 0; i < info.Levels; i++)
            {
                var copy = new BufferImageCopy
                {
                    BufferOffset = position,
                    ImageSubresource = new() { AspectMask = ImageAspectFlags.ColorBit, MipLevel = i, LayerCount = 1 },
                    ImageExtent = new(w, h, 1),
                };
                _vk.CmdCopyBufferToImage(command, source.Buffer, target.Image, ImageLayout.TransferDstOptimal, 1, &copy);
                position += (ulong)info.MipSize((int)i);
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
