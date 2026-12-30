using System.IO.MemoryMappedFiles;
using System.Numerics;
using System.Runtime.InteropServices;
using F = Toy3D.Assets.Build.FbxNative;

namespace Toy3D.Assets.Build;

internal sealed unsafe partial class FbxImporter
{
    public const string Version = "ufbx-0.25.0-3";
    private readonly string _directory;
    private readonly ImportPackage _package;
    private readonly ImportSettings _settings;
    private readonly CancellationToken _token;
    private readonly nint _scene;
    private readonly F.Scene _info;
    private readonly ModelElement[] _elements;
    private readonly Dictionary<nint, Guid> _objects = [];
    private readonly Dictionary<nint, Guid> _content = [];
    private readonly Dictionary<int, int[]> _slots = [];
    private readonly Dictionary<string, int> _names = new(StringComparer.Ordinal);
    private readonly Guid _document;
    private ReadOnlySpan<nint> Pointers => _info.Elements.As<nint>();

    public static void Import(string path, ImportSettings settings, ImportPackage package, CancellationToken token)
    {
        if (!Environment.Is64BitProcess || !BitConverter.IsLittleEndian)
            throw new PlatformNotSupportedException("FBX import requires a little-endian 64-bit host.");
        using var stream = File.OpenRead(path);
        if (stream.Length is <= 0 or > ProjectPaths.MaxFile) throw new InvalidDataException("Invalid FBX size.");
        using var mapping = MemoryMappedFile.CreateFromFile(stream, null, 0, MemoryMappedFileAccess.Read, HandleInheritability.None, true);
        using var view = mapping.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read);
        byte* bytes = null;
        view.SafeMemoryMappedViewHandle.AcquirePointer(ref bytes);
        try
        {
            byte* error = stackalloc byte[1024];
            var scene = F.Open(bytes, (nuint)stream.Length, out var info, error, 1024);
            if (scene == 0) throw new InvalidDataException($"FBX load failed: {Marshal.PtrToStringUTF8((nint)error)}");
            try { new FbxImporter(path, settings, package, token, scene, info).Build(bytes, (int)stream.Length); }
            finally { F.Close(scene); }
        }
        finally { view.SafeMemoryMappedViewHandle.ReleasePointer(); }
    }

    private FbxImporter(string path, ImportSettings settings, ImportPackage package, CancellationToken token,
        nint scene, F.Scene info)
    {
        _directory = Path.GetDirectoryName(path)!;
        _package = package;
        _settings = settings;
        _token = token;
        _scene = scene;
        _info = info;
        if (info.Elements.Length > 1_000_000 || info.Links.Length > 2_000_000 || info.Nodes is < 1 or > 1_000_000 ||
            info.Root == 0 || info.Files.Length > 65536) throw new InvalidDataException("Invalid or oversized FBX scene.");
        _elements = new ModelElement[info.Elements.Count];
        _document = package.Child("Document");
    }

    private void Build(byte* bytes, int size)
    {
        _extensions = new FbxExtensionValues(bytes, size, _info.Root);
        for (int i = 0; i < _elements.Length; i++)
        {
            F.ElementInfo(Pointers[i], out var e);
            if (e.Id != i || (uint)e.Type > (uint)ModelElementType.MetadataObject)
                throw new InvalidDataException("Unsupported FBX element table.");
            string name = e.Name.ToString();
            var type = (ModelElementType)e.Type;
            Guid asset = _document;
            if (Split(type) != null)
            {
                var key = $"{type}/{name}";
                int sequence = _names.GetValueOrDefault(key);
                _names[key] = sequence + 1;
                asset = _package.Child($"{key}/{sequence}");
                if (e.Dom != 0) _objects.TryAdd(e.Dom, asset);
            }
            _elements[i] = new(type, name, asset);
        }
        ImportTextures();
        var nodes = new ModelNode[_info.Nodes];
        for (int i = 0; i < _elements.Length; i++)
        {
            _token.ThrowIfCancellationRequested();
            var element = _elements[i];
            if (Split(element.Type) is not { } kind) continue;
            nint ptr = Pointers[i];
            F.ElementInfo(ptr, out var e);
            if (kind == AssetKind.Model)
            {
                F.MeshInfo(ptr, out var mesh);
                if (mesh.Indices == 0) kind = AssetKind.Geometry;
            }
            IEnumerable<Guid>? deps = null;
            if (_materials.TryGetValue(i, out var material))
                deps = material.Textures.Select(m => m.Texture).Where(id => id != Guid.Empty);
            if (kind == AssetKind.Media)
            {
                _content[e.Dom] = element.Asset;
                if (element.Type == ModelElementType.CacheFile) deps = CacheFiles(ptr, element.Asset);
            }
            var name = $"{kind}/{element.Type}-{e.Index:D4}-{SafeName(element.Name, element.Type.ToString())}.{kind.ToString().ToLowerInvariant()}";
            _package.Add(element.Asset, name, kind, stream => AssetFile.Write(stream, kind, fields =>
            {
                switch (kind)
                {
                    case AssetKind.Model: WriteMesh(ptr, i, fields); break;
                    case AssetKind.ModelMaterial: material!.Write(fields); break;
                    case AssetKind.Animation: WriteAnimation(ptr, fields); break;
                    case AssetKind.Skin: WriteCluster(ptr, fields); break;
                    case AssetKind.Morph: WriteShape(ptr, fields); break;
                    case AssetKind.Camera:
                        F.CameraInfo(ptr, out var c);
                        new CameraData((float)c.Fov, (float)c.Near, (float)c.Far, (float)c.Aspect, (float)c.Ortho,
                            (float)c.Focal, c.Projection != 0).Write(fields);
                        break;
                    case AssetKind.Light:
                        F.LightInfo(ptr, out var l);
                        new LightData(l.Color.Value, l.Direction.Value, (float)l.Intensity, (float)l.Inner,
                            (float)l.Outer, (ModelLightType)l.Type, l.Shadows != 0).Write(fields);
                        break;
                    case AssetKind.Media: WriteMedia(ptr, fields); break;
                }
                WriteAttributes(fields, e.Dom, element.Asset);
            }), deps);
        }

        for (int i = 0; i < _elements.Length; i++)
        {
            if (_elements[i].Type != ModelElementType.Node) continue;
            F.ElementInfo(Pointers[i], out var e);
            F.NodeInfo(Pointers[i], out var n);
            var slots = _slots.GetValueOrDefault(n.Mesh) ?? [];
            var materials = new Guid[slots.Length];
            for (int j = 0; j < slots.Length; ++j)
                if ((uint)slots[j] < n.Materials.Length) materials[j] = Asset(F.Id(n.Materials.As<nint>()[slots[j]]));
            if (e.Index < 0 || e.Index >= nodes.Length || n.Parent >= e.Index || e.Index > 0 && n.Parent < 0)
                throw new InvalidDataException("Invalid FBX node order.");
            nodes[e.Index] = new(i, n.Parent, n.Position.Value, n.Rotation.Rotation, n.Scale.Value, n.Visible != 0,
                slots.Length > 0 ? Asset(n.Mesh) : default, materials, Asset(n.Camera), Asset(n.Light), Asset(n.Bone));
        }

        var links = new ModelConnection[_info.Links.Count];
        int cursor = 0;
        foreach (var c in _info.Links.As<F.Link>())
            links[cursor++] = new(F.Id(c.Source), F.Id(c.Destination), c.SourceName.ToString(), c.DestinationName.ToString());
        _package.Add(_document, "Document.metadata", AssetKind.Metadata, stream =>
            AssetFile.Write(stream, AssetKind.Metadata, fields => WriteAttributes(fields, _info.Root, _document)));
        var channels = new List<ModelMorphChannel>();
        for (int i = 0; i < _elements.Length; i++)
        {
            if (_elements[i].Type != ModelElementType.BlendChannel) continue;
            float weight = (float)F.BlendInfo(Pointers[i], out var keys);
            var frames = new List<ModelMorphKey>();
            foreach (var key in keys.As<F.BlendKey>())
            {
                if (key.Shape == 0) continue;
                frames.Add(new(F.Id(key.Shape), (float)key.Weight));
            }
            if (frames.Count != 0) channels.Add(new(i, weight, frames.ToArray()));
        }
        var scene = new ModelSceneData(_info.Version, _info.Fps, nodes, _elements, links) { Morphs = channels.ToArray() };
        _package.Add(_package.Id, "", AssetKind.ModelScene, scene.Save, _package.Entries.Select(a => a.Id));

        Guid Asset(int i) => i < 0 ? default : _elements[i].Asset;
    }

    private static AssetKind? Split(ModelElementType type) => type switch
    {
        ModelElementType.Mesh => AssetKind.Model,
        ModelElementType.Material => AssetKind.ModelMaterial,
        ModelElementType.AnimationStack => AssetKind.Animation,
        ModelElementType.Light => AssetKind.Light,
        ModelElementType.Camera => AssetKind.Camera,
        ModelElementType.Bone => AssetKind.Skeleton,
        ModelElementType.SkinCluster => AssetKind.Skin,
        ModelElementType.BlendShape => AssetKind.Morph,
        ModelElementType.Pose => AssetKind.Pose,
        ModelElementType.Constraint => AssetKind.Constraint,
        ModelElementType.AudioClip or ModelElementType.CacheFile => AssetKind.Media,
        >= ModelElementType.LineCurve and <= ModelElementType.ProceduralGeometry => AssetKind.Geometry,
        _ => null,
    };

    private static string SafeName(string name, string fallback)
    {
        if (string.IsNullOrWhiteSpace(name)) return fallback;
        return new string(name.Take(64).Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_').ToArray());
    }

    private void WriteMesh(nint ptr, int id, AssetWriter fields)
    {
        F.MeshInfo(ptr, out var info);
        int count = checked((int)info.Corners);
        if (info.Parts is 0 or > 65536 || count <= 0 || count * 40L + (long)info.Indices * 4L > ProjectPaths.MaxFile)
            throw new InvalidDataException("Invalid or oversized FBX mesh.");
        var vertices = GC.AllocateUninitializedArray<Vertex>(count);
        var points = GC.AllocateUninitializedArray<uint>(count);
        var indices = GC.AllocateUninitializedArray<uint>((int)info.Indices);
        var parts = new F.Part[(int)info.Parts];
        var remap = System.Buffers.ArrayPool<uint>.Shared.Rent(count);
        int unique;
        try
        {
            fixed (Vertex* v = vertices)
            fixed (uint* p = points, r = remap, ix = indices)
            fixed (F.Part* m = parts)
                unique = checked((int)F.Geometry(ptr, v, p, r, ix, m));
        }
        finally { System.Buffers.ArrayPool<uint>.Shared.Return(remap); }
        if (unique < 1 || unique > count) throw new InvalidDataException("FBX triangulation failed.");
        var ranges = new List<MeshPart>();
        int start = 0;
        foreach (var part in parts)
        {
            if (part.Count == 0) continue;
            ranges.Add(new(start, part.Count, Vector4.One));
            start += part.Count;
        }
        var slots = parts.Where(p => p.Count > 0).Select(p => p.Slot).ToArray();
        _slots.Add(id, slots);
        MeshData.WriteModel(fields, vertices.AsSpan(0, unique), indices, ranges.ToArray(), points.AsSpan(0, unique), slots);
    }
}
