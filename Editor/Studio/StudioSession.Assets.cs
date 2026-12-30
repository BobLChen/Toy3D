using System.Text.Json;
using Toy3D.Assets;
using Toy3D.Assets.Build;
using Toy3D.Editor.ViewModels;
using Toy3D.Scenes;

namespace Toy3D.Editor.Studio;

internal sealed partial class StudioSession
{
    private ProjectPaths Paths => Project ?? throw new InvalidOperationException("Open a project first.");
    public string Source(string relative) => ProjectPaths.Resolve(Paths.Sources, relative);

    private string Relative(string fullPath)
    {
        string path = ProjectPaths.Normalize(Path.GetRelativePath(Paths.Sources, fullPath));
        _ = Source(path);
        return path;
    }

    private void Reload(BuildResult result)
    {
        Assets.Reload();
        if (result.Built > 0) _host.Log($"Assets  ·  {result.Built} built  ·  {result.Reused} reused", LogLevel.Ready);
        Refresh();
    }

    public Task<string> BuildWindowsAsync(string destination) =>
        (_builder ?? throw new InvalidOperationException("Open a project first.")).PublishWindowsAsync(destination);

    public async Task RebuildAsync()
    {
        if (_builder is { } builder) Reload(await Task.Run(() => builder.Build()));
    }

    public void Rebuild()
    {
        if (_builder != null) Reload(_builder.Build());
    }

    public SceneMerge? Save(string file, SceneMerge? review = null, IReadOnlyList<MergeChoice>? choices = null)
    {
        if (Document.Playing || Document.Editing) throw new InvalidOperationException("Finish editing or playback before saving.");
        bool prefab = SceneMerge.Prefab(file);
        string? relative = Project == null ? null : Relative(file);
        if (FileName != null && string.Equals(Path.GetFullPath(file), Path.GetFullPath(FileName),
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
        {
            review ??= SceneMerge.Review(file, _saved, World);
            if (review.Conflicts.Count != 0 && choices == null) return review;
            var merged = review.Commit(file, World, choices);
            if (review.ExternalChanges)
            {
                Document.Integrate(merged, review.Incoming);
                _asset = null;
                _host.Log($"Merged changes from {Path.GetFileName(file)}. Undo keeps the disk revision.", LogLevel.Ready);
            }
        }
        else
        {
            if (Sharing) throw new InvalidOperationException("Leave the live session before saving as a different asset.");
            if (review != null) throw new InvalidOperationException("The document changed during review.");
            if (prefab) SceneMerge.CheckRoot(World);
            World.Save(file);
        }
        FileName = file;
        _saved = World.Serialize();
        LiveEdit(_saved);
        Dirty = false;
        Refresh();
        Rebuild();
        if (!prefab && Project != null && Project.Settings.StartupScene == null)
            Project.Configure(Project.Settings with { StartupScene = relative });
        _host.Log($"Saved {Name}", LogLevel.Ready);
        return null;
    }

    public void SavePreset(string file, bool prefab)
    {
        if (Document.Playing) throw new InvalidOperationException("Stop playback first.");
        string suffix = prefab ? ".prefab" : ".material";
        if (!file.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"Expected a {suffix} file.");
        if (Project != null) _ = Relative(file);
        var selected = Document.Selected.Single();
        if (prefab) World.SavePrefab(selected, file);
        else World.SaveMaterial(selected.Get<MeshRenderer>()?.Material ??
            throw new InvalidOperationException("Select a mesh with a material."), file);
        Rebuild();
    }

    public void Configure(string name, string? startup, int cacheMB)
    {
        if (startup != null && Assets.Catalog[startup].Kind != AssetKind.Scene) throw new InvalidDataException("Expected a scene.");
        Paths.Configure(Paths.Settings with { Name = name, StartupScene = startup, CacheMB = cacheMB });
        Refresh();
        _host.Log("Project settings saved. Cache budget applies on the next open.", LogLevel.Ready);
    }

    public void SetAudioCodec(AssetRecord asset, AudioCodec codec)
    {
        string path = Source(asset.Path + ".meta");
        var settings = ProjectPaths.ReadJson<ImportSettings>(path);
        ProjectPaths.WriteAtomic(path, JsonSerializer.SerializeToUtf8Bytes(settings with { Codec = codec }, ProjectPaths.Json));
        Rebuild();
    }

    public void SetImport(AssetRecord asset, bool srgb, bool mips)
    {
        string path = Source(asset.Path + ".meta");
        var settings = ProjectPaths.ReadJson<ImportSettings>(path);
        ProjectPaths.WriteAtomic(path, JsonSerializer.SerializeToUtf8Bytes(settings with { Srgb = srgb, GenerateMips = mips },
            ProjectPaths.Json));
        Rebuild();
    }

    public void ValidateShader(Material material)
    {
        using var variant = material.Shader == Guid.Empty ? Assets.BuiltInShader("mesh", material.Keywords) :
            Assets.Shader(material.Shader, material.Keywords);
        SceneRenderer.ValidateShader(variant.Value.Interface);
    }

    public void AddCell(AssetRecord asset) => Edit(world =>
    {
        if (asset.Kind != AssetKind.Prefab) throw new InvalidDataException("Select a prefab.");
        var marker = world.Create(Path.GetFileNameWithoutExtension(asset.Path) + " · Cell");
        world.Add<StreamingCell>(marker).Prefab = asset.Id;
        Document.Select([marker.Id]);
    });

    public void Use(AssetRecord asset)
    {
        Edit(world =>
        {
            switch (asset.Kind)
            {
                case AssetKind.Audio:
                case AssetKind.Animation:
                    if (!Document.Selected.Any()) throw new InvalidOperationException("Select a target first.");
                    foreach (var owner in Document.Selected)
                    {
                        if (asset.Kind == AssetKind.Audio)
                            (owner.Get<AudioSource>() ?? world.Add<AudioSource>(owner)).Sound = asset.Id;
                        else (owner.Get<AnimationPlayer>() ?? world.Add<AnimationPlayer>(owner)).Clip = asset.Id;
                    }
                    break;
                case AssetKind.ModelScene:
                    var root = world.InstantiateModel(Assets, asset.Id);
                    Document.Select([root.Id]);
                    break;
                case AssetKind.Model:
                    var node = world.CreateMesh(Primitive.Imported);
                    node.Name = Path.GetFileNameWithoutExtension(asset.Path);
                    node.Get<MeshFilter>()!.Mesh = asset.Id;
                    Document.Select([node.Id]);
                    break;
                case AssetKind.Prefab:
                    var copy = world.Instantiate(Source(asset.Path));
                    Document.Select([copy.Id]);
                    break;
                case AssetKind.ModelMaterial:
                case AssetKind.Material:
                case AssetKind.Texture:
                case AssetKind.Shader:
                    var targets = Document.Selected.Select(n => n.Get<MeshRenderer>()).OfType<MeshRenderer>().ToArray();
                    if (targets.Length == 0) throw new InvalidOperationException("Select a mesh first.");
                    var preset = asset.Kind switch
                    {
                        AssetKind.Material => world.LoadMaterial(Source(asset.Path)),
                        AssetKind.ModelMaterial => world.LoadModelMaterial(Assets, asset.Id),
                        _ => null,
                    };
                    foreach (var target in targets)
                    {
                        target.Material ??= preset ?? world.CreateMaterial("Material");
                        if (preset != null) target.Material = preset;
                        if (asset.Kind == AssetKind.Texture)
                        {
                            switch (Assets.DescribeTexture(asset.Id).Usage)
                            {
                                case TextureUsage.Normal: target.Material.NormalMap = asset.Id; break;
                                case TextureUsage.Height: target.Material.HeightMap = asset.Id; break;
                                case TextureUsage.Opacity: target.Material.OpacityMap = asset.Id; break;
                                default: target.Material.Texture = asset.Id; break;
                            }
                        }
                        if (asset.Kind == AssetKind.Shader)
                        {
                            target.Material.Shader = asset.Id;
                            target.Material.Keywords = [];
                            ValidateShader(target.Material);
                        }
                    }
                    break;
                default: throw new InvalidOperationException("Choose a model, prefab, texture, material or shader.");
            }
        });
    }

    public void Import(string file)
    {
        string full = Path.GetFullPath(file);
        bool graph = TextureGraph.IsSource(full);
        if (ShaderGraph.IsSource(full)) ShaderGraph.Read(ProjectPaths.ReadBytes(full, 128 * 1024));
        if (!graph && ProjectBuilder.KindOf(full) is (AssetKind.ModelScene or AssetKind.Texture))
        {
            var imported = _builder!.Import(full);
            Assets.Reload();
            Inspect(Assets.Catalog[imported.Id]);
            _host.Log($"Imported {imported.Path}  ·  {imported.Dependencies.Length} dependencies", LogLevel.Ready);
            return;
        }
        var sources = Paths.Sources;
        var relative = Path.GetRelativePath(sources, full);
        if (!Path.IsPathRooted(relative) && !relative.StartsWith("..", StringComparison.Ordinal))
        {
            Rebuild();
            Inspect(Assets.Catalog[Relative(full)]);
            return;
        }

        string folder = Path.GetDirectoryName(full)!;
        string name = Path.GetFileName(full);
        if (name.EndsWith(".meta", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Choose a source asset.");
        var files = new List<string> { name };
        if (graph)
            foreach (string image in TextureGraph.Load(full).Inputs(full))
                files.Add(ProjectPaths.Normalize(Path.GetRelativePath(folder, image)));
        if (ProjectBuilder.KindOf(full) == AssetKind.Model)
            foreach (var dependency in new GltfImporter().Dependencies(full))
                files.Add(ProjectPaths.Normalize(Path.GetRelativePath(folder, dependency)));
        string prefix = files.Count == 1 ? "Imported/" : "Imported/" + Path.GetFileNameWithoutExtension(name) + "/";
        var transfers = files.Distinct(StringComparer.OrdinalIgnoreCase).Select(path =>
            (File: ProjectPaths.Resolve(folder, path), Destination: Source(prefix + path))).ToArray();
        foreach (var pair in transfers)
            if (!File.Exists(pair.File) || new FileInfo(pair.File).Length > ProjectPaths.MaxFile ||
                File.Exists(pair.Destination) || File.Exists(pair.Destination + ".meta") || File.Exists(pair.Destination + ".toyimport"))
                throw new IOException($"Missing, oversized or duplicate file: {Path.GetFileName(pair.File)}.");
        foreach (var pair in transfers.Where(t => !graph && ProjectBuilder.KindOf(t.File) == AssetKind.Texture))
            _builder!.Import(pair.File, Relative(pair.Destination));
        foreach (var pair in transfers.Where(t => graph || ProjectBuilder.KindOf(t.File) != AssetKind.Texture))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(pair.Destination)!);
            File.Copy(pair.File, pair.Destination, overwrite: false);
        }
        Rebuild();
        Inspect(Assets.Catalog[prefix + name]);
    }

    public bool IsChild(AssetRecord record) =>
        record.Storage == AssetStorage.Imported && !File.Exists(Source(record.Path + ".toyimport"));

    public void Move(AssetRecord record, string destination)
    {
        var next = ProjectPaths.Normalize(destination);
        if (IsChild(record)) throw new InvalidOperationException("Move the parent import instead.");
        if (Assets.Catalog.Dependents(record.Id).Any(r => r.Kind is AssetKind.Model or AssetKind.Shader) ||
            record.Dependencies.Length != 0 && record.Kind is AssetKind.Model or AssetKind.Shader)
            throw new InvalidOperationException("A relative glTF or include link depends on this path.");
        _builder!.Move(record.Path, next);
        if (FileName != null && Relative(FileName) == record.Path) FileName = Source(next);
        if (Paths.Settings.StartupScene == record.Path) Paths.Configure(Paths.Settings with { StartupScene = next });
        Rebuild();
    }

    public void MoveToTrash(AssetRecord record)
    {
        if (IsChild(record)) throw new InvalidOperationException("Remove the parent import instead.");
        if (record.Kind == AssetKind.ModelScene)
        {
            var group = record.Dependencies.Append(record.Id).ToHashSet();
            if (record.Dependencies.Any(id => Assets.Catalog.Dependents(id).Any(a => !group.Contains(a.Id))))
                throw new InvalidOperationException("Remove references to the model's parts first.");
        }
        if (Dirty || Paths.Settings.StartupScene == record.Path || FileName != null && Relative(FileName) == record.Path ||
            Assets.Catalog.Dependents(record.Id).Any())
            throw new InvalidOperationException("Save pending edits and remove all references before removing this asset.");
        string source = Source(record.Path);
        string trash = ProjectPaths.Resolve(Paths.Root, $"Trash/{record.Id:N}/{record.Path}");
        Directory.CreateDirectory(Path.GetDirectoryName(trash)!);
        var moved = new Stack<string>();
        try
        {
            foreach (var suffix in new[] { "", ".meta", ".toyimport" })
            {
                string file = Source(record.Path + suffix);
                if (!File.Exists(file)) continue;
                File.Move(file, ProjectPaths.Resolve(Paths.Root, $"Trash/{record.Id:N}/{record.Path}{suffix}"));
                moved.Push(suffix);
            }
        }
        catch
        {
            while (moved.TryPop(out string? suffix)) File.Move(trash + suffix, source + suffix);
            throw;
        }
        _asset = null;
        Rebuild();
        _host.Log($"Moved {record.Path} and its metadata to Trash/{record.Id:N}.");
    }
}
