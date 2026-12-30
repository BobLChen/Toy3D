using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Toy3D.Assets;
using Toy3D.Assets.Build;
using Toy3D.Scenes;
using static Toy3D.Editor.Theme.Palette;
using static Toy3D.Editor.Views.EditorUI;
using static Toy3D.Editor.Studio.StudioUI;

namespace Toy3D.Editor.Studio;

internal sealed partial class StudioInspector
{
    private void Settings(StackPanel body)
    {
        var scene = Group(body, "Scene settings", "Scene");
        Describe(scene, [Studio.World.Settings]);
        var device = Group(body, "Rendering", "Gpu");
        var existing = Studio.World.Nodes.FirstOrDefault(n => n.ActiveInHierarchy && n.Get<Coast>() is { Enabled: true })
            ?? Studio.World.Nodes.FirstOrDefault(n => n.Get<Coast>() != null);
        var render = ActionButton(existing == null ? "Add real-time rendering" : "Open rendering controls", () =>
        {
            if (existing != null) { Studio.Select(existing.Id); return; }
            Guid? id = null;
            Studio.Edit(world =>
            {
                var node = world.Create("Rendering");
                world.Add<Coast>(node);
                if (!world.Nodes.Any(n => n.Get<CoastLighting>() != null)) world.Add<CoastLighting>(node);
                if (!world.Nodes.Any(n => n.Get<CoastFilm>() != null)) world.Add<CoastFilm>(node);
                if (!world.Nodes.Any(n => n.Get<SunAndSky>() != null)) world.Add<SunAndSky>(node);
                id = node.Id;
            });
            if (id != null) Studio.Select(id);
        }, "Renderer");
        render.Tag = "Scene rendering";
        render.HorizontalAlignment = HorizontalAlignment.Stretch;
        device.Children.Add(render);
        if (Studio.World.Settings.PathTracing)
            device.Children.Add(Note("Real-time rendering takes priority. Disable Coast to return to path tracing."));
        device.Children.Add(Field("Allocator", Choice(Scene.AllocatorNames, Scene.AllocatorIndex, i => Scene.AllocatorIndex = i)));
        device.Children.Add(Note("GPU memory includes the geometry, upload and instance pools, textures and depth targets."));
        if (Studio.Project is not { } project) return;
        var group = Group(body, "Project settings", "Project");
        var options = project.Settings;
        var names = Studio.Assets.Catalog.Entries.Where(a => a.Kind == AssetKind.Scene).Select(a => a.Path).ToArray();
        group.Children.Add(Field("Name", Input(options.Name, value => Save(value, options.StartupScene, options.CacheMB))));
        group.Children.Add(Field("Startup", Choice(["None", .. names], Array.IndexOf(names, options.StartupScene) + 1,
            i => Save(options.Name, i == 0 ? null : names[i - 1], options.CacheMB))));
        group.Children.Add(Field("Cache MB", Input(options.CacheMB.ToString(), value =>
            Studio.Guard(() => Save(options.Name, options.StartupScene, int.Parse(value))))));
        group.Children.Add(Note(project.Root));
        if (Studio.World.Settings.GameMenu) SaveVersions(body);
        Bindings(body, project);

        void Save(string name, string? path, int size) => Studio.Guard(() => Studio.Configure(name, path, size));
    }

    private void SaveVersions(StackPanel body)
    {
        var settings = Studio.World.Settings;
        var group = Group(body, "Save compatibility", "Project");
        group.Children.Add(Note("Allow earlier scene revisions. Add Save Transfer to each object whose state should carry over."));
        foreach (var version in settings.CompatibleSaves)
        {
            var remove = IconButton("Minus", "Remove revision", () => Studio.Edit(world =>
                world.Settings.CompatibleSaves = settings.CompatibleSaves.Where(v => v != version).ToArray()));
            var line = new DockPanel();
            DockPanel.SetDock(remove, Avalonia.Controls.Dock.Right);
            line.Children.Add(remove);
            line.Children.Add(new SelectableTextBlock
            {
                Text = version, FontFamily = CodeFont, TextWrapping = TextWrapping.Wrap, Foreground = Secondary, FontSize = 10,
            });
            group.Children.Add(line);
        }
        var revision = Input("", _ => { }, "Previous scene revision");
        revision.Tag = "Previous scene revision";
        group.Children.Add(revision);
        var allow = ActionButton("Allow revision", () => Studio.Edit(world =>
            world.Settings.CompatibleSaves = [.. settings.CompatibleSaves, (revision.Text ?? "").Trim().ToUpperInvariant()]), "Plus");
        allow.Tag = "Allow revision";
        group.Children.Add(allow);
    }

    private void Asset(StackPanel body, AssetRecord asset)
    {
        var group = Group(body, asset.Kind.ToString(), "Project",
            IconButton("Close", "Back to selection", () => Studio.Inspect(null)));
        bool child = Studio.IsChild(asset);
        if (child) group.Children.Add(Note(asset.Path));
        else
        {
            var path = Input(asset.Path, value => Studio.Guard(() => Studio.Move(asset, value)));
            ToolTip.SetTip(path, "Rename or move relative to Assets, then press Enter");
            group.Children.Add(Field("Path", path));
        }
        var identity = new SelectableTextBlock
        {
            Text = asset.Id.ToString(), FontFamily = CodeFont, TextWrapping = TextWrapping.Wrap,
            Foreground = Secondary, FontSize = 10,
        };
        group.Children.Add(identity);
        group.Children.Add(Note($"{asset.Length / 1024.0:F2} KB compiled  ·  {asset.Revision[..10]}"));
        if (asset.Kind == AssetKind.Scene)
        {
            group.Children.Add(Note("Scene revision"));
            group.Children.Add(new SelectableTextBlock
            {
                Text = asset.Revision, FontFamily = CodeFont, TextWrapping = TextWrapping.Wrap, Foreground = Secondary, FontSize = 10,
            });
            group.Children.Add(ActionButton("Open scene", () => Window(this).OpenStudioScene(Studio.Source(asset.Path)), "Scene"));
            group.Children.Add(ActionButton("Set as startup", () => Studio.Guard(() =>
            {
                var settings = Studio.Project!.Settings;
                Studio.Configure(settings.Name, asset.Path, settings.CacheMB);
            }), "Ready"));
        }
        if (asset.Kind is AssetKind.Texture or AssetKind.Shader or AssetKind.Material or AssetKind.Prefab or
            AssetKind.Model or AssetKind.ModelScene or AssetKind.ModelMaterial or AssetKind.Animation or AssetKind.Audio)
        {
            var use = ActionButton(asset.Kind is AssetKind.Model or AssetKind.ModelScene or AssetKind.Prefab ? "Add to scene" : "Apply to selection",
                () => Studio.Use(asset), "Plus", true);
            use.HorizontalAlignment = HorizontalAlignment.Stretch;
            group.Children.Add(use);
            if (asset.Kind == AssetKind.Prefab)
            {
                var edit = ActionButton("Edit prefab", () => Window(this).OpenStudioScene(Studio.Source(asset.Path)), "Scene");
                edit.HorizontalAlignment = HorizontalAlignment.Stretch;
                group.Children.Add(edit);
                var stream = ActionButton("Add as streaming cell", () => Studio.AddCell(asset), "Plus");
                stream.HorizontalAlignment = HorizontalAlignment.Stretch;
                group.Children.Add(stream);
            }
        }

        if (asset.Kind == AssetKind.Audio)
        {
            if (asset.Storage == AssetStorage.Legacy)
            {
                using var sound = Studio.Assets.AcquireAudio(asset.Id);
                group.Children.Add(Note($"{sound.Value.Duration:F2} s  ·  {sound.Value.Channels} ch  ·  {sound.Value.SampleRate} Hz"));
            }
            else
            {
                using var stream = Studio.Assets.StreamAudio(asset.Id);
                group.Children.Add(Note($"{(double)stream.Frames / stream.SampleRate:F2} s  ·  {stream.Channels} ch  ·  {stream.SampleRate} Hz"));
                if (stream.Channels > 2)
                {
                    var layout = stream.ChannelMask switch { 0x60F => "5.1 side", 0x3F => "5.1 rear", AudioClip.Surround714Mask => "7.1.4", _ => "7.1" };
                    group.Children.Add(Note($"{layout}    ·    Disable Spatial on the source to preserve speaker positions."));
                }
                if (!child && File.Exists(Studio.Source(asset.Path + ".meta")))
                    group.Children.Add(Field("Codec", Choice(["PCM", "Opus"], (int)stream.Codec,
                        index => Studio.Guard(() => Studio.SetAudioCodec(asset, (AudioCodec)index)))));
            }
        }
        if (asset.Kind == AssetKind.Animation)
        {
            using var clip = Studio.Assets.AcquireAnimation(asset.Id);
            group.Children.Add(Note($"{clip.Value.Duration:F2} s  ·  {clip.Value.Tracks.Length} tracks  ·  {clip.Value.Events.Length} events"));
            if (Studio.Project != null && !Studio.Document.Playing) Retarget(body, asset);
        }
        if (asset.Kind is AssetKind.Texture or AssetKind.Model)
        {
            bool linked = !child && File.Exists(Studio.Source(asset.Path)) && File.Exists(Studio.Source(asset.Path + ".meta"));
            if (linked && TextureGraph.IsSource(asset.Path))
                group.Children.Add(ActionButton("Edit material map", () => TextureGraphWindow.Open(this, Studio, asset.Path), "Tiles"));
            var import = Group(body, linked ? "Import settings" : "Imported data", "Tiles");
            if (linked)
            {
                var settings = ProjectPaths.ReadJson<ImportSettings>(Studio.Source(asset.Path + ".meta"));
                import.Children.Add(Flag("sRGB color", settings.Srgb, value =>
                    Studio.Guard(() => Studio.SetImport(asset, value, settings.GenerateMips))));
                import.Children.Add(Flag("Generate mipmaps", settings.GenerateMips, value =>
                    Studio.Guard(() => Studio.SetImport(asset, settings.Srgb, value))));
            }
            if (asset.Kind == AssetKind.Model)
            {
                using var model = Studio.Assets.AcquireMesh(asset.Id);
                import.Children.Add(Note($"{model.Value.Parts.Length} parts  ·  {model.Value.Vertices.Length:N0} vertices  ·  " +
                    $"{model.Value.Indices.Length / 3:N0} triangles"));
            }
            else
            {
                var info = Studio.Assets.DescribeTexture(asset.Id);
                import.Children.Add(Note($"{info.Width} × {info.Height}  ·  {info.Levels} levels  ·  {info.Format}  ·  {info.Usage}"));
            }
        }
        if (asset.Kind == AssetKind.ModelScene)
        {
            var data = Studio.Assets.ReadFields(asset.Id, asset.Kind, f => ModelSceneData.Load(f, includeConnections: false));
            group.Children.Add(Note($"FBX {data.SourceVersion}  ·  {data.Nodes.Length} nodes  ·  {data.FramesPerSecond:G4} fps"));
        }
        if (asset.Kind == AssetKind.Shader)
        {
            using var shader = Studio.Assets.Shader(asset.Id);
            var data = shader.Value.Interface;
            group.Children.Add(Note($"{data.Definition.Name}  ·  {data.Definition.VariantCount} variants"));
            if (ShaderGraph.IsSource(asset.Path))
                group.Children.Add(ActionButton("Edit shader graph", () => ShaderGraphWindow.Open(this, Studio, asset.Path), "Code"));
            foreach (var set in data.Definition.KeywordSets)
                group.Children.Add(Note($"{set.Kind}   {string.Join("  ", set.Keywords)}"));
        }

        var catalog = Studio.Assets.Catalog;
        Links("Dependencies", asset.Dependencies.Select(id => catalog[id]));
        Links("Used by", catalog.Dependents(asset.Id));
        if (child) return;
        var trash = ActionButton("Move to project trash", () => Studio.Guard(() => Studio.MoveToTrash(asset)), "Clear");
        trash.Margin = new Thickness(12);
        body.Children.Add(trash);

        void Links(string title, IEnumerable<AssetRecord> links)
        {
            var section = Group(body, title, "Hierarchy");
            foreach (var link in links)
                section.Children.Add(ActionButton(link.Path, () => Studio.Inspect(link), "Right"));
            if (section.Children.Count == 0) section.Children.Add(Note("None"));
        }
    }
}
