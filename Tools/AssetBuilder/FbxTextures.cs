using System.Numerics;
using System.Security.Cryptography;
using System.Xml;
using F = Toy3D.Assets.Build.FbxNative;

namespace Toy3D.Assets.Build;

internal sealed unsafe partial class FbxImporter
{
    private readonly Dictionary<int, ModelMaterialData> _materials = [];
    private readonly Dictionary<(int File, TextureUsage Usage), Guid> _textures = [];
    private readonly Dictionary<int, Guid> _firstUse = [];

    private void ImportTextures()
    {
        for (int i = 0; i < _elements.Length; i++)
        {
            if (_elements[i].Type != ModelElementType.Material) continue;
            F.MaterialInfo(Pointers[i], out var m);
            var bindings = new List<ModelTexture>();
            foreach (var binding in m.Textures.As<F.Binding>())
            {
                string prop = binding.Property.ToString(), shader = binding.ShaderProperty.ToString();
                var usage = Usage(prop + " " + shader);
                F.TextureInfo(binding.Texture, out var t);
                if (t.File >= 0) Bind(binding.Texture, t);
                else foreach (var child in t.Files.As<nint>())
                {
                    F.TextureInfo(child, out var file);
                    if (file.File >= 0) Bind(child, file);
                }

                void Bind(nint ptr, F.Texture texture)
                {
                    var id = Texture(texture.File, usage);
                    Assign(F.Id(ptr), id);
                    Assign(texture.Video, id);
                    bindings.Add(new(prop, shader, texture.UV.ToString(), id, usage, (WrapMode)texture.U, (WrapMode)texture.V));
                }
            }
            _materials.Add(i, new(new Vector4(m.Color.Value, (float)m.Opacity), m.Emission.Value, (float)m.Roughness,
                (float)m.Metalness, bindings.ToArray()));
        }

        for (int i = 0; i < _info.Files.Count; i++)
            if (!_firstUse.ContainsKey(i)) Texture(i, TextureUsage.Auto);
        for (int i = 0; i < _elements.Length; i++)
        {
            if (_elements[i].Type != ModelElementType.Texture) continue;
            F.TextureInfo(Pointers[i], out var t);
            if (t.File < 0) continue;
            Assign(i, _firstUse[t.File]);
            Assign(t.Video, _firstUse[t.File]);
        }
        // A Video with no Texture connection is still an authored media resource.
        for (int i = 0; i < _elements.Length; i++)
        {
            if (_elements[i].Type != ModelElementType.Video || _elements[i].Asset != _document) continue;
            F.MediaInfo(Pointers[i], out var media);
            if (media.Content.Count == 0 && media.Relative.Count == 0 && media.Absolute.Count == 0) continue;
            Assign(i, CookTexture(_info.Files.Count + i, media, TextureUsage.Auto));
        }

        void Assign(int element, Guid asset)
        {
            if (element < 0 || _elements[element].Asset != _document) return;
            _elements[element] = _elements[element] with { Asset = asset };
            F.ElementInfo(Pointers[element], out var e);
            if (e.Dom != 0) _content[e.Dom] = asset;
        }
    }

    private static TextureUsage Usage(string name)
    {
        name = name.ToLowerInvariant();
        if (name.Contains("normal")) return TextureUsage.Normal;
        if (name.Contains("bump") || name.Contains("displace") || name.Contains("height")) return TextureUsage.Height;
        if (name.Contains("opacity") || name.Contains("transparen") || name.Contains("alpha")) return TextureUsage.Opacity;
        if (name.Contains("occlusion")) return TextureUsage.Occlusion;
        if (name.Contains("metal") && name.Contains("rough")) return TextureUsage.Linear;
        if (name.Contains("rough")) return TextureUsage.Roughness;
        if (name.Contains("metal")) return TextureUsage.Metallic;
        if (name.Contains("gloss") || name.Contains("mask") || name.Contains("factor")) return TextureUsage.Mask;
        if (name.Contains("color") || name.Contains("albedo") || name.Contains("diffuse") || name.Contains("emiss"))
            return TextureUsage.Color;
        return TextureUsage.Auto;
    }

    private Guid Texture(int file, TextureUsage usage)
    {
        if ((uint)file >= _info.Files.Length) throw new InvalidDataException("Invalid texture file index.");
        F.FileInfo(_scene, (nuint)file, out var media);
        if (usage == TextureUsage.Auto) usage = TextureImporter.InferUsage(Name(media));
        if (_textures.TryGetValue((file, usage), out var existing)) return existing;
        Guid id = CookTexture(file, media, usage);
        _textures.Add((file, usage), id);
        _firstUse.TryAdd(file, id);
        return id;
    }

    private Guid CookTexture(int index, F.Media media, TextureUsage usage)
    {
        _token.ThrowIfCancellationRequested();
        string name = Name(media);
        Guid id = _package.Child($"Texture/{index}/{usage}");
        using var stream = Open(media);
        var settings = _settings with { Id = id, Usage = _settings.Usage == TextureUsage.Auto ? usage : _settings.Usage };
        var texture = TextureImporter.Compile(stream, name, settings);
        string stem = SafeName(Path.GetFileNameWithoutExtension(name), "Image");
        _package.Add(id, $"Texture/{index:D4}-{stem}-{usage}.texture", AssetKind.Texture, texture.Save);
        return id;
    }

    private static string Name(F.Media media) =>
        Path.GetFileName((media.Relative.Count > 0 ? media.Relative : media.Absolute).ToString().Replace('\\', '/'));

    private Stream Open(F.Media media)
    {
        if (media.Content.Count > 0)
            return new UnmanagedMemoryStream((byte*)media.Content.Data, media.Content.Count);

        // Never open an authored absolute path. Only resolve below the explicitly imported file's folder.
        string relative = media.Relative.ToString().Replace('\\', '/');
        while (relative.StartsWith("./", StringComparison.Ordinal)) relative = relative[2..];
        if (relative.Length == 0 || Path.IsPathRooted(relative) || relative.Contains(':')) relative = Name(media);
        string path = ProjectPaths.Resolve(_directory, relative);
        if (!File.Exists(path))
        {
            relative = Name(media);
            path = ProjectPaths.Resolve(_directory, relative);
        }
        if (!File.Exists(path)) throw new InvalidDataException($"Missing FBX media '{Name(media)}'.");
        return OpenTracked(relative);
    }

    private FileStream OpenTracked(string relative)
    {
        var file = File.OpenRead(ProjectPaths.Resolve(_directory, relative));
        try
        {
            if (file.Length > ProjectPaths.MaxFile) throw new InvalidDataException("Oversized external media.");
            _package.Track(relative, Convert.ToHexString(SHA256.HashData(file)));
            file.Position = 0;
            return file;
        }
        catch { file.Dispose(); throw; }
    }

    // Maya cache XML describes the data files. Keep each file independently addressable by the VFS.
    private Guid[] CacheFiles(nint ptr, Guid cache)
    {
        F.MediaInfo(ptr, out var media);
        if (!Name(media).EndsWith(".xml", StringComparison.OrdinalIgnoreCase)) return [];
        using var descriptor = Open(media);
        using var reader = XmlReader.Create(descriptor, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 4 * 1024 * 1024,
        });
        if (!reader.ReadToFollowing("cacheType")) throw new InvalidDataException("Missing Maya cache description.");
        string extension = reader.GetAttribute("Format")?.ToLowerInvariant() switch
        {
            "mcx" => ".mcx",
            "mcc" or "mc" => ".mc",
            _ => throw new InvalidDataException("Unsupported Maya cache format."),
        };
        bool perFrame = reader.GetAttribute("Type") switch
        {
            "OneFile" => false,
            "OneFilePerFrame" => true,
            _ => throw new InvalidDataException("Unsupported Maya cache layout."),
        };
        string directory = descriptor is FileStream source ? Path.GetDirectoryName(source.Name)! : _directory;
        string stem = Path.GetFileNameWithoutExtension(Name(media));
        var result = new List<Guid>();
        foreach (var path in Directory.EnumerateFiles(directory, "*" + extension).Order(StringComparer.Ordinal))
        {
            string name = Path.GetFileNameWithoutExtension(path);
            if (perFrame ? !IsFrame(name, stem) : !name.Equals(stem, StringComparison.OrdinalIgnoreCase)) continue;
            string relative = ProjectPaths.Normalize(Path.GetRelativePath(_directory, path));
            Guid id = _package.Child($"{cache:N}/{name}");
            using var content = OpenTracked(relative);
            _package.Add(id, $"Media/{cache:N}/{SafeName(name, "Cache")}-{result.Count}.media", AssetKind.Media,
                stream => AssetFile.Write(stream, AssetKind.Media, fields =>
                {
                    fields.Field(1, w => content.CopyTo(w.BaseStream));
                    fields.Field(2, w => w.Write(Path.GetFileName(path)), required: false);
                }));
            result.Add(id);
        }
        if (result.Count == 0) throw new InvalidDataException("Missing Maya geometry cache data.");
        return result.ToArray();

        static bool IsFrame(string name, string stem)
        {
            if (!name.StartsWith(stem + "Frame", StringComparison.OrdinalIgnoreCase)) return false;
            var parts = name[(stem.Length + 5)..].Split("Tick", StringSplitOptions.None);
            return parts.Length is 1 or 2 && parts.All(p => int.TryParse(p, out _));
        }
    }

    private void WriteMedia(nint ptr, AssetWriter fields)
    {
        F.MediaInfo(ptr, out var media);
        if (media.Content.Count == 0 && media.Relative.Count == 0 && media.Absolute.Count == 0) return;
        using var stream = Open(media);
        fields.Field(1, w => stream.CopyTo(w.BaseStream));
    }
}
