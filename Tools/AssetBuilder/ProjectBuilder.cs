using System.IO.Compression;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Toy3D.Shaders.Compiler;

namespace Toy3D.Assets.Build;

public interface IAssetImporter
{
    AssetKind Kind { get; }
    string Version { get; }
    IEnumerable<string> Dependencies(string file);
    byte[] Import(string file, ImportSettings settings, Func<string, Guid> resolve);
}

public sealed record BuildResult(AssetCatalog Catalog, int Built, int Reused);

/// <summary>Content-addressed outputs. Only a successful build publishes a new catalog.</summary>
public sealed partial class ProjectBuilder(ProjectPaths paths, params IAssetImporter[] importers)
{
    private sealed record Source(string Path, string File, ImportSettings Settings, AssetKind Kind, string Hash, int Length)
    {
        public bool PriorBlobPresent { get; set; }
    }

    private readonly ProjectAssetStore _store = new(paths);
    private readonly Dictionary<AssetKind, IAssetImporter> _importers = Defaults(importers);

    private static Source Discover(string path, string file, ImportSettings settings, FileStream stream)
    {
        long length = stream.Length;
        if (length > ProjectPaths.MaxFile) throw new InvalidDataException($"Oversized source '{path}'.");
        Span<byte> digest = stackalloc byte[SHA256.HashSizeInBytes];
        SHA256.HashData(stream, digest);
        string hash = Convert.ToHexString(digest);
        if (stream.Position != length) throw new IOException($"Source changed during discovery: {path}.");
        return new(path, file, settings, KindOf(file), hash, (int)length);
    }

    private readonly record struct Discovery(Source? Source, bool NewMetadata, ExceptionDispatchInfo? Error);

    // Discovery is read-only. Keep writes, ID checks and importer callbacks on the
    // calling thread in path order, including when multiple files fail in one batch.
    private Discovery ReadSource(string file, AssetCatalog? previous)
    {
        try
        {
            string root = paths.Sources;
            string path = ProjectPaths.Normalize(Path.GetRelativePath(root, file));
            // Validate the parent chain and both adjacent leaves, without walking
            // all the same directories twice for a single pair.
            string input = ProjectPaths.Resolve(root, path);
            string meta = ProjectPaths.Resolve(Path.GetDirectoryName(input)!, Path.GetFileName(input) + ".meta", out bool exists);
            var settings = exists ? ProjectPaths.ReadJson<ImportSettings>(meta) : new ImportSettings(Guid.NewGuid());
            using var stream = File.OpenRead(input);
            var source = Discover(path, file, settings, stream);
            // Probe existing raw payloads alongside their source. Importers and revision
            // checks still run in order. A missing file may be recreated by an earlier asset.
            source.PriorBlobPresent = previous != null && previous.TryGet(settings.Id, out var old) &&
                old.Storage == AssetStorage.Legacy && old.Kind == source.Kind && old.Kind != AssetKind.Shader &&
                old.Blob == source.Hash && _store.Exists(old);
            return new(source, !exists, null);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
        {
            return new(null, false, ExceptionDispatchInfo.Capture(error));
        }
    }

    private static Dictionary<AssetKind, IAssetImporter> Defaults(IAssetImporter[] overrides)
    {
        var result = overrides.ToDictionary(i => i.Kind);
        result.TryAdd(AssetKind.Texture, new TextureImporter());
        result.TryAdd(AssetKind.Model, new GltfImporter());
        return result;
    }

    public ProjectPaths Paths => paths;

    public static AssetKind KindOf(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".wav" => AssetKind.Audio,
        ".anim" => AssetKind.Animation,
        ".shader" or ".shadergraph" => AssetKind.Shader,
        ".glsl" or ".inc" => AssetKind.Include,
        ".texgraph" or ".png" or ".jpg" or ".jpeg" or ".tga" or ".bmp" or ".webp" or ".hdr" => AssetKind.Texture,
        ".gltf" or ".glb" => AssetKind.Model,
        ".fbx" => AssetKind.ModelScene,
        ".material" => AssetKind.Material,
        ".prefab" => AssetKind.Prefab,
        ".toy3d" => AssetKind.Scene,
        _ => AssetKind.Binary,
    };

    public BuildResult Build(CancellationToken token = default)
    {
        using var edit = new ProjectEdit(paths.Root, token);
        return Compile(token);
    }

    private BuildResult Compile(CancellationToken token, ImportRequest? request = null, LibraryVerifier? verifier = null)
    {
        Directory.CreateDirectory(paths.Library);
        var previous = File.Exists(paths.Manifest) ? AssetCatalog.Open(paths) : null;
        string sourceRoot = paths.Sources;
        var sources = new Dictionary<string, Source>(StringComparer.OrdinalIgnoreCase);
        var built = new Dictionary<Guid, AssetRecord>();
        var byId = new Dictionary<Guid, Source>();
        var pending = new HashSet<Guid>();
        var indexes = new List<string>();
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true, IgnoreInaccessible = false, AttributesToSkip = FileAttributes.ReparsePoint,
        };
        var files = Directory.EnumerateFiles(sourceRoot, "*", options)
            .Where(file =>
            {
                token.ThrowIfCancellationRequested();
                return !Ignored(file);
            }).Order(StringComparer.Ordinal).ToArray();
        const int batchSize = 256;
        var batch = new Discovery[Math.Min(batchSize, files.Length)];
        var workers = new ParallelOptions
        {
            MaxDegreeOfParallelism = Math.Min(8, Environment.ProcessorCount),
            CancellationToken = token,
        };
        for (int offset = 0; offset < files.Length; offset += batchSize)
        {
            int count = Math.Min(batch.Length, files.Length - offset);
            void Read(int i)
            {
                var file = files[offset + i];
                batch[i] = file.EndsWith(IndexSuffix, StringComparison.OrdinalIgnoreCase)
                    ? default : ReadSource(file, verifier == null ? previous : null);
            }
            if (count >= 16 && workers.MaxDegreeOfParallelism > 1) Parallel.For(0, count, workers, Read);
            else
            {
                for (int i = 0; i < count; i++)
                {
                    token.ThrowIfCancellationRequested();
                    Read(i);
                }
            }

            for (int i = 0; i < count; i++)
            {
                token.ThrowIfCancellationRequested();
                var (source, createMeta, failure) = batch[i];
                failure?.Throw();
                if (source == null) { indexes.Add(files[offset + i]); continue; }
                var id = source.Settings.Id;
                if (id == Guid.Empty || !byId.TryAdd(id, source) || !sources.TryAdd(source.Path, source))
                    throw new InvalidDataException($"Duplicate path or asset id at '{source.Path}'.");
                if (createMeta)
                {
                    string meta = ProjectPaths.Resolve(paths.Sources, source.Path + ".meta");
                    ProjectPaths.WriteAtomic(meta, JsonSerializer.SerializeToUtf8Bytes(source.Settings, ProjectPaths.Json), overwrite: false);
                }
            }
        }

        var receipts = CollectImports(sources, indexes, built, request, token, verifier);
        int changed = built.Values.Count(r => previous == null || !previous.TryGet(r.Id, out var prior) ||
            prior.Revision != r.Revision || verifier?.WasDamaged(r.Id) == true);
        foreach (var source in sources.Values)
            if (built.TryGetValue(source.Settings.Id, out var imported) &&
                !imported.Path.Equals(source.Path, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Imported and source IDs conflict.");
        var textures = built.Values.Where(a => a.Kind == AssetKind.Texture)
            .ToDictionary(a => a.Path, StringComparer.OrdinalIgnoreCase);
        foreach (var source in sources.Values) BuildOne(source);
        var manifest = new AssetManifest(1, built.Values.OrderBy(r => r.Path, StringComparer.Ordinal).ToArray());
        token.ThrowIfCancellationRequested();
        // Reuse the validated catalog only when the complete ordered records match.
        // A move or deletion can change the index even if no asset needs cooking.
        bool reuse = previous != null && previous.Matches(manifest) && File.Exists(paths.Manifest);
        var catalog = reuse ? previous! : new AssetCatalog(manifest);
        if (verifier != null)
            foreach (var item in catalog.Entries)
                if (!verifier.Valid(item))
                    throw new InvalidDataException($"Cannot restore '{item.Path}'. Restore the original source and reimport it.");
        byte[]? index = reuse ? null : JsonSerializer.SerializeToUtf8Bytes(manifest, ProjectPaths.Json);
        if (index?.Length > 16 * 1024 * 1024) throw new InvalidDataException("Asset index exceeds 16 MB.");
        token.ThrowIfCancellationRequested();
        foreach (var receipt in receipts)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(receipt.Path)!);
            ProjectPaths.WriteAtomic(receipt.Path, receipt.Contents);
        }
        if (index != null) ProjectPaths.WriteAtomic(paths.Manifest, index);
        return new(catalog, changed, built.Count - changed);

        string Relative(string file) => ProjectPaths.Normalize(Path.GetRelativePath(sourceRoot, file));
        Source Lookup(string file) => sources.TryGetValue(Relative(file), out var value)
            ? value : throw new InvalidDataException($"Dependency outside project or missing: {Path.GetFileName(file)}.");

        AssetRecord ResolveDependency(string file) =>
            textures.TryGetValue(Relative(file), out var image) ? image : BuildOne(Lookup(file));

        AssetRecord BuildOne(Source source)
        {
            token.ThrowIfCancellationRequested();
            var id = source.Settings.Id;
            if (built.TryGetValue(id, out var done)) return done;
            if (pending.Count >= 128 || !pending.Add(id)) throw new InvalidDataException("Circular or too deep asset dependency.");
            var importer = _importers.GetValueOrDefault(source.Kind);
            bool graph = ShaderGraph.IsSource(source.File);
            var inputs = source.Kind == AssetKind.Shader && !graph ? ShaderCompiler.Dependencies(source.File)
                : importer?.Dependencies(source.File) ?? [];
            IEnumerable<AssetRecord> linked = inputs.Select(ResolveDependency);
            if (source.Kind is AssetKind.Scene or AssetKind.Prefab or AssetKind.Material)
                linked = linked.Concat(SceneReferences(source.File).Select(reference =>
                    built.TryGetValue(reference.Id, out var done) && done.Kind == reference.Kind ? done :
                    byId.TryGetValue(reference.Id, out var asset) && asset.Kind == reference.Kind ? BuildOne(asset) :
                        throw new InvalidDataException($"Missing {reference.Kind} {reference.Id} in '{source.Path}'.")));
            var dependencies = linked.DistinctBy(d => d.Id).OrderBy(d => d.Id).ToArray();
            var revision = Digest(JsonSerializer.SerializeToUtf8Bytes(new
            {
                Importer = graph ? ShaderGraph.Revision.Value : source.Kind == AssetKind.Audio && source.Settings.Codec != AudioCodec.Pcm
                    ? $"{importer?.Version}/audio-3-{source.Settings.Codec}"
                    : source.Kind == AssetKind.Animation ? $"{importer?.Version}/animation-2"
                    : importer?.Version ?? (source.Kind == AssetKind.Audio ? "audio-2" : "1"),
                source.Kind, source.Hash, source.Settings.Srgb, source.Settings.GenerateMips,
                source.Settings.Usage, source.Settings.Format,
                Inputs = dependencies.Select(d => new { d.Id, d.Revision }),
            }));
            AssetRecord record;
            if (previous != null && previous.TryGet(id, out var prior) && prior.Revision == revision &&
                (verifier?.Valid(prior) ?? (source.PriorBlobPresent || Exists(prior))))
            {
                record = prior.Path == source.Path ? prior : prior with { Path = source.Path };
            }
            else
            {
                string blob;
                int length;
                if (source.Kind == AssetKind.Shader)
                {
                    blob = revision;
                    length = CompileShader(source.File, blob, verifier != null);
                }
                else if (source.Kind == AssetKind.Audio)
                {
                    var bytes = importer?.Import(source.File, source.Settings, file => Lookup(file).Settings.Id)
                        ?? ProjectPaths.ReadBytes(source.File);
                    var clip = AudioClip.Decode(bytes);
                    (blob, length) = ArtifactWriter.Save(paths.Library, stream => AudioStream.Save(stream, clip, source.Settings.Codec));
                }
                else if (importer is GltfImporter gltf)
                {
                    var mesh = gltf.Load(source.File, source.Settings, file => ResolveDependency(file).Id);
                    (blob, length) = ArtifactWriter.Save(paths.Library, mesh.Save);
                }
                else if (source.Kind == AssetKind.Animation)
                {
                    var bytes = importer?.Import(source.File, source.Settings, file => Lookup(file).Settings.Id)
                        ?? ProjectPaths.ReadBytes(source.File);
                    if (bytes.Length > ProjectPaths.MaxFile) throw new InvalidDataException("Compiled animation too large.");
                    if (importer == null && Digest(bytes) != source.Hash)
                        throw new IOException($"Source changed during import: {source.Path}.");
                    var clip = ModelAnimation.Parse(bytes);
                    (blob, length) = ArtifactWriter.Save(paths.Library, clip.Save);
                }
                else if (importer == null)
                {
                    blob = source.Hash;
                    length = source.Length;
                    string output = ProjectPaths.Resolve(paths.Library, blob + ".br");
                    ArtifactWriter.CompressSource(source.File, output, blob, length, token, replace: verifier != null);
                }
                else
                {
                    byte[] bytes = importer.Import(source.File, source.Settings, file => Lookup(file).Settings.Id);
                    if (bytes.Length > ProjectPaths.MaxFile) throw new InvalidDataException("Compiled asset too large.");
                    length = bytes.Length;
                    blob = Digest(bytes);
                    string output = ProjectPaths.Resolve(paths.Library, blob + ".br");
                    if (verifier != null || !File.Exists(output))
                    {
                        ProjectPaths.WriteAtomic(output, destination =>
                        {
                            using var encoder = new BrotliStream(destination, CompressionLevel.Fastest, leaveOpen: true);
                            encoder.Write(bytes);
                        });
                    }
                }
                changed++;
                record = new(id, source.Path, source.Kind, revision, blob, length, dependencies.Select(d => d.Id).ToArray(),
                    importer is GltfImporter || source.Kind is AssetKind.Audio or AssetKind.Animation ? AssetStorage.Library : AssetStorage.Legacy);
            }
            pending.Remove(id);
            built.Add(id, record);
            return record;
        }
    }

    // Read stable references without instantiating user-defined script types in the import process.
    private static IEnumerable<(Guid Id, AssetKind Kind)> SceneReferences(string path)
    {
        using var json = JsonDocument.Parse(ProjectPaths.ReadBytes(path, 16 * 1024 * 1024),
            new JsonDocumentOptions { AllowDuplicateProperties = false, MaxDepth = 32 });
        foreach (var item in json.RootElement.GetProperty("objects").EnumerateArray())
        {
            var data = item.GetProperty("data");
            switch (item.GetProperty("type").GetString())
            {
                case "StreamingCell":
                    if (Read("Prefab", out var prefab)) yield return (prefab, AssetKind.Prefab);
                    break;
                case "AudioSource":
                    if (Read("Sound", out var sound)) yield return (sound, AssetKind.Audio);
                    break;
                case "TimelineTrack":
                    if (data.TryGetProperty("MediaAssets", out var files))
                    {
                        if (files.GetArrayLength() > Toy3D.Scenes.TimelineTrack.MaxClips ||
                            !data.TryGetProperty("MediaKinds", out var types) || files.GetArrayLength() != types.GetArrayLength())
                            throw new InvalidDataException("Invalid timeline clip arrays.");
                        for (int i = 0; i < files.GetArrayLength(); i++)
                            yield return (files[i].GetGuid(), types[i].GetString() switch
                            {
                                "Animation" => AssetKind.Animation, "Audio" => AssetKind.Audio,
                                _ => throw new InvalidDataException("Expected animation or audio in timeline."),
                            });
                    }
                    break;
                case "AnimationPlayer":
                    if (Read("Model", out var model)) yield return (model, AssetKind.ModelScene);
                    if (Read("Clip", out var clip)) yield return (clip, AssetKind.Animation);
                    if (Read("MovingClip", out var moving)) yield return (moving, AssetKind.Animation);
                    if (data.TryGetProperty("BlendClips", out var clips))
                    {
                        if (clips.GetArrayLength() > Toy3D.Scenes.AnimationPlayer.MaxBlendClips)
                            throw new InvalidDataException("Too many animation blend clips.");
                        foreach (var entry in clips.EnumerateArray()) yield return (entry.GetGuid(), AssetKind.Animation);
                    }
                    break;
                case "Material":
                    if (Read("Texture", out var texture)) yield return (texture, AssetKind.Texture);
                    if (Read("NormalMap", out var normal)) yield return (normal, AssetKind.Texture);
                    if (Read("HeightMap", out var height)) yield return (height, AssetKind.Texture);
                    if (Read("OpacityMap", out var opacity)) yield return (opacity, AssetKind.Texture);
                    if (Read("Shader", out var shader)) yield return (shader, AssetKind.Shader);
                    break;
                case "MeshRenderer":
                    if (Read("TextureOverride", out var value)) yield return (value, AssetKind.Texture);
                    break;
                case "Collider":
                case "MeshFilter":
                    if (Read("Mesh", out var mesh)) yield return (mesh, AssetKind.Model);
                    break;
            }

            bool Read(string name, out Guid id)
            {
                id = Guid.Empty;
                return data.TryGetProperty(name, out var field) && field.ValueKind != JsonValueKind.Null &&
                    (id = field.GetGuid()) != Guid.Empty;
            }
        }
    }

    private static string Digest(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
    private static readonly string[] Suffixes = [".vert.spv", ".frag.spv", ".variants"];

    private bool Exists(AssetRecord asset) => asset.Kind == AssetKind.Shader
        ? Suffixes.All(s => File.Exists(ProjectPaths.Resolve(paths.Library, asset.Blob + "/program" + s)))
        : _store.Exists(asset);

    private int CompileShader(string file, string revision, bool replace)
    {
        var destination = ProjectPaths.Resolve(paths.Library, revision);
        Directory.CreateDirectory(destination);
        // Resolve every target even when a missing first file requires compilation.
        var files = Suffixes.Select(s => ProjectPaths.Resolve(destination, "program" + s)).ToArray();
        if (replace || !files.All(File.Exists))
        {
            string? generated = null;
            if (ShaderGraph.IsSource(file))
            {
                var graph = ShaderGraph.Read(ProjectPaths.ReadBytes(file, 128 * 1024));
                generated = ProjectPaths.Resolve(destination, ".graph-" + Guid.NewGuid().ToString("N") + ".shader");
                ProjectPaths.WriteAtomic(generated, Encoding.UTF8.GetBytes(graph.Source()), overwrite: false);
            }
            try
            {
                new ShaderCompiler().CompileVariantsTo(generated ?? file, Path.Combine(destination, "program"));
            }
            finally { if (generated != null) File.Delete(generated); }
        }
        return checked((int)files.Sum(path => new FileInfo(path).Length));
    }
}
