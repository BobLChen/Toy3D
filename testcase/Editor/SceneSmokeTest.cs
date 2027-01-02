using System.Numerics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Toy3D.Assets;
using Toy3D.Editor.Studio;
using Toy3D.Editor.ViewModels;
using Toy3D.Scenes;

namespace Toy3D.Editor;

internal sealed partial class SceneSmokeTest(MainWindow window, Workspace host)
{
    public async Task RunAsync(bool saveCopy)
    {
        var studio = host.Studio ?? throw new InvalidOperationException("Expected the 3D workspace.");
        await Frame(host.Frames);
        await Task.Delay(400);
        Check(window.GetVisualDescendants().OfType<StudioHierarchy>().Any(), "Hierarchy");
        Check(window.GetVisualDescendants().OfType<StudioProject>().Any(), "Project");
        var fileMenu = window.GetVisualDescendants().OfType<Menu>().SelectMany(m => m.Items.OfType<MenuItem>())
            .Single(m => m.Header as string == "_File");
        var commands = fileMenu.Items.OfType<MenuItem>().Select(m => m.Header as string).ToArray();
        Check(commands.Contains("Build Windows player…") && commands.Contains("Build Windows player (ReadyToRun)…"),
            "Standard and precompiled Windows exports");
        if (saveCopy && Environment.GetCommandLineArgs().Contains("--test-cancel-build"))
        {
            var cancel = fileMenu.Items.OfType<MenuItem>().Single(m => m.Header as string == "Cancel Windows build");
            var root = studio.Project!.Root;
            string target = Path.Combine(root, "CanceledBuild");
            Check(!cancel.IsVisible, "Cancel hidden when idle");
            var job = window.PublishWindows(target, true);
            Check(cancel.IsVisible && cancel.IsEnabled && !job.IsCompleted, "ReadyToRun build started");
            bool rejected = false;
            try { await window.PublishWindows(target, false); }
            catch (InvalidOperationException) { rejected = true; }
            Check(rejected, "Concurrent build rejected");
            bool Staged() => Directory.EnumerateDirectories(root, ".toy-build-*")
                .Any(path => File.Exists(Path.Combine(path, "Content", ProjectPaths.SettingsFile)));
            for (int i = 0; !job.IsCompleted && !Staged() && i < 500; i++) await Task.Delay(10);
            Check(Staged(), "Cook completed");
            long rendered = host.Frames;
            studio.Navigate(14, -18, false);
            await Frame(rendered);
            Check(!job.IsCompleted, "Editor responsive during publish");
            cancel.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            await job.WaitAsync(TimeSpan.FromSeconds(30));
            Check(!cancel.IsVisible && !Directory.Exists(target) && !Directory.EnumerateDirectories(root, ".toy-build-*").Any(),
                "Publish canceled without residual files");
            Check(host.Messages.All(m => m.Level != LogLevel.Error), "Cancel is not an error");
            Console.WriteLine("[Publish] Canceled a running build and released its staging directory");
            _ = window.PublishWindows(target, false);
            Check(cancel.IsVisible, "Publish allowed after cancellation");
            window.Close();
            return;
        }
        var inspector = window.GetVisualDescendants().OfType<StudioInspector>().Single();
        Check(inspector.GetVisualDescendants().OfType<TextBox>().Any(), "Inspector");
        if (studio.Project?.Settings.Name == "Scene merge smoke test" &&
            Environment.GetEnvironmentVariable("TOY3D_TEST_LIVE") is { } live)
        {
            await VerifyLive(studio, live, Environment.GetCommandLineArgs().Contains("--live-host"));
            window.Close();
            return;
        }
        if (studio.Project?.Settings.Name == "Scene merge smoke test" &&
            Environment.GetEnvironmentVariable("TOY3D_TEST_OUTPUT") is { } mergeOutput)
        {
            await VerifyMerge(studio, inspector, mergeOutput);
            window.Close();
            return;
        }
        if (studio.Project?.Settings.Name == "Shader graph smoke test" &&
            Environment.GetEnvironmentVariable("TOY3D_TEST_OUTPUT") is { } shaderOutput)
        {
            await VerifyShaderGraph(studio, inspector, shaderOutput);
            window.Close();
            return;
        }
        if (studio.Project?.Settings.Name == "Texture map smoke test" &&
            Environment.GetEnvironmentVariable("TOY3D_TEST_OUTPUT") is { } mapOutput)
        {
            await VerifyTextureGraph(studio, mapOutput);
            window.Close();
            return;
        }
        if (studio.World.Settings.Name == "Rig transfer" && Environment.GetEnvironmentVariable("TOY3D_TEST_OUTPUT") is { } output)
        {
            await VerifyRetarget(studio, inspector, output);
            window.Close();
            return;
        }
        if (studio.World.Settings.Name == "Signal Run")
        {
            await Relay(studio, inspector);
            window.Close();
            return;
        }
        if (studio.World.Settings.Name == "Instance field")
        {
            var editorScene = studio.World.Serialize();
            var prototype = studio.World.Nodes.Single(n => n.Get<EntityRenderer>() != null).Id;
            studio.Select(prototype);
            host.TogglePreview();
            await Frame(host.Frames + 3);
            host.TogglePause();
            await Frame(host.Frames);
            var field = studio.World.Find<GameObject>(prototype)!.Get<Toy3D.Gameplay.WaveField>()!;
            Check(studio.World.EntityCount == 12288 && field.LastChunks > 1 && field.LastWorkers >= 1, "Parallel field");
            Check(studio.Frame.Batches.Any(b => b.Count > 10000), "Instance batch");
            Check(studio.Frame.Pick(new(0.5f), out var entity) == prototype && studio.World.Entities.Alive(entity), "Entity picking");
            var store = studio.World.Entities;
            await Task.Delay(250);
            Check(inspector.GetVisualDescendants().OfType<TextBlock>().Any(t =>
                t.Text?.Contains($"{store.Count:N0} entities    ·    {store.Chunks} chunks    ·    {store.ReservedBytes / 1048576.0:F2} MB") == true),
                "Live entity statistics");
            Console.WriteLine($"[Field] {store.Count} entities · {field.LastChunks} chunks · {field.LastWorkers} lanes · {store.BufferBytes} B columns · {store.SlotBytes} B slots");
            host.TogglePreview();
            await Frame(host.Frames);
            Check(store.Count == 0 && store.Chunks == 0 && store.ReservedBytes == 0 && studio.World.EntityCount == 0 &&
                studio.World.Serialize().SequenceEqual(editorScene), "Release transient columns");
            window.Close();
            return;
        }
        if (studio.World.Settings.Name == "Prism fracture")
        {
            var prismScene = studio.World.Serialize();
            var id = studio.World.Nodes.Single(n => n.Get<Breakable>() != null).Id;
            studio.Select(id);
            host.TogglePreview();
            host.TogglePause();
            await Frame(host.Frames);
            await Dispatcher.UIThread.InvokeAsync(static () => { }, DispatcherPriority.Background);
            window.UpdateLayout();
            var prism = studio.World.Find<GameObject>(id)!.Get<Breakable>()!;
            void Action(string name) => inspector.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == name)
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Action("Fracture");
            await Frame(host.Frames);
            Check(prism.Broken && studio.World.Nodes.Count(n => n.Get<MeshFilter>()?.Deformed != null) == 18, "Prism fragments");
            Action("Repair");
            await Frame(host.Frames);
            Check(!prism.Broken && prism.Debris == null && prism.Node.Get<MeshRenderer>()!.Enabled, "Restore the prism");
            host.TogglePreview();
            await Frame(host.Frames);
            Check(prismScene.SequenceEqual(studio.World.Serialize()), "Original model after simulation");
            Console.WriteLine("[Prism] Paused editor fracture, 18 mesh fragments, repair and exit play mode");
            window.Close();
            return;
        }
        if (studio.World.Settings.Name is "Fabric and fracture" or "Sun pennant")
        {
            var fabricScene = studio.World.Serialize();
            var id = studio.World.Nodes.Single(n => n.Get<Cloth>() != null).Id;
            studio.Select(id);
            host.TogglePreview();
            host.TogglePause();
            await Frame(host.Frames);
            await Dispatcher.UIThread.InvokeAsync(static () => { }, DispatcherPriority.Background);
            window.UpdateLayout();
            var cloth = studio.World.Find<GameObject>(id)!.Get<Cloth>()!;
            int vertices = cloth.Positions.Length;
            void Action(string name) => inspector.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == name)
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Action("Cut center");
            await Frame(host.Frames);
            if (cloth.Imported)
            {
                Check(cloth.TornEdges > 0 && cloth.Positions.Length > vertices, "Open triangle mesh seam");
                Check(cloth.Node.Get<MeshFilter>()!.Deformed!.Parts.Length == 5, "Keep imported material slots");
            }
            else
            {
                Check(cloth.TornEdges == cloth.Rows && cloth.Positions.Length == vertices + cloth.Rows + 1, "Open fabric seam");
                Check(cloth.Node.Get<MeshFilter>()!.Deformed!.Vertices.Length == cloth.Positions.Length, "Update paused mesh");
            }
            Action("Reset cloth");
            await Frame(host.Frames);
            Check(cloth.TornEdges == 0 && cloth.Positions.Length == vertices, "Restore paused mesh");
            host.TogglePreview();
            await Frame(host.Frames);
            Check(fabricScene.SequenceEqual(studio.World.Serialize()), "Restore original fabric scene");
            Console.WriteLine("[Cloth] Pause, cut, verify mesh, reset and exit play mode");
            window.Close();
            return;
        }
        if (studio.World.Settings.Name == "PhysX · Impact")
        {
            await PhysicsPreview(studio, inspector);
            window.Close();
            return;
        }
        if (studio.World.Nodes.Any(n => n.Get<Coast>() != null) && studio.Game)
        {
            await CoastPreview(studio);
            window.Close();
            return;
        }
        if (studio.World.Settings.PathTracing && studio.Game)
        {
            await TracePreview(studio);
            window.Close();
            return;
        }
        if (!studio.World.Nodes.Any(n => n.Get<Coast>() != null))
        {
            var before = studio.World.Serialize();
            var selection = studio.Document.Selection.ToArray();
            studio.Select(null);
            Button? Entry() => inspector.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Tag as string == "Scene rendering");
            for (int i = 0; i < 100 && Entry() == null; i++) await Task.Delay(30);
            Check(Entry() != null, "Real-time rendering entry");
            Entry()!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var node = studio.Document.Selected.Single();
            Check(node.Get<Coast>() is { Terrain: false, Beacon: false }, "Plain project added sample geometry");
            await Frame(host.Frames + 1);
            if (!studio.World.Nodes.Any(n => n.Get<CoastEffects>() != null || n.Get<Ocean>() != null))
            {
                async Task Toggle(int group, RenderFeature feature)
                {
                    studio.Select(node.Id);
                    await Dispatcher.UIThread.InvokeAsync(static () => { }, DispatcherPriority.Background);
                    var controls = inspector.GetVisualDescendants();
                    controls.OfType<ComboBox>().Single(b => b.Tag as string == "Rendering groups").SelectedIndex = group;
                    await Dispatcher.UIThread.InvokeAsync(static () => { }, DispatcherPriority.Background);
                    var box = inspector.GetVisualDescendants().OfType<CheckBox>().Single(b => feature.Equals(b.Tag));
                    box.IsChecked = !box.IsChecked;
                    await Frame(host.Frames);
                }
                await Toggle(9, RenderFeature.Dissolve);
                Check(!studio.World.Nodes.Any(n => n.Get<CoastEffects>() != null), "Dissolve created emitters");
                studio.Undo();
                await Toggle(9, RenderFeature.Distortion);
                Check(studio.Document.Selected.Single().Get<CoastEffects>() is
                    { Distortion: > 0, Embers: false, Smoke: false, Spray: false, Trails: false }, "Distortion enabled unrelated effects");
                studio.Undo();
                await Toggle(7, RenderFeature.FFTOcean);
                Check(studio.Document.Selected.Single().Get<Ocean>() is
                    { FourierWaves: true, GerstnerWaves: false, Foam: 0 }, "FFT enabled unrelated effects");
                studio.Undo();
                await Toggle(4, RenderFeature.RayTracedShadow);
                var configured = studio.World.Serialize();
                host.TogglePreview();
                await Frame(host.Frames + 12);
                host.TogglePreview();
                await Frame(host.Frames);
                Check(configured.SequenceEqual(studio.World.Serialize()) && !studio.Document.Playing, "Dynamic mesh preview restore");
                studio.Undo();
                Console.WriteLine("[Scene controls] Independent material, ocean, distortion and moving shadow checks passed");
            }
            studio.Undo();
            await Frame(host.Frames);
            Check(before.SequenceEqual(studio.World.Serialize()), "Undo real-time renderer");
            studio.Document.Select(selection);
            studio.Refresh();
            Console.WriteLine("[Scene controls] Enabled real-time rendering and restored the original scene");
        }
        if (studio.World.Nodes.Any(n => n.Get<MeshFilter>()?.Shape == Primitive.Cube))
            await Controls(studio, inspector);
        var original = studio.World.Serialize();
        long start = host.Frames;
        studio.Create("Sphere");
        var sphere = studio.Document.Selected.Single();
        studio.Edit(_ =>
        {
            sphere.Name = "Pearl";
            sphere.Transform.Position = new(0.4f, -0.35f, 1.55f);
            sphere.Transform.Scale = new(0.95f);
            sphere.Get<MeshRenderer>()!.Material!.Tint = new(0.28f, 0.95f, 0.64f, 1);
        });
        studio.Duplicate();
        var other = studio.Document.Selected.Single();
        studio.Reparent(sphere.Id);
        Check(other.Parent == sphere, "Reparent");
        studio.Select(sphere.Id, true);
        Check(studio.Document.Selection.Count == 2 && studio.Roots().Length == 1, "Multi-selection");
        studio.Delete();
        studio.Undo();
        Check(studio.Document.Selection.Count == 2, "Undo");
        studio.Undo();
        studio.Undo();
        studio.Undo();
        studio.Undo();
        Check(original.SequenceEqual(studio.World.Serialize()), "Edit rollback");
        studio.Undo(true);
        studio.Undo(true);
        Check(studio.Document.Selected.Single().Name == "Pearl", "Redo");
        await Frame(start);
        await Task.Delay(250);
        var state = studio.World.Serialize();
        host.TogglePreview();
        await Frame(host.Frames + 6);
        Check(studio.Game && studio.Document.Playing, "Game");
        host.TogglePause();
        host.Step();
        await Task.Delay(200);
        host.TogglePreview();
        Check(!studio.Game && !studio.Document.Playing && studio.World.Serialize().SequenceEqual(state), "Restore scene");
        if (saveCopy) await VerifyPreviewRecovery(studio, state);
        studio.Navigate(14, -18, false);
        studio.Zoom(1);
        await Frame(host.Frames);
        if (saveCopy)
        {
            string path = studio.FileName!;
            var texture = studio.Assets.Catalog["Textures/Weave.png"];
            studio.Use(texture);
            var args = Environment.GetCommandLineArgs();
            int option = Array.IndexOf(args, "--test-import");
            if (option >= 0)
            {
                string source = args[option + 1];
                studio.Import(source);
                var asset = studio.Inspected!;
                Check(asset.Kind == AssetKind.ModelScene && !File.Exists(studio.Source(asset.Path)), "FBX import");
                Button? AddToScene() => inspector.GetVisualDescendants().OfType<Button>().FirstOrDefault(b =>
                    b.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == "Add to scene"));
                for (int i = 0; i < 100 && AddToScene() == null; ++i) await Task.Delay(30);
                var add = AddToScene() ?? throw new InvalidOperationException("Missing FBX action in Inspector.");
                long previous = host.Frames;
                add.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Frame(previous);
                Check(studio.World.Nodes.Any(n => n.Get<MeshFilter>()?.Shape == Primitive.Imported), "FBX hierarchy");
                Console.WriteLine($"[Import] Editor loaded {asset.Path} with {asset.Dependencies.Length} parts");
            }
            studio.Save(path);
            var saved = studio.World.Serialize();
            using var assets = new AssetManager(studio.Project);
            using var startup = SceneLoading.Startup(studio.Project!, assets);
            Check(startup.Serialize().SequenceEqual(saved) && startup.Nodes.Any(n => n.Name == "Pearl"), "Compiled startup");
            var linked = assets.Catalog["Scenes/Main.toy3d"].Dependencies;
            Check(option < 0 ? linked.Length == 2 : linked.Any(id => assets.Catalog[id].Kind == AssetKind.Model),
                "Scene dependencies");
            long frame = host.Frames;
            await window.ChangeScene(studio.Project, path);
            await Frame(frame);
            Check(host.Studio!.World.Serialize().SequenceEqual(saved), "Reopen scene");
            host.Studio.SetGame(true);
        }
        await Task.Delay(650);
        Check(host.Error == null && host.Messages.All(m => m.Level != LogLevel.Error), "Editor error log");
        host.Log($"3D smoke passed  ·  {host.Frames} frames  ·  {host.Metrics}", LogLevel.Ready);
        window.Close();
    }

    [Toy3D.Core.Reflection.EngineType("PreviewFault")]
    private sealed class PreviewFault : ScriptComponent
    {
        internal bool OnExit;
        public override void Update(in Toy3D.Core.FrameTime time)
        {
            if (!OnExit) throw new IOException("Test preview update failed");
        }
        protected override void OnDestroyed()
        {
            if (OnExit) throw new IOException("Test preview exit failed");
        }
    }

    private async Task VerifyPreviewRecovery(StudioSession studio, byte[] original)
    {
        var selection = studio.Document.Selection.ToArray();
        studio.World.Schema.Types.Register<PreviewFault>();
        foreach (var mode in new[] { "update", "step", "exit" })
        {
            host.TogglePreview();
            var fault = studio.World.Add<PreviewFault>(studio.World.Create("Temporary script"));
            fault.OnExit = mode == "exit";
            long frame = host.Frames;
            if (mode == "step") host.Step();
            if (mode == "exit") { host.TogglePause(); host.TogglePreview(); }
            await Frame(frame);
            Check(!fault.IsAlive && !host.Playing && !host.Paused && !host.Animating &&
                !studio.Game && !studio.Document.Playing && host.PreviewLabel == "Play", $"Recover from {mode}");
            Check(studio.Document.Selection.SequenceEqual(selection) && studio.World.Serialize().SequenceEqual(original),
                $"Restore selection and contents after {mode}");
            var expected = fault.OnExit ? "Test preview exit failed" : "Test preview update failed";
            var error = host.Messages.Single(entry => entry.Level == LogLevel.Error);
            Check(error.Message == expected && host.Error == null, $"Report {mode} failure once");
            host.Messages.Remove(error);
        }
        host.TogglePreview();
        await Frame(host.Frames + 2);
        Check(host.Animating && studio.Game && studio.Document.Playing, "Restart after preview failure");
        host.TogglePreview();
        Console.WriteLine("[Editor] Restored preview after update, step and disposal failures.");
    }

    private async Task VerifyMerge(StudioSession studio, StudioInspector inspector, string folder)
    {
        if (Application.Current?.ApplicationLifetime is not Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop)
            throw new InvalidOperationException("Expected a desktop application.");
        string path = studio.FileName!;
        var cube = studio.World.Nodes.Single(n => n.Name == "Cube").Id;
        GameObject Target(SceneWorld world) => world.Find<GameObject>(cube)!;
        studio.Select(cube);
        studio.Edit(world =>
        {
            Target(world).Name = "Market stall";
            Target(world).Transform.Position = new(1, 2.5f, 3);
            Target(world).Transform.Scale = new(2, 2, 2);
            Target(world).Get<MeshRenderer>()!.Material!.Roughness = 0.42f;
        });
        using (var outside = SceneWorld.Load(path))
        {
            Target(outside).Name = "Café terrace";
            Target(outside).Transform.Position = new(-3, 1, 4.5f);
            Target(outside).Transform.Scale = new(1.3f);
            outside.Create("Trees");
            outside.Save(path);
        }
        var disk = File.ReadAllBytes(path);
        var first = window.SaveAsync(false);
        await Dispatcher.UIThread.InvokeAsync(static () => { }, DispatcherPriority.Background);
        var canceled = desktop.Windows.OfType<MergeWindow>().Single();
        canceled.Close();
        Check(!await first && studio.Dirty && disk.SequenceEqual(File.ReadAllBytes(path)), "Cancel preserves both revisions");
        var pending = window.SaveAsync(false);
        await Dispatcher.UIThread.InvokeAsync(static () => { }, DispatcherPriority.Background);
        var dialog = desktop.Windows.OfType<MergeWindow>().Single();
        Button Find(string name) => dialog.GetVisualDescendants().OfType<Button>().Single(b =>
            b.Tag as string == name || b.Content as string == name);
        void Click(string name) => Find(name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        try
        {
            Check(!Find("Merge and save").IsEnabled, "Require explicit resolution");
            Click("Local Name");
            Click("Disk Position");
            Check(!Find("Merge and save").IsEnabled, "Unresolved scale");
            dialog.UpdateLayout();
            var root = (Control)dialog.Content!;
            using (var image = new Avalonia.Media.Imaging.RenderTargetBitmap(new((int)root.Bounds.Width, (int)root.Bounds.Height)))
            {
                image.Render(root);
                using var file = new FileStream(Path.Combine(folder, "Merge.png"), FileMode.CreateNew, FileAccess.Write);
                image.Save(file, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
            }
            Click("Local Scale");
            Check(Find("Merge and save").IsEnabled, "Resolution complete");
            Click("Merge and save");
            Check(await pending && !studio.Dirty, "Commit selected values");
        }
        finally { if (dialog.IsVisible) dialog.Close(); }
        await Frame(host.Frames);
        Check(Target(studio.World).Name == "Market stall" && Target(studio.World).Transform.Scale == new Vector3(2) &&
            Target(studio.World).Transform.Position == new Vector3(-3, 1, 4.5f), "Manual choices");
        Check(studio.World.Nodes.Any(n => n.Name == "Trees") && Target(studio.World).Get<MeshRenderer>()!.Material!.Roughness == 0.42f,
            "Other edits from both authors");
        Check(File.ReadAllBytes(path).SequenceEqual(studio.World.Serialize()) && studio.Document.Selected.Single().Id == cube, "Saved selection");
        studio.Undo();
        Check(studio.World.Serialize().SequenceEqual(disk) && !studio.Document.CanUndo, "Undo keeps the other author");
        studio.Undo(true);
        Check(!studio.Dirty, "Redo restores the merge");
        var prefab = studio.Assets.Catalog["Cube.prefab"];
        studio.Inspect(prefab);
        await Dispatcher.UIThread.InvokeAsync(static () => { }, DispatcherPriority.Background);
        var edit = inspector.GetVisualDescendants().OfType<Button>().Single(b =>
            b.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == "Edit prefab"));
        edit.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        for (int i = 0; i < 200 && host.Studio == studio; i++) await Task.Delay(25);
        await Frame(host.Frames);
        var partition = host.Studio!;
        Check(partition.EditingPrefab, "Edit prefab as a document");
        var source = partition.FileName!;
        var identity = partition.World.Nodes.Single().Id;
        partition.Edit(world => world.Nodes.Single().Name = "Street corner");
        using (var outside = SceneWorld.Load(source))
        {
            outside.Create("Bench", outside.Nodes.Single());
            outside.Save(source);
        }
        Check(await window.SaveAsync(false), "Automatic prefab merge");
        Check(partition.World.Nodes.Single(n => n.Name == "Bench").Parent?.Id == identity, "Partition parent identity");
        Check(partition.World.Find<GameObject>(identity)?.Name == "Street corner", "Local prefab edit");
        Check(partition.Assets.Catalog["Cube.prefab"].Id == prefab.Id && partition.Project!.Settings.StartupScene == "Scenes/Main.toy3d",
            "Keep project entry and prefab identity");
        Check(partition.World.Serialize().SequenceEqual(File.ReadAllBytes(source)), "Updated prefab on disk");
        Console.WriteLine("[Merge] Cancel, three field choices, undo, redo, prefab editing and automatic merge");
    }

    private async Task VerifyShaderGraph(StudioSession studio, StudioInspector inspector, string folder)
    {
        var cube = studio.World.Nodes.Single(n => n.Get<MeshFilter>()?.Shape == Primitive.Cube);
        studio.Select(cube.Id);
        await Dispatcher.UIThread.InvokeAsync(static () => { }, DispatcherPriority.Background);
        var project = window.GetVisualDescendants().OfType<StudioProject>().First();
        project.GetVisualDescendants().OfType<Button>().Single(b => ToolTip.GetTip(b) as string == "New shader graph")
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (Application.Current?.ApplicationLifetime is not Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop)
            throw new InvalidOperationException("Expected a desktop application.");
        async Task<ShaderGraphWindow> Opened()
        {
            await Dispatcher.UIThread.InvokeAsync(static () => { }, DispatcherPriority.Background);
            var editor = desktop.Windows.OfType<ShaderGraphWindow>().Single();
            await editor.Preview;
            editor.UpdateLayout();
            Check(editor.GetVisualDescendants().OfType<SurfacePreview>().Single().Source != null,
                "Missing GPU preview. " + string.Join(" ", editor.GetVisualDescendants().OfType<TextBlock>().TakeLast(2).Select(b => b.Text)));
            return editor;
        }
        var dialog = await Opened();
        Button ButtonFor(string name) => dialog.GetVisualDescendants().OfType<Button>().Single(b =>
            b.Tag as string == name || b.Content as string == name);
        void Click(string name) => ButtonFor(name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        try
        {
            var canvas = dialog.GetVisualDescendants().OfType<ShaderGraphCanvas>().Single();
            canvas.Fit();
            var root = (Control)dialog.Content!;
            using (var image = new Avalonia.Media.Imaging.RenderTargetBitmap(new((int)root.Bounds.Width, (int)root.Bounds.Height)))
            {
                image.Render(root);
                using var file = new FileStream(Path.Combine(folder, "ShaderGraph.png"), FileMode.CreateNew, FileAccess.Write);
                image.Save(file, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
            }
            var first = dialog.Nodes;
            Drag(canvas, canvas.Screen(new(25, 16)), canvas.Screen(new(43, 44)));
            Check(dialog.Nodes[0].X > 0, "Move surface constant");
            Click("Undo");
            Check(dialog.Nodes == first, "Undo surface drag");
            Drag(canvas, canvas.Screen(new(159, 46)), canvas.Screen(new(216, 161)));
            Check(dialog.Nodes[3].B == 1, "Change surface link");
            var wired = dialog.Nodes;
            Drag(canvas, canvas.Screen(new(591, 513)), canvas.Screen(new(216, 513)));
            Check(wired == dialog.Nodes, "Reject surface feedback");
            Click("Undo");
            Check(dialog.Nodes == first, "Undo surface link");
            dialog.SelectNode(1);
            dialog.UpdateLayout();
            var input = dialog.GetVisualDescendants().OfType<TextBox>().Single(t => t.Tag as string == "Surface constant 0");
            input.Text = "0.09";
            input.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
            Check(dialog.Nodes[0].Value.X == 0.09f, "Surface constant edit");
            var preview = dialog.GetVisualDescendants().OfType<SurfacePreview>().Single();
            var previous = preview.Source;
            dialog.GetVisualDescendants().OfType<Slider>().Single(b => b.Tag as string == "Preview time").Value = 1.3;
            dialog.GetVisualDescendants().OfType<ComboBox>().Single(b => b.Tag as string == "Preview mesh").SelectedIndex = 1;
            await dialog.Preview;
            Check(previous != preview.Source && ButtonFor("Save shader").IsEnabled, "Refresh preview on UV quad");
            Click("Save shader");
            await dialog.Saved;
            Check(!dialog.IsVisible, "Compile shader graph");
            var asset = studio.Assets.Catalog["Glaze.shadergraph"];
            Check(studio.Inspected == asset, "Inspect new surface");
            studio.Use(asset);
            await Frame(host.Frames);
            Check(studio.World.Find<GameObject>(cube.Id)!.Get<MeshRenderer>()!.Material!.Shader == asset.Id &&
                studio.Frame.Batches.Any(b => b.Shader.Interface.Definition.Name == "Toy3D/SurfaceGraph"), "Show graph in viewport");
            studio.Undo();
            Check(studio.World.Find<GameObject>(cube.Id)!.Get<MeshRenderer>()!.Material!.Shader != asset.Id, "Undo graph material");
            studio.Inspect(asset);
            await Dispatcher.UIThread.InvokeAsync(static () => { }, DispatcherPriority.Background);
            inspector.GetVisualDescendants().OfType<Button>().Single(b => b.GetVisualDescendants().OfType<TextBlock>()
                .Any(t => t.Text == "Edit shader graph")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            dialog = await Opened();
            Check(dialog.Nodes[0].Value.X == 0.09f, "Reopen surface graph");
            dialog.Replace(dialog.Nodes[0] with { Value = new(0.2f, 0.3f, 0.5f, 1) });
            await dialog.Preview;
            Click("Save shader");
            await dialog.Saved;
            Check(!dialog.IsVisible && studio.Assets.Catalog[asset.Id].Revision != asset.Revision, "Recompile existing graph");
            Check(!Directory.EnumerateDirectories(studio.Project!.Library, ".preview-*").Any(), "Release temporary preview programs");
            Console.WriteLine("[Shader graph] Project, edit, links, cycles, undo, Vulkan sphere and quad, compile, apply, reopen");
        }
        finally { if (dialog.IsVisible) dialog.Close(); }
    }

    private async Task VerifyTextureGraph(StudioSession studio, string folder)
    {
        var cube = studio.World.Nodes.Single(n => n.Get<MeshFilter>()?.Shape == Primitive.Cube);
        studio.Select(cube.Id);
        var dialog = new TextureGraphWindow(studio);
        var shown = dialog.ShowDialog(window);
        try
        {
            await Dispatcher.UIThread.InvokeAsync(static () => { }, DispatcherPriority.Background);
            await dialog.Preview;
            dialog.UpdateLayout();
            var canvas = dialog.GetVisualDescendants().OfType<TextureGraphCanvas>().Single();
            var root = (Control)dialog.Content!;
            canvas.Fit();
            using (var image = new Avalonia.Media.Imaging.RenderTargetBitmap(new((int)root.Bounds.Width, (int)root.Bounds.Height)))
            {
                image.Render(root);
                using var file = new FileStream(Path.Combine(folder, "MaterialMap.png"), FileMode.CreateNew, FileAccess.Write);
                image.Save(file, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
            }
            var first = dialog.Graph;
            var node = first.Nodes[0];
            var from = canvas.Screen(new(node.X + 20, node.Y + 16));
            Drag(canvas, from, from + new Avalonia.Vector(20, 24));
            Check(dialog.Graph.Nodes[0].X > node.X, "Map node drag");
            Button ButtonFor(string name) => dialog.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == name);
            ButtonFor("Undo").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(dialog.Graph == first, "Map undo");
            ButtonFor("Redo").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(dialog.Graph != first, "Map redo");
            ButtonFor("Undo").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Drag(canvas, canvas.Screen(new(187, 79)), canvas.Screen(new(468, 70 + 177)));
            Check(dialog.Graph.Nodes[5].B == 1, "Map wire");
            var wired = dialog.Graph;
            Drag(canvas, canvas.Screen(new(627, 223)), canvas.Screen(new(248, 150)));
            Check(dialog.Graph == wired, "Reject cyclic link");
            ButtonFor("Undo").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await dialog.Preview;
            var save = dialog.GetVisualDescendants().OfType<Button>().Single(b => b.Tag as string == "Save map");
            Check(save.IsEnabled, "Map preview");
            save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(!dialog.IsVisible, "Save texture map");
            await shown;
            var map = studio.Assets.Catalog["Plate.texgraph"];
            Check(studio.Inspected == map && studio.Assets.DescribeTexture(map.Id).Levels == 10, "Inspect imported material map");
            studio.Use(map);
            await Frame(host.Frames);
            Check(cube.Get<MeshRenderer>()!.Material!.Texture == map.Id && studio.Frame.Batches.Any(b => b.Texture.Width == 512),
                "Map assignment in viewport");
            studio.Undo();
            Check(studio.World.Find<GameObject>(cube.Id)!.Get<MeshRenderer>()!.Material!.Texture != map.Id, "Undo map assignment");
            string external = Path.Combine(folder, "Fixture.texgraph");
            File.Copy(studio.Source(map.Path), external);
            studio.Import(external);
            Check(studio.Inspected?.Path == "Imported/Fixture.texgraph" && File.Exists(studio.Source("Imported/Fixture.texgraph")),
                "Imported graph remains editable");
            var reopened = new TextureGraphWindow(studio, map.Path);
            var close = reopened.ShowDialog(window);
            try
            {
                await Dispatcher.UIThread.InvokeAsync(static () => { }, DispatcherPriority.Background);
                await reopened.Preview;
                Check(reopened.Graph.Nodes.SequenceEqual(first.Nodes), "Reopen saved graph");
                reopened.Replace(first.Nodes[0] with { Color = "#246813" });
                await reopened.Preview;
                reopened.GetVisualDescendants().OfType<Button>().Single(b => b.Tag as string == "Save map")
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(!reopened.IsVisible && studio.Assets.Catalog[map.Id].Revision != map.Revision, "Rebuild graph preserving identity");
                await close;
            }
            finally { if (reopened.IsVisible) reopened.Close(); }
            Console.WriteLine("[Map] Drag, wire, cycle prevention, undo, preview, save, apply, import and edit");
        }
        finally { if (dialog.IsVisible) dialog.Close(); }
    }

    private async Task Relay(StudioSession studio, StudioInspector inspector)
    {
        byte[] original = studio.World.Serialize();
        studio.Select(null);
        await Dispatcher.UIThread.InvokeAsync(static () => { }, DispatcherPriority.Background);
        Check(inspector.GetVisualDescendants().OfType<TextBlock>().Any(b => b.Text == "Dead zone"), "Input action editor");
        var revision = inspector.GetVisualDescendants().OfType<TextBox>().Single(b => b.Tag as string == "Previous scene revision");
        int versions = studio.World.Settings.CompatibleSaves.Length;
        revision.Text = new string('A', 64);
        var allow = inspector.GetVisualDescendants().OfType<Button>().Single(b => b.Tag as string == "Allow revision");
        allow.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(studio.World.Settings.CompatibleSaves.Length == versions + 1, "Select compatible save");
        studio.Undo();
        Check(original.SequenceEqual(studio.World.Serialize()), "Undo save compatibility edit");
        bool initialGame = studio.Game;
        studio.SetGame(false);
        studio.Select(studio.World.Settings.MainCamera!.Node.Id);
        await Dispatcher.UIThread.InvokeAsync(static () => { }, DispatcherPriority.Background);
        var split = inspector.GetVisualDescendants().OfType<Button>().Where(b => b.ContextMenu != null)
            .SelectMany(b => b.ContextMenu!.Items.OfType<MenuItem>()).Single(m => m.Header as string == "Split Screen");
        split.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        await Frame(host.Frames);
        Check(studio.World.Settings.MainCamera.Node.Get<SplitScreen>() != null && studio.Frame.ViewCount == 1, "Scene view stays single");
        host.DockFactory.SetActiveDockable(host.DockFactory.Profiler!);
        host.TogglePreview();
        await Frame(host.Frames, "2 views");
        Check(studio.Game && studio.Frame.ViewCount == 2, "Split cameras in Game view");
        var history = studio.Profile;
        for (int i = 0; i < 120 && (history.Display < 0 || history[history.Display].Graphs.Length != 3); i++)
            await Task.Delay(20);
        Check(history.Display >= 0 && history[history.Display].Graphs.Length == 3, "Two camera graphs plus compositor");
        if (Environment.GetEnvironmentVariable("TOY3D_TEST_RENDERDOC") is { } captureFile)
        {
            var profiler = window.GetVisualDescendants().OfType<StudioProfiler>().Single();
            Button ButtonNamed(string name) => profiler.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == name);
            Check(ButtonNamed("RenderDoc").IsVisible && !ButtonNamed("Replay").IsVisible, "Initial capture toolbar");
            studio.RequestCapture(captureFile);
            await Frame(host.Frames + 2, "2 views");
            Check(studio.LastCapture == captureFile && new FileInfo(captureFile).Length > 1024, "Live split screen capture");
            for (int i = 0; i < 50 && !ButtonNamed("Replay").IsVisible; i++) await Task.Delay(20);
            Check(ButtonNamed("Replay").IsVisible, "Replay saved frame");
            long bytes = new FileInfo(captureFile).Length;
            try { studio.RequestCapture(captureFile); throw new InvalidOperationException("Accepted an existing capture."); }
            catch (IOException) { }
            Check(studio.PendingCapture == null && new FileInfo(captureFile).Length == bytes, "Preserve previous capture");
            Console.WriteLine($"[RenderDoc] Editor split screen · {bytes} bytes");
        }
        await InspectGraph(studio, false);
        Check(history.Recording, "Resume automatic recording after inspecting frame");
        host.DockFactory.SetActiveDockable(host.DockFactory.Console);
        history.Clear();
        host.TogglePreview();
        await Frame(host.Frames, "visible");
        studio.Undo();
        Check(studio.Frame.ViewCount == 1 && original.SequenceEqual(studio.World.Serialize()), "Undo split screen");
        var region = studio.World.Nodes.Single(n => n.Get<NavigationGrid>() != null).Id;
        studio.Select(region);
        await Dispatcher.UIThread.InvokeAsync(static () => { }, DispatcherPriority.Background);
        var navLink = inspector.GetVisualDescendants().OfType<Button>().Where(b => b.ContextMenu != null)
            .SelectMany(b => b.ContextMenu!.Items.OfType<MenuItem>()).Single(m => m.Header as string == "Navigation Link");
        navLink.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        await Dispatcher.UIThread.InvokeAsync(static () => { }, DispatcherPriority.Background);
        var createLanding = inspector.GetVisualDescendants().OfType<Button>().Single(b => b.Content is StackPanel row &&
            row.Children.OfType<TextBlock>().Any(t => t.Text == "Create landing"));
        createLanding.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Dispatcher.UIThread.InvokeAsync(static () => { }, DispatcherPriority.Background);
        var link = studio.World.Find<GameObject>(region)!.Get<NavigationLink>()!;
        Check(link.Landing != null && Vector3.Distance(link.Node.World.Translation, link.Landing.World.Translation) == 2,
            "Create navigation link markers");
        var selectLanding = inspector.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == "Select landing");
        selectLanding.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(studio.Document.Selected.Single().Id == link.Landing!.Id, "Select landing marker");
        studio.Undo();
        studio.Undo();
        Check(original.SequenceEqual(studio.World.Serialize()), "Undo navigation link");
        Console.WriteLine("[Navigation] Add jump link, create and select landing point, undo both changes");
        studio.Select(region);
        studio.Edit(world =>
        {
            var grid = world.Find<GameObject>(region)!.Get<NavigationGrid>()!;
            grid.Mode = NavigationMode.Polygons;
            grid.AutoJumpDistance = 4;
        });
        host.TogglePreview();
        studio.SetGame(false);
        await Frame(host.Frames, "visible");
        await Dispatcher.UIThread.InvokeAsync(static () => { }, DispatcherPriority.Background);
        var surface = studio.World.Find<GameObject>(region)!.Get<NavigationGrid>()!;
        Check(inspector.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text?.Contains("Jump candidates") == true),
            "Automatic jump overlay and counters");
        int bake = surface.Revision;
        var rebuild = inspector.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == "Rebuild navigation");
        rebuild.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Frame(host.Frames);
        Check(surface.Mode == NavigationMode.Polygons && surface.PolygonCount > 0 && surface.Revision > bake &&
            surface.Edges.Length > surface.PolygonCount, "Rebuild and inspect polygon navigation");
        Check(surface.LastRebuiltTiles == 2 && surface.LastSampled == surface.Columns * surface.Rows, "Full tile rebuild");
        bake = surface.Revision;
        var update = inspector.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == "Update changed areas");
        update.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Frame(host.Frames);
        Check(surface.Revision == bake && surface.LastSampled == 0 && surface.LastRebuiltTiles == 0,
            "Skip unchanged navigation geometry");
        Console.WriteLine($"[Navigation] {surface.Walkable} cells, {surface.PolygonCount} polygons, {surface.Edges.Length} edges, {surface.GeneratedJumps.Length} jumps, " +
            $"{surface.LastRebuiltTiles}/{surface.TileCount} tiles rebuilt when unchanged");
        host.TogglePreview();
        studio.Undo();
        Check(original.SequenceEqual(studio.World.Serialize()), "Undo navigation mode");
        studio.SetGame(initialGame);
        await VerifyBehavior(studio, inspector);
        Check(original.SequenceEqual(studio.World.Serialize()), "Undo behavior changes");
        await VerifyTimeline(studio);
        Check(original.SequenceEqual(studio.World.Serialize()), "Undo timeline changes");
        var arm = studio.World.Nodes.First(n => n.Get<AnimationPlayer>() is { BlendClips.Length: > 0 }).Id;
        studio.Select(arm);
        await Dispatcher.UIThread.InvokeAsync(static () => { }, DispatcherPriority.Background);
        var append = inspector.GetVisualDescendants().OfType<Button>().Single(b => b.Tag as string == "Add blend clip");
        append.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(studio.World.Find<GameObject>(arm)!.Get<AnimationPlayer>()!.BlendClips.Length == 3, "Edit blend tree");
        studio.Undo();
        Check(original.SequenceEqual(studio.World.Serialize()), "Undo blend tree");
        var id = studio.World.Nodes.First(n => n.Name == "Pulse" && n.Get<AnimationPlayer>() != null).Id;
        studio.Select(id);
        await VerifyBlendPad(studio, inspector, id);
        Check(original.SequenceEqual(studio.World.Serialize()), "Undo 2D blend tree");
        studio.Select(id);
        await Dispatcher.UIThread.InvokeAsync(static () => { }, DispatcherPriority.Background);
        window.UpdateLayout();
        var menu = inspector.GetVisualDescendants().OfType<Button>().Where(b => b.ContextMenu != null)
            .SelectMany(b => b.ContextMenu!.Items.OfType<MenuItem>()).ToArray();
        var orbit = menu.SingleOrDefault(m => m.Header as string == "Orbit Camera")
            ?? throw new InvalidOperationException("Orbit Camera missing from " + string.Join(", ", menu.Select(m => m.Header)) +
                ". Inspector ends with " + string.Join(", ", inspector.GetVisualDescendants().OfType<TextBlock>().TakeLast(5).Select(t => t.Text)));
        orbit.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Check(studio.World.Find<GameObject>(id)!.Get<Toy3D.Gameplay.OrbitCamera>() != null, "Gameplay script menu");
        studio.Undo();
        Check(original.SequenceEqual(studio.World.Serialize()), "Undo script attachment");
        studio.Select(id);
        host.DockFactory.SetActiveDockable(host.DockFactory.Profiler!);
        host.TogglePreview();
        host.TogglePause();
        await Dispatcher.UIThread.InvokeAsync(static () => { }, DispatcherPriority.Background);
        var devices = inspector.GetVisualDescendants().OfType<ComboBox>().Single(b => b.Tag as string == "Audio output");
        Check(devices.Items.Count == AudioMixer.Outputs().Length + 1, "Audio devices");
        var speakers = inspector.GetVisualDescendants().OfType<ComboBox>().Single(b => b.Tag as string == "Speaker layout");
        speakers.SelectedIndex = 1;
        Check(studio.World.Audio.PreferredLayout == SpeakerLayout.Surround51, "Preview surround output");
        speakers.SelectedIndex = 3;
        Check(studio.World.Audio.PreferredLayout == SpeakerLayout.Surround714 && !studio.World.Audio.Headphones, "Preview height output");
        speakers.SelectedIndex = 4;
        Check(studio.World.Audio.Headphones && studio.World.Audio.PreferredLayout == SpeakerLayout.Stereo, "Preview headphones");
        speakers.SelectedIndex = 0;
        Check(!studio.World.Audio.Headphones && studio.World.Audio.PreferredLayout == SpeakerLayout.Stereo, "Restore stereo");
        var slider = inspector.GetVisualDescendants().OfType<Slider>().Single(s => s.Tag as string == "Animation time");
        slider.Value = 0.9;
        var play = studio.World;
        Check(Math.Abs(play.Find<GameObject>(id)!.Transform.Position.Y - 0.04) < 0.001, "Scrub clip in preview");
        studio.Select(arm);
        await Dispatcher.UIThread.InvokeAsync(static () => { }, DispatcherPriority.Background);
        var blend = inspector.GetVisualDescendants().OfType<Slider>().Single(s => s.Tag as string == "Blend parameter");
        blend.Value = 3.4;
        var armPlayer = play.Find<GameObject>(arm)!.Get<AnimationPlayer>()!;
        Check(armPlayer.UpperWeight is > 0.49f and < 0.51f, "Preview blend weights");
        armPlayer.OverrideParameter(null);
        var hero = play.Nodes.Single(n => n.Get<CharacterMotor>() is { PlayerInput: true, InputPlayer: 1 });
        var partner = play.Nodes.Single(n => n.Get<CharacterMotor>() is { PlayerInput: true, InputPlayer: 2 });
        studio.Select(hero.Id);
        host.TogglePause();
        window.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.S });
        window.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Up });
        Check(play.Input.Axis("Vertical") == -1 && play.Input.Axis("Vertical", 2) == 1,
            $"Simultaneous keyboard controls {play.Input.Axis("Vertical")} and {play.Input.Axis("Vertical", 2)}");
        for (int i = 0; i < 200 && play.Nodes.Count(n => n.Active && n.Get<Collectible>() != null) > 2; i++) await Task.Delay(16);
        window.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyUpEvent, Key = Key.Up });
        window.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyUpEvent, Key = Key.S });
        Check(!play.Input.Held("Vertical") && hero.World.Translation.Z > 2.5f, "Game keyboard");
        Check(!play.Input.Held("Vertical", 2) && partner.World.Translation.Z < -2.5f, $"Second keyboard player at {partner.World.Translation}");
        Check(play.Nodes.Count(n => n.Active && n.Get<Collectible>() != null) == 2, "Two local pickups");
        await Frame(host.Frames);
        await VerifyProfile(studio);
        Console.WriteLine($"[Game smoke] Input, animation, PhysX, navigation · audio device {play.Audio.DeviceOpen}");
        host.TogglePreview();
        await Frame(host.Frames);
        Check(!play.Audio.Active && !play.Physics.Loaded && original.SequenceEqual(studio.World.Serialize()), "Isolated preview");
        Check(host.Error == null && host.Messages.All(m => m.Level != LogLevel.Error), "Game editor log");
    }

    private async Task VerifyBlendPad(StudioSession studio, StudioInspector inspector, Guid id)
    {
        async Task Refresh()
        {
            await Dispatcher.UIThread.InvokeAsync(static () => { }, DispatcherPriority.Background);
            window.UpdateLayout();
        }
        Control Find(string tag) => inspector.GetVisualDescendants().OfType<Control>().Single(c => c.Tag as string == tag);
        await Refresh();
        Find("Create 2D blend tree").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Refresh();
        var author = studio.World.Find<GameObject>(id)!.Get<AnimationPlayer>()!;
        var edit = Find("Blend points");
        var center = new Point(edit.Bounds.Width / 2, edit.Bounds.Height / 2);
        Drag(edit, center, center + new Avalonia.Vector(14, -8));
        Check(author.BlendPoints[0].X > 0 && author.BlendPoints[0].Y > 0, "Edit 2D blend point");
        await Refresh();
        Find("Add blend point").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(author.BlendPoints.Length == 6, "Add 2D blend point");
        studio.Undo();
        await Refresh();
        host.TogglePreview();
        host.TogglePause();
        await Refresh();
        var preview = Find("Blend pad");
        var player = studio.World.Find<GameObject>(id)!.Get<AnimationPlayer>()!;
        Drag(preview, center, center + new Avalonia.Vector(43, -20));
        Check(player.TwoDimensional && player.Blending && player.CurrentPoint.X > player.BlendPoints[0].X &&
            player.CurrentPoint.Y > player.BlendPoints[0].Y && player.ThirdClip != Guid.Empty, "Preview all three weighted clips");
        if (Environment.GetEnvironmentVariable("TOY3D_TEST_OUTPUT") is { } directory)
        {
            using var image = new Avalonia.Media.Imaging.RenderTargetBitmap(new((int)preview.Bounds.Width, (int)preview.Bounds.Height));
            image.Render(preview);
            using var stream = new FileStream(Path.Combine(directory, "Blend.png"), FileMode.CreateNew, FileAccess.Write);
            image.Save(stream, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
        }
        host.TogglePreview();
        await Refresh();
        ((CheckBox)Find("Motion matching")).IsChecked = true;
        await Refresh();
        host.TogglePreview();
        host.TogglePause();
        await Refresh();
        var search = Find("Motion search");
        var matched = studio.World.Find<GameObject>(id)!.Get<AnimationPlayer>()!;
        Check(matched.MotionMatching && matched.IndexedPoses > 0 && matched.MotionClipIndex >= 0, "Build pose index");
        var pad = Find("Blend pad");
        var origin = new Point(pad.Bounds.Width / 2, pad.Bounds.Height / 2);
        Drag(pad, origin, new(pad.Bounds.Width - 26, origin.Y));
        await Refresh();
        Check(matched.MotionSearches > 1 && matched.MotionClipIndex == 1 &&
            matched.UpperClip == Guid.Empty && matched.MotionScores(1).Length > 0, "Pose search preview");
        if (Environment.GetEnvironmentVariable("TOY3D_TEST_OUTPUT") is { } folder)
        {
            using var image = new Avalonia.Media.Imaging.RenderTargetBitmap(new((int)search.Bounds.Width, (int)search.Bounds.Height));
            image.Render(search);
            using var file = new FileStream(Path.Combine(folder, "Motion.png"), FileMode.CreateNew, FileAccess.Write);
            image.Save(file, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
        }
        Console.WriteLine($"[Motion] {matched.IndexedPoses} poses · {matched.MotionSearches} searches · clip {matched.MotionClipIndex}");
        host.TogglePreview();
        studio.Undo();
        studio.Undo();
        studio.Undo();
        await Refresh();
        Console.WriteLine("[Blend] 2D edit, add, preview, blend and undo");
    }

    private async Task VerifyRetarget(StudioSession studio, StudioInspector inspector, string output)
    {
        async Task Refresh()
        {
            await Dispatcher.UIThread.InvokeAsync(static () => { }, DispatcherPriority.Background);
            window.UpdateLayout();
        }
        T Find<T>(string tag) where T : Control =>
            inspector.GetVisualDescendants().OfType<T>().Single(c => c.Tag as string == tag);
        var assets = studio.Assets;
        var input = assets.Catalog["Scout.fbx"].Dependencies.Select(id => assets.Catalog[id])
            .Single(r => r.Kind == AssetKind.Animation);
        studio.Inspect(input);
        await Refresh();
        Find<ComboBox>("Retarget model").SelectedIndex = 1;
        await Refresh();
        var pairing = Find<ComboBox>("Retarget joint");
        int auto = pairing.SelectedIndex;
        Check(auto > 0 && pairing.SelectedItem!.ToString()!.Contains("Upper"), "Auto map upper joint");
        pairing.SelectedIndex = 0;
        pairing.SelectedIndex = auto;
        Find<ComboBox>("Retarget motion").SelectedIndex = 1;
        Find<TextBox>("Retarget scale").Text = "0.25";
        string relative = $"Motion/{new DirectoryInfo(output).Name}.anim";
        Find<TextBox>("Retarget path").Text = relative;
        await Refresh();
        var panel = Find<StackPanel>("Retarget panel");
        using (var image = new Avalonia.Media.Imaging.RenderTargetBitmap(new((int)panel.Bounds.Width, (int)panel.Bounds.Height)))
        {
            image.Render(panel);
            using var file = new FileStream(Path.Combine(output, "Retarget.png"), FileMode.CreateNew, FileAccess.Write);
            image.Save(file, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
        }
        Find<Button>("Bake animation").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Refresh();
        Check(studio.Inspected?.Path == relative, "Inspect baked animation");
        using var baked = assets.AcquireAnimation(assets.Catalog[relative].Id);
        var translation = baked.Value.Tracks.Single(t => t.Type == TrackType.Position);
        Check(Math.Abs(ModelAnimation.Sample(translation, 1).X - 0.5f) < 0.001f, "Retarget travel");
        Console.WriteLine("[Retarget] Matched upper joint, changed mapping, scaled motion and saved a new animation");
    }

    private async Task VerifyBehavior(StudioSession studio, StudioInspector inspector)
    {
        var agent = studio.World.Nodes.Select(n => n.Get<NavigationAgent>()).OfType<NavigationAgent>().First();
        async Task Refresh()
        {
            await Dispatcher.UIThread.InvokeAsync(static () => { }, DispatcherPriority.Background);
            window.UpdateLayout();
        }
        T Find<T>(string tag) where T : Control =>
            inspector.GetVisualDescendants().OfType<T>().Single(c => c.Tag as string == tag);
        void Menu(int index, string name) => Find<Button>($"Behavior menu {index}").ContextMenu!.Items.OfType<MenuItem>()
            .Single(b => b.Header as string == name).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        void Capture(string tag, string name)
        {
            if (Environment.GetEnvironmentVariable("TOY3D_TEST_OUTPUT") is not { } directory) return;
            var panel = Find<StackPanel>(tag);
            using var image = new Avalonia.Media.Imaging.RenderTargetBitmap(new((int)panel.Bounds.Width, (int)panel.Bounds.Height));
            image.Render(panel);
            using var file = new FileStream(Path.Combine(directory, name), FileMode.CreateNew, FileAccess.Write);
            image.Save(file, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
        }
        studio.Select(agent.Node.Id);
        await Refresh();
        Find<Button>("Create behavior tree").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Refresh();
        Check(agent.GetTree().SequenceEqual(BehaviorStep.Default()), "Create default plan");
        Menu(1, "Wrap in sequence");
        await Refresh();
        Menu(1, "Add child");
        await Refresh();
        Menu(3, "Move up");
        await Refresh();
        Find<ComboBox>("Behavior step 2").SelectedItem = "Visible";
        await Refresh();
        var plan = agent.GetTree();
        Check(plan.Length == 6 && plan[1].Task == AgentTask.Sequence && plan[2].Task == AgentTask.Visible &&
            plan[3].Task == AgentTask.Chase && plan[3].Depth == 2, "Compose and reorder a decision branch");
        Capture("Behavior outline", "Behavior.png");
        studio.Edit(world => agent.BlackboardNode = world.Add<Blackboard>(world.Create("Squad")).Node);
        await Refresh();
        Find<ComboBox>("Behavior step 2").SelectedItem = "Write Number";
        await Refresh();
        var key = Find<TextBox>("Behavior key 2");
        key.Text = "squad.level";
        key.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
        await Refresh();
        Check(agent.GetTree()[2] is { Task: AgentTask.WriteNumber, Key: "squad.level" }, "Edit shared key");
        host.TogglePreview();
        host.TogglePause();
        host.Step();
        await Refresh();
        var live = studio.World.Find<NavigationAgent>(agent.Id)!;
        Check(live.Trace.Length == 6 && live.Trace[0] == BehaviorStatus.Success, "Behavior execution");
        Check(Find<TextBlock>("Behavior state 0").Text == "Success", "Display live decision state");
        Check(live.Board?.Contains("squad.level") == true, "Agent published a squad value");
        await Task.Delay(200);
        Check(Find<TextBlock>("Blackboard facts").Text!.Contains("squad.level"), "Inspect squad value");
        Capture("Behavior monitor", "Decisions.png");
        host.TogglePreview();
        for (int i = 0; i < 8; i++) studio.Undo();
        await Refresh();
        Check(studio.World.Find<NavigationAgent>(agent.Id) is { BlackboardNode: null, StepCount: 0 }, "Undo board and plan");
        Console.WriteLine("[Behavior] Build, wrap, reorder, publish, inspect blackboard, restore");
    }

    private async Task VerifyTimeline(StudioSession studio)
    {
        host.DockFactory.SetActiveDockable(host.DockFactory.Timeline!);
        async Task Refresh()
        {
            await Dispatcher.UIThread.InvokeAsync(static () => { }, DispatcherPriority.Background);
            window.UpdateLayout();
        }
        StudioTimeline Panel() => window.GetVisualDescendants().OfType<StudioTimeline>().Single();
        void Click(string tag)
        {
            var button = Panel().GetVisualDescendants().OfType<Button>().Single(b => b.Tag as string == tag);
            Check(button.IsEnabled, tag);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        void Seek(string value)
        {
            var time = Panel().GetVisualDescendants().OfType<TextBox>().Single(b => b.Tag as string == "Timeline time");
            time.Text = value;
            time.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
        }
        await Refresh();
        Click("Create timeline");
        var camera = studio.World.Settings.MainCamera!.Node;
        var lamp = studio.World.Nodes.First(n => n.Get<LocalLight>() != null);
        var robot = studio.World.Nodes.First(n => n.Get<CharacterMotor>() != null);
        studio.Document.Select([camera.Id, lamp.Id, robot.Id]);
        studio.Refresh();
        await Refresh();
        Click("Key selection");
        var originalPosition = camera.Transform.Position;
        var cameraId = camera.Id;
        for (int i = 1; i <= 4; i++)
        {
            studio.Edit(_ =>
            {
                camera.Transform.Position = originalPosition + new Vector3(2 * i, 0, 0);
                lamp.Get<LocalLight>()!.Intensity = 8 + 3 * i;
            });
            await Refresh();
            Seek(i.ToString());
            Click("Key selection");
        }
        await Refresh();
        var track = camera.Get<TimelineTrack>()!;
        Check(track.Times.SequenceEqual([0, 1, 2, 3, 4]), "Record camera keyframes");
        var lane = Panel().GetVisualDescendants().OfType<Control>().Single(c => c.Tag is Guid id && id == cameraId);
        double X(double t) => 14 + (lane.Bounds.Width - 28) * t / 5;
        Drag(lane, new(X(3), 12), new(X(3.5), 12));
        Check(track.Times[3] == 3.5, "Retime a key by dragging");
        await Refresh();
        Click("Delete key");
        Check(track.Times.Length == 4, "Delete key");
        studio.Undo();
        await Refresh();
        studio.Select(cameraId);
        await Refresh();
        T ControlByTag<T>(string tag) where T : Control =>
            window.GetVisualDescendants().OfType<T>().Single(c => c.Tag as string == tag);
        ControlByTag<ComboBox>("Easing segment").SelectedIndex = 1;
        await Refresh();
        var graph = ControlByTag<Control>("Easing handles");
        Point Handle(double x, double y) => new(16 + (graph.Bounds.Width - 32) * x, 16 + (graph.Bounds.Height - 32) * (1 - y));
        Drag(graph, Handle(1.0 / 3, 0), Handle(0.18, 0.63));
        await Refresh();
        var curveTrack = studio.World.Find<GameObject>(cameraId)!.Get<TimelineTrack>()!;
        Check(curveTrack.EasingAt(1) is { X: > 0.17f and < 0.19f, Y: > 0.62f and < 0.64f }, "Drag easing handle");
        var field = ControlByTag<TextBox>("Easing End X");
        field.Text = "0.73";
        field.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
        await Refresh();
        Check(curveTrack.EasingAt(1)?.Z == 0.73f && curveTrack.Progress(1, 0.5) > 0.7f, "Numeric easing field");
        async Task Choose(string tag, int index)
        {
            ControlByTag<ComboBox>(tag).SelectedIndex = index;
            await Refresh();
        }
        async Task Value(string tag, string value)
        {
            var box = ControlByTag<TextBox>(tag);
            box.Text = value;
            box.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
            await Refresh();
        }
        await Choose("Easing channel", 8);
        await Value("Channel From", "38");
        await Value("Channel To", "70");
        await Choose("Easing preset", 3);
        await Choose("Easing channel", 1);
        await Choose("Easing preset", 2);
        var channelPlot = ControlByTag<Control>("Channel curve");
        var middle = new Point(channelPlot.Bounds.Width / 2, channelPlot.Bounds.Height / 2);
        Drag(channelPlot, middle, new(middle.X, middle.Y - (channelPlot.Bounds.Height - 24) / 8));
        await Refresh();
        Check(Math.Abs(curveTrack.ValueAt(2, TimelineChannel.PositionX) - originalPosition.X - 5) < 1e-5, "Move channel key");
        Check(curveTrack.OverrideCount == 2 && curveTrack.Progress(1, 0.5, TimelineChannel.PositionX) < 0.4f &&
            curveTrack.Progress(1, 0.5, TimelineChannel.FieldOfView) > 0.6f, "Independent lens and motion easing");
        if (Environment.GetEnvironmentVariable("TOY3D_TEST_OUTPUT") is { } screenshots)
        {
            var editor = ControlByTag<StackPanel>("Easing editor");
            using var bitmap = new Avalonia.Media.Imaging.RenderTargetBitmap(new((int)editor.Bounds.Width, (int)editor.Bounds.Height));
            bitmap.Render(editor);
            using var file = new FileStream(Path.Combine(screenshots, "Easing.png"), FileMode.CreateNew, FileAccess.Write);
            bitmap.Save(file, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
        }
        var expected = 2 + 3 * curveTrack.Progress(1, 0.5, TimelineChannel.PositionX);
        var expectedLens = 38 + 32 * curveTrack.Progress(1, 0.5, TimelineChannel.FieldOfView);
        Seek("1.5");
        Click("Preview timeline");
        await Refresh();
        Seek("1.5");
        await Frame(host.Frames);
        Check(Math.Abs(studio.World.Find<GameObject>(cameraId)!.Transform.Position.X - originalPosition.X - expected) < 1e-5,
            "Scrub the curved segment in a running scene");
        Check(Math.Abs(studio.World.Find<GameObject>(cameraId)!.Get<Camera>()!.FieldOfViewDegrees - expectedLens) < 1e-5,
            "Scrub lens independently");
        Click("Stop timeline");
        await Refresh();
        for (int i = 0; i < 7; i++) studio.Undo();
        await Refresh();
        var originalTrack = studio.World.Find<GameObject>(cameraId)!.Get<TimelineTrack>()!;
        Check(originalTrack.EasingAt(1) == null && originalTrack.OverrideCount == 0 &&
            originalTrack.ValueAt(2, TimelineChannel.PositionX) == originalPosition.X + 4, "Undo curve edits");
        Console.WriteLine("[Easing] Key and tangent drag, independent camera and lens curves, preview and undo");
        var actor = studio.World.Nodes.First(n => n.Get<AnimationPlayer>() != null);
        Guid actorId = actor.Id;
        studio.Select(actorId);
        await Refresh();
        async Task Insert(string asset, string at)
        {
            Seek(at);
            Click("Add timeline clip");
            var items = Panel().GetVisualDescendants().OfType<Button>().Single(b => b.Tag as string == "Add timeline clip").ContextMenu!;
            items.Items.OfType<MenuItem>().Single(i => i.Tag is Guid id && id == studio.Assets.Catalog[asset].Id)
                .RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            items.Close();
            await Refresh();
        }
        await Insert("Hover.anim", "0.3");
        await Insert("Chime.wav", "2.6");
        var media = actor.Get<TimelineTrack>()!;
        Check(media.ClipCount == 2 && media.ClipAt(1).Kind == AssetKind.Audio, "Insert media");
        var strip = Panel().GetVisualDescendants().OfType<Control>().Single(c => c.Tag as string == $"Timeline Animation {actorId}");
        Drag(strip, new(X(0.7), 12), new(X(0.9), 12));
        await Refresh();
        Check(Math.Abs(media.ClipAt(0).Start - 0.5) < 0.00001, "Drag animation strip");
        var length = window.GetVisualDescendants().OfType<TextBox>().Single(b => b.Tag as string == "Clip 0 Length");
        length.Text = "1.6";
        length.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
        await Refresh();
        Check(media.ClipAt(0).Length == 1.6, "Trim animation");
        Guid detailId = default;
        studio.Edit(world =>
        {
            var close = world.Add<Camera>(world.Create("Close-up"));
            close.Node.Transform.Local = world.Settings.MainCamera!.Node.Transform.Local;
            close.FieldOfViewDegrees = 36;
            detailId = close.Node.Id;
        });
        async Task Cut(Guid node, string at)
        {
            studio.Select(node);
            await Refresh();
            Seek(at);
            Click("Cut to camera");
            await Refresh();
        }
        await Cut(cameraId, "0");
        await Cut(detailId, "1");
        await Cut(cameraId, "3");
        var cuts = Panel().GetVisualDescendants().OfType<Control>().Single(c => c.Tag as string == "Camera cuts");
        Drag(cuts, new(X(1.2), 10), new(X(1.4), 10));
        await Refresh();
        var sequence = studio.World.Find<Timeline>(studio.TimelineId)!;
        Check(sequence.CutCount == 3 && Math.Abs(sequence.CutAt(1).Start - 1.2) < 0.001, "Retime a camera cut");
        Seek("1.5");
        Click("Preview timeline");
        await Refresh();
        Seek("1.5");
        await Frame(host.Frames);
        Check(studio.World.ActiveCamera?.Node.Id == detailId && studio.World.Settings.MainCamera?.Node.Id == cameraId,
            "Preview camera cut without replacing main camera");
        Check(Math.Abs(studio.World.Find<GameObject>(actorId)!.Get<AnimationPlayer>()!.Time - 1) < 0.0001, "Timeline animation clock");
        Check(host.Paused && studio.Document.Playing &&
            Math.Abs(studio.World.Find<GameObject>(cameraId)!.Transform.Position.X - originalPosition.X - 3) < 1e-5,
            "Scrub a camera track in isolated preview");
        if (Environment.GetEnvironmentVariable("TOY3D_TEST_OUTPUT") is { } directory)
        {
            var panel = Panel();
            var expanded = new Size(panel.Bounds.Width, Math.Max(208, panel.Bounds.Height));
            panel.Measure(expanded);
            panel.Arrange(new Rect(panel.Bounds.Position, expanded));
            var size = new PixelSize((int)panel.Bounds.Width, (int)panel.Bounds.Height);
            using var image = new Avalonia.Media.Imaging.RenderTargetBitmap(size);
            image.Render(panel);
            using var stream = new FileStream(Path.Combine(directory, "Timeline.png"), FileMode.CreateNew, FileAccess.Write);
            image.Save(stream, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
        }
        Click("Stop timeline");
        Check(!studio.Document.Playing && studio.World.Find<GameObject>(cameraId)!.Transform.Position.X == originalPosition.X + 8,
            "Return to original edit pose");
        for (int i = 0; i < 20; i++) studio.Undo();
        Check(studio.World.Nodes.All(n => n.Get<Timeline>() == null && n.Get<TimelineTrack>() == null), "Timeline cleanup");
        Console.WriteLine("[Timeline] Record, retime, delete, undo, insert sound and animation, trim, cut cameras, preview and scrub");
        await Refresh();
    }

    private async Task InspectGraph(StudioSession studio, bool frozen)
    {
        var history = studio.Profile;
        var panel = window.GetVisualDescendants().OfType<StudioProfiler>().Single();
        var graph = panel.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == "Graph");
        for (int i = 0; i < 15 && !graph.IsEnabled; i++) await Task.Delay(30);
        graph.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Dispatcher.UIThread.InvokeAsync(static () => { }, DispatcherPriority.Background);
        if (Application.Current?.ApplicationLifetime is not Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop)
            throw new InvalidOperationException("Expected a desktop application.");
        var dialog = desktop.Windows.OfType<RenderGraphWindow>().Single();
        try
        {
            var frame = history[history.Display];
            Check(!history.Recording && frame.PassCount > 0, "Inspect completed submission");
            var cameras = dialog.GetVisualDescendants().OfType<ComboBox>().Single();
            Check(cameras.Items.Count == frame.Graphs.Length, "Camera selector");
            for (int i = frame.Graphs.Length - 1; i >= 0; i--)
            {
                cameras.SelectedIndex = i;
                dialog.UpdateLayout();
                var trace = frame.Graphs[i];
                var passes = trace.Graph.Passes;
                Check(passes.Select(p => p.Name).SequenceEqual(trace.Timings.ToArray().Select(t => t.Name)), "Pass mapping");
                var buttons = dialog.GetVisualDescendants().OfType<Button>().Where(b => b.Tag is int).ToArray();
                Check(buttons.Length == passes.Count, "Pass list");
                int index = Enumerable.Range(0, passes.Count).MaxBy(j => passes[j].Dependencies.Count);
                buttons.Single(b => (int)b.Tag! == index).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                dialog.UpdateLayout();
                Check(dialog.Pass == index && passes[index].Dependencies.Count > 0, "Select pass");
                if (i == 0 && Environment.GetEnvironmentVariable("TOY3D_TEST_OUTPUT") is { } folder)
                {
                    var root = (Control)dialog.Content!;
                    using var image = new Avalonia.Media.Imaging.RenderTargetBitmap(new((int)root.Bounds.Width, (int)root.Bounds.Height));
                    image.Render(root);
                    string path = Path.Combine(folder, frozen ? "RenderGraph.png" : "Composite.png");
                    using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
                    image.Save(stream, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
                }
                int upstream = passes[index].Dependencies[0];
                dialog.GetVisualDescendants().OfType<Button>().Single(b => b.Tag as string == $"Dependency {upstream}")
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(dialog.Pass == upstream, "Follow pass dependency");
                buttons[0].RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Right });
                Check(dialog.Pass == upstream + 1, $"Step forward from {upstream}, got {dialog.Pass}");
                var grid = dialog.GetVisualDescendants().OfType<Control>().Single(c => c.Tag as string == "Lifetimes");
                dialog.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Left });
                Check(dialog.Pass == upstream, "Step back");
                var scroll = grid.GetVisualAncestors().OfType<ScrollViewer>().First();
                scroll.Offset = default;
                dialog.UpdateLayout();
                Drag(grid, new(215, 12), new(215, 12));
                Check(dialog.Pass == 0, "Select lifetime column");
                if (i == 0 && frozen)
                {
                    dialog.Width = 875;
                    await Task.Delay(100);
                    dialog.UpdateLayout();
                    buttons.Single(b => (int)b.Tag! == passes.Count - 1).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    dialog.UpdateLayout();
                    Check(dialog.Pass == passes.Count - 1 && scroll.Offset.X > 0, "Scroll to final pass");
                    scroll.Offset = new(scroll.Offset.X, 150);
                    dialog.UpdateLayout();
                    Check(scroll.Offset.Y > 0, "Scroll to more resource accesses");
                    if (Environment.GetEnvironmentVariable("TOY3D_TEST_OUTPUT") is { } output)
                    {
                        var root = (Control)dialog.Content!;
                        using var image = new Avalonia.Media.Imaging.RenderTargetBitmap(new((int)root.Bounds.Width, (int)root.Bounds.Height));
                        image.Render(root);
                        using var stream = new FileStream(Path.Combine(output, "Pinned.png"), FileMode.CreateNew, FileAccess.Write);
                        image.Save(stream, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
                    }
                }
            }
            Console.WriteLine($"[Graph] Frame {frame.Id}, {frame.Graphs.Length} graphs, {frame.Graphs.Sum(g => g.Timings.Length)} passes");
        }
        finally { dialog.Close(); }
        await Dispatcher.UIThread.InvokeAsync(static () => { }, DispatcherPriority.Background);
        Check((history.Selected >= 0) == frozen, "Restore profiler selection");
    }

    private async Task VerifyProfile(StudioSession studio)
    {
        var history = studio.Profile;
        for (int i = 0; i < 100 && history.Count < 12; i++) await Task.Delay(25);
        Check(history.Recording && history.Count >= 4 && history.Display >= 0, "Profiler capture");
        var panel = window.GetVisualDescendants().OfType<StudioProfiler>().Single();
        var buttons = panel.GetVisualDescendants().OfType<Button>().ToArray();
        void Click(string label) => buttons.Single(b => b.Content as string == label).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Click("Freeze");
        int count = history.Count;
        await Frame(host.Frames);
        Check(!history.Recording && history.Count == count, "Freeze frame history");
        var sample = history[history.Display];
        Check(sample.PassCount > 0 && sample.Draws > 0 && sample.Cpu > 0 && sample.Bodies > 0, "Profiler data");
        CheckPassTable(sample);
        long revision = history.Revision;
        history.Select(history.Display);
        Check(history.Revision == revision, "Repeated selection keeps the rendered frame");
        var frozen = history.Capture();
        using var bytes = new MemoryStream();
        frozen.Write(bytes);
        bytes.Position = 0;
        using var capture = System.Text.Json.JsonDocument.Parse(bytes);
        Check(capture.RootElement.GetArrayLength() == count &&
            capture.RootElement[history.Display].GetProperty("passes").GetArrayLength() == sample.PassCount, "JSON export");
        var row = capture.RootElement[history.Display];
        Check(sample.InstanceQueueBytes > 0 && row.GetProperty("instanceQueueBytes").GetInt64() == sample.InstanceQueueBytes,
            "Frozen draw queue capacity");
        var physics = row.GetProperty("physics");
        Check(sample.Physics.Step > 0 && sample.Physics.TotalMilliseconds > 0 &&
            physics.GetProperty("Step").GetInt64() == sample.Physics.Step &&
            physics.GetProperty("Actors").GetInt32() == sample.Physics.Actors &&
            physics.GetProperty("TotalMilliseconds").GetDouble() == sample.Physics.TotalMilliseconds,
            "Frozen PhysX step timings");
        var audio = row.GetProperty("audio");
        Check(row.GetProperty("voices").GetInt32() == sample.Audio.Voices &&
            audio.GetProperty("Voices").GetInt32() == sample.Audio.Voices &&
            audio.GetProperty("StreamBufferBytes").GetInt64() == sample.Audio.StreamBufferBytes &&
            audio.GetProperty("StarvedVoiceFrames").GetInt64() == sample.Audio.StarvedVoiceFrames,
            "Frozen mixer totals");
        Check(row.GetProperty("network").ValueKind == System.Text.Json.JsonValueKind.Null, "Offline frame");
        Click("Stats");
        await Frame(host.Frames);
        bool Visible(string title) => panel.GetVisualDescendants().OfType<TextBlock>().Any(b => b.IsEffectivelyVisible && b.Text == title);
        void CheckCounterText()
        {
            var values = panel.GetVisualDescendants().OfType<TextBlock>().Where(b => b.IsEffectivelyVisible);
            foreach (var text in values)
                Check(!text.TextLayout.TextLines.Any(line => line.HasCollapsed), $"Profiler text clipped '{text.Text}'");
        }
        CheckCounterText();
        Check(Visible("Memory") && Visible("Scene") && Visible("PhysX") && Visible($"#{sample.Physics.Step}") &&
            Visible("Audio mixer") && !Visible("Network"), "Frame counters");
        if (Environment.GetEnvironmentVariable("TOY3D_TEST_OUTPUT") is { } statsDirectory)
        {
            var resolution = new PixelSize((int)panel.Bounds.Width, (int)panel.Bounds.Height);
            using var snapshot = new Avalonia.Media.Imaging.RenderTargetBitmap(resolution);
            snapshot.Render(panel);
            using var stream = new FileStream(Path.Combine(statsDirectory, "FrameStats.png"), FileMode.CreateNew, FileAccess.Write);
            snapshot.Save(stream, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
        }
        Click("Chart");
        Check(!Visible("Audio mixer") && history[history.Display] == sample, "Chart keeps frozen selection");
        var usage = sample.Allocator;
        Check(usage.AllocationCount > 0 && usage.BlockCount > 0 && usage.AllocationBytes > 0 &&
            usage.BlockBytes >= usage.AllocationBytes, "Allocator telemetry");
        var memory = capture.RootElement[history.Display].GetProperty("allocator");
        Check(memory.GetProperty("AllocationCount").GetUInt32() == usage.AllocationCount &&
            memory.GetProperty("BlockCount").GetUInt32() == usage.BlockCount &&
            memory.GetProperty("AllocationBytes").GetUInt64() == usage.AllocationBytes &&
            memory.GetProperty("BlockBytes").GetUInt64() == usage.BlockBytes, "Exported allocator totals");
        Console.WriteLine($"[VMA] Editor frame {sample.Id}, {usage.AllocationCount} allocations, {usage.AllocationBytes} B, " +
            $"{usage.BlockCount} blocks, {usage.BlockBytes} B reserved");
        var graphs = capture.RootElement.EnumerateArray().SelectMany(f => f.GetProperty("graphs").EnumerateArray()).ToArray();
        var plans = graphs.Where(g => g.GetProperty("layout").ValueKind == System.Text.Json.JsonValueKind.Object)
            .ToDictionary(g => g.GetProperty("id").GetInt32(), g => g.GetProperty("layout"));
        Check(plans.Count > 0 && plans.Count < graphs.Length && graphs.All(g => plans.ContainsKey(g.GetProperty("id").GetInt32())),
            "Layout sharing in exported frame trace");
        foreach (var plan in plans.Values)
            Check(plan.GetProperty("Passes").EnumerateArray().All(p => p.GetProperty("Uses").GetArrayLength() > 0), "Resource access export");
        await InspectGraph(studio, true);
        Console.WriteLine($"[Profile] {count} frames, {sample.PassCount} passes, {sample.Gpu:F2} ms GPU, {sample.Allocated} B");
        if (Environment.GetEnvironmentVariable("TOY3D_TEST_OUTPUT") is { } directory)
        {
            var size = new PixelSize((int)panel.Bounds.Width, (int)panel.Bounds.Height);
            using var image = new Avalonia.Media.Imaging.RenderTargetBitmap(size);
            image.Render(panel);
            using var stream = new FileStream(Path.Combine(directory, "Profiler.png"), FileMode.CreateNew, FileAccess.Write);
            image.Save(stream, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
        }
        Click("Resume");
        await Frame(host.Frames);
        Check(history.Recording, "Resume capture");
        if (Environment.GetEnvironmentVariable("TOY3D_TEST_OUTPUT") is { } folder)
            await InspectStacks(panel, folder);
        // Add transient effects only in the preview world. GPU stats may include
        // multiple views, while the CPU pool is counted once per emitter.
        var world = studio.World;
        var glow = world.CreateMaterial("Profiler particle");
        var cpu = world.Add<ParticleEmitter>(world.CreateMesh(Primitive.Cube, glow));
        var gpu = world.Add<ParticleEmitter>(world.CreateMesh(Primitive.Cube, glow));
        gpu.Simulation = ParticleSimulation.Gpu;
        cpu.SetGraph(ParticleGraph.Vortex());
        foreach (var effect in new[] { cpu, gpu })
        {
            effect.Rate = 0;
            effect.Burst = 149;
            effect.Lifetime = 90;
        }
        for (int i = 0; i < 24 && (history.Display < 0 || history[history.Display].GpuParticles.Slots < 149 ||
            history[history.Display].CpuParticles.Live < 149); i++) await Frame(host.Frames);
        Click("Freeze");
        var effects = history[history.Display];
        Check(cpu.Live.Length == 149 && gpu.GpuSlots == 149 && effects.CpuParticles.Live >= 149 &&
            effects.CpuParticles.GraphBytes >= cpu.GraphParticleBytes && effects.CpuParticles.ReservedBytes >= cpu.CpuParticleBytes &&
            effects.GpuParticles is { Slots: >= 149, Dispatches: >= 2, DeviceBytes: >= 69696 }, "Particle frame counters");
        using var effectBytes = new MemoryStream();
        history.Capture().Write(effectBytes);
        effectBytes.Position = 0;
        using var effectFrame = System.Text.Json.JsonDocument.Parse(effectBytes);
        var effectRow = effectFrame.RootElement[history.Display];
        Check(effectRow.GetProperty("cpuParticles").GetProperty("ReservedBytes").GetInt64() == effects.CpuParticles.ReservedBytes &&
            effectRow.GetProperty("gpuParticles").GetProperty("DeviceBytes").GetUInt64() == effects.GpuParticles.DeviceBytes &&
            effectRow.GetProperty("gpuParticles").GetProperty("Slots").GetInt32() == effects.GpuParticles.Slots,
            "Frozen particle export");
        Click("Stats");
        await Frame(host.Frames);
        Check(Visible("Particles"), "Particle stats group");
        CheckCounterText();
        Console.WriteLine($"[Profile] {effects.CpuParticles.Live} CPU live, {effects.CpuParticles.ReservedBytes} B pool, " +
            $"{effects.GpuParticles.Slots} GPU slots, {effects.GpuParticles.DeviceBytes} B device");
        if (Environment.GetEnvironmentVariable("TOY3D_TEST_OUTPUT") is { } particleDir)
        {
            var size = new PixelSize((int)panel.Bounds.Width, (int)panel.Bounds.Height);
            using var image = new Avalonia.Media.Imaging.RenderTargetBitmap(size);
            image.Render(panel);
            using var stream = new FileStream(Path.Combine(particleDir, "ParticleStats.png"), FileMode.CreateNew, FileAccess.Write);
            image.Save(stream, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
        }
        Click("Chart");
        Click("Resume");
        Click("Clear");
        Check(history.Count == 0, "Clear profiler");
        if (Environment.GetEnvironmentVariable("TOY3D_TEST_OUTPUT") is { } destination)
        {
            // Simulate overwriting a recycled slot after the file picker was opened.
            Array.Clear(sample.Passes);
            Array.Clear(sample.Graphs);
            string file = Path.Combine(destination, "Frames.json");
            await frozen.SaveAsync(file, overwrite: false);
            var saved = await File.ReadAllBytesAsync(file);
            Check(bytes.GetBuffer().AsSpan(0, (int)bytes.Length).SequenceEqual(saved), "Stable background frame export");
            bool rejected = false;
            try { await history.Capture().SaveAsync(file, overwrite: false); }
            catch (IOException) { rejected = true; }
            var unchanged = await File.ReadAllBytesAsync(file);
            Check(rejected && saved.AsSpan().SequenceEqual(unchanged), "Preserve existing profile");
        }
        host.DockFactory.SetActiveDockable(host.DockFactory.Console);
        await Frame(host.Frames);
        Check(!history.Visible, "Inactive profiler");
    }

    private static void CheckPassTable(FrameHistory.Sample sample)
    {
        var table = new PassTable();
        var passes = sample.Passes.AsSpan(0, sample.PassCount).ToArray();
        string Reference() => string.Join("\n", passes.OrderByDescending(p => p.GpuMilliseconds ?? p.CpuMilliseconds)
            .Select(p => $"{(p.Name.Length > 17 ? p.Name[..16] + "…" : p.Name),-17}{p.CpuMilliseconds,8:F3}" +
                $"{(p.GpuMilliseconds?.ToString("F3") ?? "—"),8}{p.ThreadAllocatedBytes / 1024.0,8:F1}"));
        string expected = Reference();
        Check(table.Format(passes) == expected, "Preserve sorted profiler timing text");
        Check(table.Format([]) == "No pass timestamps", "Clear empty timings");
        var ties = table.Format([new("Before", 1, null), new("After", 5, 1), new("Longest pass label", 3, 2)]);
        Check(ties.StartsWith("Longest pass lab…") && ties.IndexOf("Before") < ties.IndexOf("After") && ties.Contains('—'),
            "GPU precedence, stable ties, truncation and missing timestamps");
        Check(!table.Format([new("123456789012345🌊xyz", 0, null)]).Any(char.IsSurrogate),
            "Truncate without splitting a surrogate pair");
        const int count = 128;
        for (int i = 0; i < 8; i++) _ = table.Format(passes);
        long start = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < count; i++) _ = Reference();
        long bytes = GC.GetAllocatedBytesForCurrentThread() - start;
        start = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < count; i++) _ = table.Format(passes);
        long actual = GC.GetAllocatedBytesForCurrentThread() - start;
        Console.WriteLine($"[Pass table] {passes.Length} passes, {count} updates, {bytes} B reference, {actual} B formatted");
        Check(actual < bytes && actual <= count * (expected.Length * sizeof(char) + 128), "Bound timing display allocations");
        Check(sample.Passes.AsSpan(0, sample.PassCount).SequenceEqual(passes), "Keep capture order");
    }

    private async Task InspectStacks(StudioProfiler panel, string folder)
    {
        if (Application.Current?.ApplicationLifetime is not Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop)
            throw new InvalidOperationException("Expected a desktop application.");
        var start = panel.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == "Stacks");
        long before = host.Frames;
        start.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(start.Content as string == "Cancel", "Managed sampler started");
        FlameGraphWindow? viewer = null;
        for (int i = 0; i < 320 && viewer == null; i++)
        {
            await Task.Delay(50);
            viewer = desktop.Windows.OfType<FlameGraphWindow>().SingleOrDefault();
            if (viewer == null && start.Content as string == "Stacks") break;
        }
        if (viewer == null) throw new InvalidOperationException("Stack capture window did not open.");
        try
        {
            viewer.UpdateLayout();
            var profile = viewer.Profile;
            var root = profile.Root;
            const Diagnostics.StackMetric cpu = Diagnostics.StackMetric.Managed;
            const Diagnostics.StackMetric allocation = Diagnostics.StackMetric.AllocatedBytes;
            Check(host.Frames > before + 2 && root.Total(cpu) > 0 && root.Total(allocation) > 0, "Sample while playing");
            Check(profile.Nodes.Any(n => n.Name.Contains("Toy3D.") && n.Total(cpu) > 0), "Resolve engine symbols");
            string stacks = Path.Combine(folder, "Stacks.json");
            await viewer.ExportAsync(stacks, overwrite: false);
            using var input = File.OpenRead(stacks);
            using var json = await System.Text.Json.JsonDocument.ParseAsync(input);
            Check(json.RootElement.GetProperty("nodes").GetArrayLength() == profile.Nodes.Count, "Export managed stacks");
            T Find<T>(string tag) where T : Control => viewer.GetVisualDescendants().OfType<T>().Single(c => c.Tag as string == tag);
            void Save(string name)
            {
                viewer.UpdateLayout();
                var content = (Control)viewer.Content!;
                using var image = new Avalonia.Media.Imaging.RenderTargetBitmap(new((int)content.Bounds.Width, (int)content.Bounds.Height));
                image.Render(content);
                using var stream = new FileStream(Path.Combine(folder, name + ".png"), FileMode.CreateNew, FileAccess.Write);
                image.Save(stream, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
            }
            Save("Flame");
            var threads = Find<ComboBox>("Stack thread");
            threads.SelectedIndex = 0;
            Check(viewer.FocusNode == root && threads.ItemCount > 1, "All thread view");
            var search = Find<TextBox>("Stack search");
            search.Text = "Toy3D.";
            await Dispatcher.UIThread.InvokeAsync(static () => { }, DispatcherPriority.Background);
            var sites = viewer.GetVisualDescendants().OfType<Button>().Where(b => b.Tag is Diagnostics.StackNode).ToArray();
            Check(sites.Length != 0 && sites.All(b => ((Diagnostics.StackNode)b.Tag!).Name.Contains("Toy3D.", StringComparison.OrdinalIgnoreCase)),
                "Filter functions");
            sites[0].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(viewer.FocusNode != root, "Zoom into sampled call path");
            search.Text = "";
            var metric = Find<ComboBox>("Stack metric");
            metric.SelectedIndex = 1;
            Check(viewer.FocusNode == root && viewer.FocusNode.Total(Diagnostics.StackMetric.External) > 0, "External stack samples");
            metric.SelectedIndex = 2;
            Check(Find<Control>("Flame graph") != null && viewer.FocusNode.Total(allocation) > 0, "Allocation graph");
            Save("Allocations");
            Console.WriteLine($"[Stacks] {host.Frames - before} rendered frames, {profile.Nodes.Count} nodes, " +
                $"{root.Total(cpu)} managed samples, {root.Total(allocation)} B allocation ticks, {profile.LostEvents} lost");
        }
        finally { viewer.Close(); }
        await Dispatcher.UIThread.InvokeAsync(static () => { }, DispatcherPriority.Background);
        Check(start.Content as string == "Stacks", "Capture button restored");
    }

    private async Task ParticleTools(StudioSession studio, StudioInspector inspector)
    {
        studio.Create("Empty");
        var id = studio.Document.Selected.Single().Id;
        studio.Edit(world =>
        {
            var node = world.Find<GameObject>(id)!;
            world.Add<MeshFilter>(node);
            world.Add<MeshRenderer>(node).Material = world.CreateMaterial("Particles");
            var emitter = world.Add<ParticleEmitter>(node);
            emitter.Simulation = ParticleSimulation.Gpu;
            emitter.Rate = 460;
            emitter.Burst = 72;
            emitter.Spread = 0.12f;
            emitter.StartSize = emitter.EndSize = 0.052f;
            emitter.StartColor = emitter.EndColor = new(0.32f, 0.33f, 0.7f, 1);
            emitter.Acceleration = new(0, -0.5f, 0);
            emitter.LaunchVelocity = new(0, 1.4f, 0);
            emitter.Capacity = 1024;
        });
        await Dispatcher.UIThread.InvokeAsync(static () => { }, DispatcherPriority.Background);
        window.UpdateLayout();
        inspector.GetVisualDescendants().OfType<Button>().Single(b => b.Tag as string == "Particle graph")
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Dispatcher.UIThread.InvokeAsync(static () => { }, DispatcherPriority.Background);
        if (Application.Current?.ApplicationLifetime is not Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop)
            throw new InvalidOperationException("Expected a desktop application.");
        var dialog = desktop.Windows.OfType<ParticleGraphWindow>().Single();
        try
        {
            dialog.UpdateLayout();
            var canvas = dialog.GetVisualDescendants().OfType<ParticleGraphCanvas>().Single();
            var preview = dialog.GetVisualDescendants().OfType<ParticlePreview>().Single();
            void Click(string text) => dialog.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == text)
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Click("Pause");
            canvas.Fit();
            Check(preview.Live > 0 && preview.Paused && preview.Spawn == 6 && preview.UpdateCount == 7, "Particle preview");
            var initial = dialog.Nodes;
            Drag(canvas, canvas.Screen(new(25, 181)), canvas.Screen(new(42, 197)));
            Check(dialog.Nodes[1].X > initial[1].X, "Drag a particle node");
            Click("Undo");
            Check(initial == dialog.Nodes, "Undo node move");
            Drag(canvas, canvas.Screen(new(159, 356)), canvas.Screen(new(222, 456)));
            Check(dialog.Nodes[9].B == 7, "Connect particle input");
            var wired = dialog.Nodes;
            Drag(canvas, canvas.Screen(new(381, 432)), canvas.Screen(new(222, 432)));
            Check(dialog.Nodes == wired, "Reject cyclic particle graph");
            Click("Undo");
            Check(dialog.Nodes == initial, "Undo wiring");
            dialog.SelectNode(7);
            dialog.UpdateLayout();
            var box = dialog.GetVisualDescendants().OfType<TextBox>().Single(b => b.Tag as string == "Particle constant 0");
            box.Text = "0.24";
            box.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
            Check(dialog.Nodes[6].Value.X == 0.24f, "Particle parameter");
            dialog.UpdateLayout();
            if (Environment.GetEnvironmentVariable("TOY3D_TEST_OUTPUT") is { } folder)
            {
                var root = (Control)dialog.Content!;
                using var image = new Avalonia.Media.Imaging.RenderTargetBitmap(new((int)root.Bounds.Width, (int)root.Bounds.Height));
                image.Render(root);
                using var file = new FileStream(Path.Combine(folder, "ParticleGraph.png"), FileMode.CreateNew, FileAccess.Write);
                image.Save(file, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
            }
            dialog.GetVisualDescendants().OfType<Button>().Single(b => b.Tag as string == "Apply particle graph")
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(!dialog.IsVisible && studio.World.Find<GameObject>(id)!.Get<ParticleEmitter>()!.GetGraph().SequenceEqual(dialog.Nodes),
                "Apply particle graph");
        }
        finally { if (dialog.IsVisible) dialog.Close(); }
        host.TogglePreview();
        studio.SetGame(false);
        studio.Select(id);
        await Frame(host.Frames, "visible");
        await Dispatcher.UIThread.InvokeAsync(static () => { }, DispatcherPriority.Background);
        var live = studio.World.Find<GameObject>(id)!.Get<ParticleEmitter>()!;
        Check(live.UsesGpu && live.Live.IsEmpty && live.UpdateInstructions == 7 && live.GraphParticleBytes == 0, "GPU particle graph");
        inspector.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == "Emit particles")
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Frame(host.Frames);
        Check(inspector.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text?.Contains("particle slots") == true),
            "GPU capacity in Live simulation");
        host.TogglePreview();
        await Frame(host.Frames);
        studio.Undo();
        Check(studio.World.Find<GameObject>(id)!.Get<ParticleEmitter>()!.NodeCount == 0, "Undo graph as one scene edit");
        studio.Undo();
        studio.Undo();
        Console.WriteLine("[Particle graph] Simulate, move, wire, reject cycle, edit, apply, play and undo");
    }

    private async Task PhysicsPreview(StudioSession studio, StudioInspector inspector)
    {
        var original = studio.World.Serialize();
        Check(!studio.World.Physics.Loaded, "Edit mode initialized PhysX");
        studio.Create("Sphere");
        await Dispatcher.UIThread.InvokeAsync(static () => { }, DispatcherPriority.Background);
        var menu = inspector.GetVisualDescendants().OfType<Button>().Where(b => b.ContextMenu != null)
            .SelectMany(b => b.ContextMenu!.Items.OfType<MenuItem>()).ToArray();
        Check(menu.Any(i => i.Header as string == "Collider"), "Collider menu");
        menu.Single(i => i.Header as string == "Rigid Body").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        var test = studio.Document.Selected.Single();
        Check(test.Get<RigidBody>() != null && test.Get<Collider>()?.Shape == ColliderShape.Sphere, "Sphere body");
        await Dispatcher.UIThread.InvokeAsync(static () => { }, DispatcherPriority.Background);
        var labels = inspector.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToArray();
        Check(labels.Contains("Mass") && labels.Contains("Radius") && labels.Contains("Restitution"), "Physics properties");
        studio.Undo();
        studio.Undo();
        foreach (var (kind, name) in new[] { ("Empty", "Cloth"), ("Cube", "Breakable") })
        {
            studio.Create(kind);
            await Dispatcher.UIThread.InvokeAsync(static () => { }, DispatcherPriority.Background);
            var option = inspector.GetVisualDescendants().OfType<Button>().Where(b => b.ContextMenu != null)
                .SelectMany(b => b.ContextMenu!.Items.OfType<MenuItem>()).Single(m => m.Header as string == name);
            option.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            var node = studio.Document.Selected.Single();
            Check(node.Get<MeshRenderer>()?.Material != null && (kind == "Empty"
                ? node.Get<Cloth>() != null && node.Get<MeshFilter>()?.Shape == Primitive.Quad
                : node.Get<Breakable>() != null && node.Get<Collider>()?.Shape == ColliderShape.Box), name);
            studio.Undo();
            studio.Undo();
        }
        Check(original.SequenceEqual(studio.World.Serialize()), "Undo physics edits");
        await ParticleTools(studio, inspector);
        Check(original.SequenceEqual(studio.World.Serialize()), "Undo particle edits");
        studio.Create("Empty");
        var root = studio.Document.Selected.Single().Id;
        foreach (string name in new[] { "Full Body IK", "IK Joint", "IK Goal" })
        {
            await Dispatcher.UIThread.InvokeAsync(static () => { }, DispatcherPriority.Background);
            window.UpdateLayout();
            var items = inspector.GetVisualDescendants().OfType<Button>().Where(b => b.ContextMenu != null)
                .SelectMany(b => b.ContextMenu!.Items.OfType<MenuItem>()).ToArray();
            var option = items.SingleOrDefault(m => m.Header as string == name)
                ?? throw new InvalidOperationException($"Missing {name} in {string.Join(", ", items.Select(m => m.Header))}");
            option.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        }
        await Dispatcher.UIThread.InvokeAsync(static () => { }, DispatcherPriority.Background);
        window.UpdateLayout();
        var createTarget = inspector.GetVisualDescendants().OfType<Button>().Single(b => b.Content is StackPanel row &&
            row.Children.OfType<TextBlock>().Any(t => t.Text == "Create IK target"));
        createTarget.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        studio.Edit(world =>
        {
            var node = world.Find<GameObject>(root)!;
            var marker = node.Get<IKGoal>()!.Target!;
            Check(marker.Parent == null && marker.World.Translation == node.World.Translation, "IK target transform");
            marker.Transform.Position += Vector3.UnitX;
            node.Get<FullBodyIK>()!.MaxRootShift = 0.3f;
        });
        host.TogglePreview();
        host.TogglePause();
        host.Step();
        await Frame(host.Frames);
        var rig = studio.World.Find<GameObject>(root)!.Get<FullBodyIK>()!;
        Check(rig.ActiveGoals == 1 && Math.Abs(rig.RootShift.X - 0.3f) < 0.001f, "IK preview");
        host.TogglePreview();
        await Frame(host.Frames);
        for (int i = 0; i < 6; i++) studio.Undo();
        Check(original.SequenceEqual(studio.World.Serialize()), "Undo IK setup");
        Console.WriteLine("[Body IK] Create rig, joint and goal, place external marker, run and undo");

        var id = studio.World.Nodes.Single(n => n.Name == "Striker").Id;
        var start = studio.World.Find<GameObject>(id)!.Transform.Position;
        host.TogglePreview();
        host.TogglePause();
        Check(studio.Document.Paused && studio.World.Physics.ActorCount == 27, "Pause PhysX");
        var playing = studio.World;
        var ball = playing.Find<GameObject>(id)!;
        studio.Document.Tick(1);
        Check(ball.Transform.Position == start && playing.Physics.Steps == 0, "Pause moved the ball");
        long pausedFrame = host.Frames;
        host.Step();
        await Frame(pausedFrame);
        Check(playing.Physics.Steps == 1 && ball.Transform.Position.Z < start.Z, "Single physics step");
        host.TogglePause();
        for (int i = 0; i < 150 && playing.Physics.Steps < 45; i++) await Task.Delay(20);
        Check(playing.Physics.Steps >= 45 && ball.Transform.Position.Z < 2, "Play physics");
        host.TogglePreview();
        await Frame(host.Frames);
        Check(!playing.Physics.Loaded && original.SequenceEqual(studio.World.Serialize()), "Restore physics scene");
        Check(host.Error == null && host.Messages.All(m => m.Level != LogLevel.Error), "Physics editor log");
        Console.WriteLine($"[PhysX smoke] Inspector, undo, play, pause, step, restore · {playing.Physics.Steps} steps");
    }

    private async Task CoastPreview(StudioSession studio)
    {
        IEnumerable<T> Inspector<T>() => window.GetVisualDescendants().OfType<StudioInspector>()
            .SelectMany(view => view.GetVisualDescendants().OfType<T>());
        async Task Ready(Func<bool> visible, string name)
        {
            for (int i = 0; i < 100; i++)
            {
                if (host.Error != null) throw new InvalidOperationException(host.Error);
                if (visible()) return;
                await Task.Delay(30);
            }
            throw new TimeoutException($"Inspector did not show {name}.");
        }
        var original = studio.World.Serialize();
        Coast Landscape() => studio.World.Nodes.Select(n => n.Get<Coast>()).Single(c => c != null)!;
        studio.Select(Landscape().Node.Id);
        await Ready(() => Inspector<ComboBox>().Any(x => x.Tag as string == "Rendering groups"), "Rendering groups");
        ComboBox Groups() => Inspector<ComboBox>().Single(x => x.Tag as string == "Rendering groups");
        var seen = new HashSet<RenderFeature>();
        int count = Groups().ItemCount;
        for (int i = 0; i < count; i++)
        {
            Groups().SelectedIndex = i;
            await Ready(() => Inspector<CheckBox>().Any(b => b.Tag is RenderFeature f && !seen.Contains(f)), $"rendering group {i}");
            var controls = Inspector<Button>().Where(b => b.Tag is RenderFeature).ToArray();
            var toggles = controls.OfType<CheckBox>().Select(b => (RenderFeature)b.Tag!).ToArray();
            var diagnostics = controls.Where(b => b is not CheckBox).Select(b => (RenderFeature)b.Tag!).ToArray();
            Check(toggles.Length > 0 && toggles.SequenceEqual(diagnostics) && toggles.All(seen.Add), $"Rendering group {i}");
        }
        Check(seen.SetEquals(Enum.GetValues<RenderFeature>().Where(f => f != RenderFeature.None)), "Missing render controls");
        Console.WriteLine($"[Coast controls] {count} groups · {seen.Count} switches and diagnostics");
        var outline = Inspector<CheckBox>().Single(b => b.Tag is RenderFeature.Outline);
        CoastFilm Film() => studio.World.Nodes.Select(n => n.Get<CoastFilm>()).Single(c => c != null)!;
        Check(outline.IsChecked == (Film().Outline > 0 && Landscape().IsEnabled(RenderFeature.Outline)), "Outline initial state");
        if (Film().Outline == 0)
        {
            outline.IsChecked = true;
            await Frame(host.Frames);
            Check(Film().Outline > 0 && Landscape().IsEnabled(RenderFeature.Outline), "Enable zero-strength outline");
            studio.Undo();
            await Task.Delay(100);
            Check(original.SequenceEqual(studio.World.Serialize()), "Undo outline settings");
        }
        Groups().SelectedIndex = 0;
        await Ready(() => Inspector<CheckBox>().Any(b => b.Tag is RenderFeature.HiZ), "Hi-Z control");
        var debug = Inspector<Button>().Single(b => b.Tag is RenderFeature.HiZ && b is not CheckBox);
        debug.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(Landscape().DebugFeature == RenderFeature.HiZ, "Hi-Z diagnostic selection");
        // A frame submitted before the click may finish presenting while the new view is queued.
        await Frame(host.Frames, "HiZ");
        Check(Landscape().DebugFeature == RenderFeature.HiZ && host.Metrics.Contains("HiZ"), "Hi-Z diagnostic");
        await Task.Delay(150);
        var toggle = Inspector<CheckBox>().Single(b => b.Tag is RenderFeature.HiZ);
        toggle.IsChecked = false;
        await Frame(host.Frames);
        Check(!Landscape().IsEnabled(RenderFeature.HiZ), "Independent Hi-Z switch");
        studio.Undo();
        Check(Landscape().IsEnabled(RenderFeature.HiZ) && Landscape().DebugFeature == RenderFeature.HiZ, "Undo Hi-Z switch");
        studio.Undo();
        Check(original.SequenceEqual(studio.World.Serialize()), "Undo debug selection");
        var node = studio.World.Nodes.Single(n => n.Get<CoastFilm>() != null);
        studio.Select(node.Id);
        await Ready(() => Inspector<ComboBox>().Any(box => box.ItemsSource is string[] choices &&
            choices.SequenceEqual(Enum.GetNames<Reconstruction>())), "reconstruction options");
        var previous = host.Resolution;
        window.Width += 11;
        window.Height += 7;
        await Frame(host.Frames + 6);
        Check(host.Resolution != previous, "Resized the coast G-buffer");
        studio.Edit(world => world.Nodes.Single(n => n.Get<CoastFilm>() != null)
            .Get<CoastFilm>()!.Reconstruction = Reconstruction.TAAU);
        await Frame(host.Frames + 7);
        Check(host.Metrics.Contains("TAAU", StringComparison.Ordinal), "TAAU switch");
        studio.Undo();
        studio.SetGame(false);
        studio.Navigate(8, -4, false);
        await Frame(host.Frames + 8);
        host.TogglePreview();
        await Frame(host.Frames + 16);
        Check(studio.Game && studio.Document.Playing, "Play outdoor scene");
        host.TogglePause();
        host.Step();
        host.TogglePreview();
        Check(!studio.Game && original.SequenceEqual(studio.World.Serialize()), "Restore coast after Play");
        studio.SetGame(true);
        await Frame(host.Frames + 4);
        Check(host.Error == null && host.Messages.All(m => m.Level != LogLevel.Error), "No coast renderer errors");
        Console.WriteLine($"[Coast smoke] {host.Frames} frames · {host.Resolution} · {host.Metrics}");
    }

    private async Task TracePreview(StudioSession studio)
    {
        Check(studio.Game, "Game view");
        if (studio.World.Settings.MainCamera is { AspectRatio: > 0 } main)
            Check(studio.Frame.Camera == main.View(main.AspectRatio), "Reference framing");
        double width = window.Width, height = window.Height;
        var original = studio.World.Serialize();
        await Accumulate();
        foreach (int delta in new[] { 1, 16, 37, 0 })
        {
            string previous = host.Resolution;
            window.Width = width + delta;
            window.Height = height + delta;
            await Accumulate();
            Check(previous != host.Resolution, "Resized the external image");
        }
        studio.SetGame(false);
        studio.Navigate(12, -4, false);
        await Accumulate();
        host.TogglePreview();
        await Accumulate();
        host.TogglePreview();
        Check(!studio.Game && !studio.Document.Playing && original.SequenceEqual(studio.World.Serialize()), "Restore RT scene");
        studio.SetGame(true);
        await Accumulate();
        host.Log($"RT smoke passed  ·  {host.Frames} frames  ·  {host.Metrics}", LogLevel.Ready);

        async Task Accumulate()
        {
            await Frame(host.Frames + 32);
            Check(host.Error == null && host.Messages.All(m => m.Level != LogLevel.Error), "No device loss or recovery");
            Check(host.Metrics.Contains("spp", StringComparison.Ordinal), "Progressive ray tracing");
            Console.WriteLine($"[RT smoke] {host.Resolution} · {host.Metrics}");
        }
    }

    private async Task Controls(StudioSession studio, StudioInspector inspector)
    {
        var overlay = window.GetVisualDescendants().OfType<StudioOverlay>().Single(c => c.IsHitTestVisible);
        var hierarchy = window.GetVisualDescendants().OfType<StudioHierarchy>().Single();
        var cubeId = studio.World.Nodes.First(n => n.Get<MeshFilter>()?.Shape == Primitive.Cube).Id;
        studio.Select(cubeId);
        await Task.Delay(150);
        var before = studio.World.Serialize();
        var selected = studio.Document.Selected.Single();
        var initial = selected.Transform.Position;
        host.Nudge(0.5m, 0, 45);
        Check(selected.Transform.Position.X == initial.X + 0.5f, "Editor tool target");
        host.ResetTransform();
        Check(selected.Transform.Position == Vector3.Zero, "Editor tool reset");
        studio.Undo();
        studio.Undo();
        Check(before.SequenceEqual(studio.World.Serialize()), "Undo editor tool");
        // Undo replaces object instances. Drain the posted rebuild before using controls bound to the old scene.
        await Dispatcher.UIThread.InvokeAsync(static () => { }, DispatcherPriority.Background);
        var name = inspector.GetVisualDescendants().OfType<TextBox>().First();
        Check(name.Text == studio.Document.Selected.Single().Name, "Inspector selection after undo");
        name.Text = "Edited from inspector";
        name.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
        Check(studio.Document.Selected.Single().Name == name.Text, "Name field");
        studio.Undo();
        await Task.Delay(120);
        foreach (var tool in new[] { SceneTool.Move, SceneTool.Rotate, SceneTool.Scale })
        {
            host.Tool = tool;
            studio.Local = tool == SceneTool.Rotate;
            studio.Refresh();
            await Task.Delay(100);
            var bounds = overlay.Bounds;
            var camera = studio.View((float)(bounds.Width / bounds.Height));
            var pivot = studio.Document.Selected.Single().World.Translation;
            Point Project(Vector3 v)
            {
                var p = camera.Project(v);
                return new Point(p.X * bounds.Width, p.Y * bounds.Height);
            }
            Point origin = Project(pivot);
            var arrow = (Avalonia.Vector)(Project(pivot + Vector3.UnitX) - origin);
            arrow /= arrow.Length;
            Drag(overlay, origin + arrow * 55, origin + arrow * 86);
            Check(studio.Document.CanUndo && !studio.Document.Editing && !before.SequenceEqual(studio.World.Serialize()),
                $"Gizmo {tool}");
            studio.Undo();
            Check(before.SequenceEqual(studio.World.Serialize()), $"Undo {tool}");
        }
        host.Tool = SceneTool.Move;
        studio.Local = false;
        await Dispatcher.UIThread.InvokeAsync(static () => { }, DispatcherPriority.Background);
        var sphere = studio.World.Nodes.FirstOrDefault(n => n.Get<MeshFilter>()?.Shape == Primitive.Sphere);
        if (sphere != null)
        {
            Border Row(Guid guid) => hierarchy.GetVisualDescendants().OfType<Border>().Single(b => b.Tag is Guid id && id == guid);
            Row(sphere.Id).BringIntoView();
            // Await both arrangement and the hit-test tree after undo rebuilds the rows.
            bool TargetReady()
            {
                var row = Row(sphere.Id);
                if (row.TranslatePoint(new Point(55, 14), hierarchy) is not { } point) return false;
                return hierarchy.InputHitTest(point) is Visual hit && hit.GetSelfAndVisualAncestors().Contains(row);
            }
            for (int i = 0; i < 100 && !TargetReady(); i++) await Task.Delay(30);
            Check(TargetReady(), $"Hierarchy hit test at {Row(sphere.Id).Bounds} in {hierarchy.Bounds}");
            var source = Row(cubeId);
            var destination = Row(sphere.Id);
            var end = destination.TranslatePoint(new Point(55, 14), source)!.Value;
            Drag(source, new Point(55, 14), end);
            Check(studio.World.Find<GameObject>(cubeId)!.Parent == sphere, "Hierarchy drag");
            studio.Undo();
            Check(before.SequenceEqual(studio.World.Serialize()), "Undo hierarchy drag");
        }
        var button = window.GetVisualDescendants().OfType<Button>().First(b => b.Content as string == "World");
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(studio.Local, "Switch axes");
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        host.Log("3D controls passed  ·  Inspector, transform handles, hierarchy and axes", LogLevel.Ready);
    }

    private void Drag(Control view, Point start, Point end)
    {
        var top = TopLevel.GetTopLevel(view)!;
        using var pointer = new Pointer(Pointer.GetNextFreeId(), PointerType.Mouse, true);
        var pressed = new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed);
        var moved = new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.Other);
        var released = new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased);
        var from = view.TranslatePoint(start, top)!.Value;
        var to = view.TranslatePoint(end, top)!.Value;
        var press = new PointerPressedEventArgs(view, pointer, top, from, 0, pressed, KeyModifiers.None, 1);
        view.RaiseEvent(press);
        if (view is StudioOverlay && !host.Studio!.Document.Editing)
            throw new InvalidOperationException($"Handle not captured at {start} ({press.GetPosition(view)}). Tool {host.Tool}, " +
                $"selection {host.Studio.Document.Selection.Count}, overlay {view.Bounds}.");
        view.RaiseEvent(new PointerEventArgs(InputElement.PointerMovedEvent, view, pointer, top, to, 1, moved, KeyModifiers.None));
        view.RaiseEvent(new PointerReleasedEventArgs(view, pointer, top, to, 2, released, KeyModifiers.None, MouseButton.Left));
    }

    private async Task Frame(long previous, string? expectedMetric = null)
    {
        for (int i = 0; i < 350; i++)
        {
            if (host.Error != null) throw new InvalidOperationException(host.Error);
            if (host.Frames > previous && host.Metrics.Length > 0 &&
                (expectedMetric == null || host.Metrics.Contains(expectedMetric, StringComparison.Ordinal))) return;
            await Task.Delay(40);
        }
        throw new TimeoutException($"Expected a frame after {previous} with '{expectedMetric}', got {host.Frames} · {host.Metrics}.");
    }

    private static void Check(bool ok, string name)
    {
        if (!ok) throw new InvalidOperationException($"Failed 3D smoke check: {name}.");
    }
}
