using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Toy3D.Editor.ViewModels;
using Toy3D.Editor.Viewport;
using Toy3D.Editor.Views;

namespace Toy3D.Editor;

internal sealed class EditorSmokeTest(MainWindow window, Workspace workspace)
{
    public async Task RunAsync()
    {
        try
        {
            await WaitForFrameAsync(0);
            await Task.Delay(350);
            await CheckQuickActionsAsync();
            var initialSize = workspace.Resolution;
            await CheckFontSizesAsync();
            await Task.Delay(180);
            var project = window.GetVisualDescendants().OfType<ProjectView>().First();
            var inspector = window.GetVisualDescendants().OfType<InspectorView>().Single();
            var manifest = project.GetVisualDescendants().OfType<Button>()
                .Single(button => button.CommandParameter is "triangle.shader");
            manifest.Command!.Execute(manifest.CommandParameter);
            await Task.Delay(400);
            var panel = inspector.GetVisualDescendants().OfType<StackPanel>().Single(p => p.Name == "ShaderPanel");
            var labels = panel.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible)
                .Select(t => t.Text).ToHashSet();
            string[] expected = ["Toy3D/Triangle", "Tint", "Exposure", "Saturation", "Range  0 – 4", "multi_compile", "shader_feature",
                "material", "drawConstants", "32 B", "24 B", "position", "color"];
            if (!workspace.ShowingShader || !manifest.Classes.Contains("selected") || !expected.All(labels.Contains))
                throw new InvalidOperationException($"Missing shader properties: {string.Join(", ", expected.Except(labels))}.");
            var original = workspace.TriangleVariant;
            await SelectKeyword("GRAYSCALE", "GRAYSCALE");
            if (workspace.InspectedShader?.Material?.Binding != 1 ||
                workspace.InspectedShader.Definition.Properties.Any(p => p.Name == "saturation") ||
                workspace.TriangleVariant.Interface != workspace.InspectedShader)
                throw new InvalidOperationException("The grayscale variant did not update the material layout.");
            await SelectKeyword("UNCLAMPED", "UNCLAMPED");
            if (!workspace.TriangleVariant.Interface.Definition.EnabledKeywords.SequenceEqual(["GRAYSCALE", "UNCLAMPED"]))
                throw new InvalidOperationException("Selecting a feature changed the other keyword set.");
            await SelectKeyword("GRAYSCALE", "BGR");
            await SelectKeyword("UNCLAMPED", "Off");
            await SelectKeyword("GRAYSCALE", "Off");
            if (workspace.TriangleVariant.Index != original.Index || workspace.InspectedShader?.Material?.Binding != 0)
                throw new InvalidOperationException("Failed to restore the default shader variant.");
            Console.WriteLine("[Editor] Switched color, grayscale, BGR and default shader layouts.");

            async Task SelectKeyword(string set, string option)
            {
                long frames = workspace.Frames;
                var choice = inspector.GetVisualDescendants().OfType<ComboBox>().Single(c => c.Name == "Keywords_" + set);
                choice.SelectedItem = option;
                await WaitForFrameAsync(frames);
                await Task.Delay(180);
                panel = inspector.GetVisualDescendants().OfType<StackPanel>().Single(p => p.Name == "ShaderPanel");
            }

            var toggle = inspector.GetVisualDescendants().OfType<Button>().Single(b => b.Command == workspace.ToggleShaderSourceCommand);
            toggle.Command!.Execute(null);
            window.UpdateLayout();
            if (panel.IsEffectivelyVisible || !workspace.Source.Contains("Properties") || !workspace.Source.Contains("gl_Position") ||
                !inspector.GetVisualDescendants().OfType<SelectableTextBlock>().Single().IsEffectivelyVisible)
                throw new InvalidOperationException("Shader source toggle failed.");
            await Task.Delay(150);
            var preview = inspector.GetVisualDescendants().OfType<SourcePreview>().Single();
            preview.SelectAll();
            if (preview.SelectedText != workspace.Source)
                throw new InvalidOperationException("Syntax coloring changed the selected shader text.");
            preview.ClearSelection();
            CheckProjectModes(project);
            Console.WriteLine("[Editor] Shader properties, macro, Vulkan layout, source selection and asset modes passed.");
            var shader = project.GetVisualDescendants().OfType<Button>()
                .First(button => button.CommandParameter is "vulkan-profiles.json");
            shader.Command?.Execute(shader.CommandParameter);
            if (!workspace.InspectingAsset || workspace.Source.Length == 0 || workspace.HasShader)
                throw new InvalidOperationException("Vulkan profiles preview failed.");
            await Task.Delay(200);
            var source = inspector.GetVisualDescendants().OfType<SelectableTextBlock>().Single();
            if (!source.IsEffectivelyVisible || source.Text != workspace.Source || !shader.Classes.Contains("selected"))
                throw new InvalidOperationException("Shader preview or project selection failed.");
            inspector.GetVisualDescendants().OfType<Button>().Single(b => b.Command == workspace.SelectTriangleCommand)
                .Command!.Execute(null);
            var scene = window.GetVisualDescendants().OfType<SceneView>().First();
            var tools = scene.GetVisualDescendants().OfType<ListBox>().Single();
            var viewport = scene.GetVisualDescendants().OfType<VulkanViewport>().Single();
            Drag(viewport, tools, SceneTool.Move);
            Drag(viewport, tools, SceneTool.Rotate);
            Drag(viewport, tools, SceneTool.Scale);
            if (workspace.X <= 0 || workspace.Y <= 0 || workspace.Rotation <= 0 || workspace.Scale <= 1)
                throw new InvalidOperationException("Viewport drag did not update the inspector.");
            await CheckSceneDocumentAsync(inspector);
            workspace.ShowGrid = false;
            var frame = workspace.Frames;
            workspace.Visible = false;
            await WaitForFrameAsync(frame);
            workspace.Visible = true;
            workspace.ShowGrid = true;
            workspace.Rotation = 15;
            workspace.ZoomOut();
            workspace.Playing = true;
            await WaitForFrameAsync(workspace.Frames + 24);
            frame = workspace.Frames;
            workspace.TogglePause();
            await WaitForFrameAsync(frame);
            var angle = workspace.Transform.RotationDegrees;
            frame = workspace.Frames;
            workspace.Step();
            await WaitForFrameAsync(frame);
            if (!workspace.Paused || workspace.Transform.RotationDegrees == angle)
                throw new InvalidOperationException("Preview stepping failed.");
            window.Width = window.MinWidth;
            window.Height = window.MinHeight;
            workspace.TogglePause();
            workspace.AllocatorIndex = 3;
            await WaitForFrameAsync(workspace.Frames + 24);
            if (workspace.Resolution == initialSize)
                throw new InvalidOperationException("Scene size did not change with the window.");
            frame = workspace.Frames;
            workspace.ResetScene();
            await WaitForFrameAsync(frame);
            frame = workspace.Frames;
            workspace.ResetLayout();
            await WaitForFrameAsync(frame);
            await CheckQuickActionsAsync();
            await Task.Delay(250);
            CheckEditorControls();
            await CheckCompactInspectorAsync();
            Console.WriteLine($"[Editor] Smoke test passed. {workspace.Frames} frames, {workspace.Resolution}.");
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            Environment.ExitCode = 1;
        }
        finally { window.Close(); }
    }

    private async Task CheckSceneDocumentAsync(InspectorView inspector)
    {
        var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "Documents", "Codex", $"Toy3D-Scene-{Guid.NewGuid():N}");
        var path = Path.Combine(directory, "Test.toy3d");
        Directory.CreateDirectory(directory);
        try
        {
            workspace.Inspect("triangle.shader");
            workspace.SelectKeyword(workspace.InspectedShader!.Definition.KeywordSets[0], "GRAYSCALE");
            workspace.SelectKeyword(workspace.InspectedShader!.Definition.KeywordSets[1], "UNCLAMPED");
            workspace.X = 0.4m;
            workspace.Y = -0.1m;
            workspace.Rotation = 25;
            workspace.Scale = 0.75m;
            workspace.Zoom = 150;
            workspace.Playing = true;
            workspace.SaveScene(path);
            Console.WriteLine($"[Editor] Test scene: {path}");
            workspace.ResetScene();
            workspace.Visible = false;
            long frame = workspace.Frames;
            await WaitForFrameAsync(frame);
            frame = workspace.Frames;
            workspace.OpenScene(path);
            await WaitForFrameAsync(frame);
            if (workspace.Transform != new TriangleTransform(0.4f, -0.1f, 0.75f, 25) ||
                !workspace.Visible || workspace.Playing || workspace.Zoom != 100 ||
                !workspace.TriangleVariant.Interface.Definition.EnabledKeywords.SequenceEqual(["GRAYSCALE", "UNCLAMPED"]))
                throw new InvalidOperationException("Scene round trip changed transform, visibility or shader keywords.");
            var fields = inspector.GetVisualDescendants().OfType<NumericUpDown>()
                .Where(f => f.Name?.StartsWith("Transform_", StringComparison.Ordinal) == true).ToDictionary(f => f.Name!);
            if (fields.Count != 4 || fields["Transform_X"].Value != 0.4m || fields["Transform_Y"].Value != -0.1m ||
                fields["Transform_Rotation"] is not { Value: 25m, Increment: 5m } ||
                fields["Transform_Scale"] is not { Value: 0.75m, Minimum: 0.01m, Maximum: 10m })
                throw new InvalidOperationException("Unexpected Inspector values: " + string.Join(", ", fields.Values.Select(
                    f => $"{f.Name}={f.Value} [{f.Minimum}..{f.Maximum}] step {f.Increment}")));

            using var player = new TriangleDocument();
            player.Load(path);
            if (player.Triangle.Transform() != workspace.Transform || player.Variant.Index != workspace.TriangleVariant.Index)
                throw new InvalidOperationException("Player document does not match the editor.");
            var original = player.Triangle;
            var selected = workspace.TriangleVariant;
            File.WriteAllText(path, File.ReadAllText(path).Replace("GRAYSCALE", "UNKNOWN_KEYWORD"));
            try { workspace.OpenScene(path); throw new Exception("Accepted unknown scene keyword."); }
            catch (InvalidDataException) { }
            if (workspace.TriangleVariant != selected || workspace.X != 0.4m)
                throw new InvalidOperationException("Failed open changed the live scene.");
            player.Triangle.Visible = false;
            player.Save(path);
            workspace.OpenScene(path);
            if (workspace.Visible) throw new InvalidOperationException("Hidden state was lost.");
            player.Load(path);
            if (original.IsAlive || player.Triangle.Id != original.Id)
                throw new InvalidOperationException("Scene reload did not preserve identity or invalidate the old object.");
            workspace.ResetScene();
            Console.WriteLine("[Editor] Reflected Inspector, scene save/open, keyword rollback and Player document passed.");
        }
        finally
        {
            File.Delete(path);
            Directory.Delete(directory);
        }
    }

    private void CheckProjectModes(ProjectView project)
    {
        foreach (var mode in new[] { "ListView", "TilesView" })
        {
            var toggle = project.GetVisualDescendants().OfType<Button>().Single(b => b.Name == mode);
            toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            window.UpdateLayout();
            var assets = project.GetVisualDescendants().OfType<Button>()
                .Where(b => b.Command == workspace.InspectCommand && b.IsEffectivelyVisible).ToArray();
            if (!toggle.Classes.Contains("selected") || assets.Length != workspace.Assets.Length ||
                assets.Single(b => b.Classes.Contains("selected")).CommandParameter is not "triangle.shader")
                throw new InvalidOperationException($"Asset selection did not survive {mode}.");
        }
    }

    private async Task CheckCompactInspectorAsync()
    {
        var project = window.GetVisualDescendants().OfType<ProjectView>().Single();
        if (!project.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "ListView").Classes.Contains("selected"))
            throw new InvalidOperationException("Compact resource browser did not switch to the list.");
        var manifest = project.GetVisualDescendants().OfType<Button>().Single(b => b.CommandParameter is "triangle.shader");
        manifest.Command!.Execute(manifest.CommandParameter);
        var sizes = window.FontSizeMenu.Items.OfType<MenuItem>().ToArray();
        sizes[^1].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        await Task.Delay(250);
        var properties = window.GetVisualDescendants().OfType<StackPanel>().Single(p => p.Name == "ShaderPanel");
        if (!properties.IsEffectivelyVisible || properties.Bounds.Width <= 0)
            throw new InvalidOperationException("Missing compact shader inspector.");
        var labels = properties.GetVisualDescendants().OfType<TextBlock>().ToArray();
        labels.Single(t => t.Text == "positionScale").BringIntoView();
        await Task.Delay(200);
        foreach (var text in new[] { "Tint", "Exposure", "Saturation", "material", "drawConstants", "positionScale", "position" })
        {
            var label = labels.Single(t => t.Text == text);
            if (label.Bounds.Width <= 0 || label.TextLayout.TextLines.Any(line => line.HasCollapsed))
                throw new InvalidOperationException($"Clipped label '{text}' in compact inspector ({label.Bounds.Width} DIP).");
        }
        Console.WriteLine("[Editor] Compact asset list and large shader labels passed.");
        sizes[0].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
    }

    private void CheckEditorControls()
    {
#if DEBUG
        var viewport = window.GetVisualDescendants().OfType<VulkanViewport>().Single();
        Development.ViewRefresh.Invalidate([typeof(MainWindow), typeof(InspectorView)]);
        window.UpdateLayout();
        if (window.GetVisualDescendants().OfType<VulkanViewport>().Single() != viewport ||
            window.ToolsMenu.Items.Count == 0 || window.FontSizeMenu.Items.Count != 3)
            throw new InvalidOperationException("Refreshing the toolbar or inspector replaced the scene or lost a menu.");
#endif
        var hierarchy = window.GetVisualDescendants().OfType<HierarchyView>().Single();
        var search = hierarchy.GetVisualDescendants().OfType<TextBox>().Single();
        var clear = (Button)search.InnerRightContent!;
        search.SetCurrentValue(TextBox.TextProperty, "missing");
        if (workspace.MatchesFilter || !clear.IsVisible)
            throw new InvalidOperationException("Hierarchy search did not filter the scene.");
        clear.Command!.Execute(null);
        if (!workspace.MatchesFilter || clear.IsVisible)
            throw new InvalidOperationException("Clearing the hierarchy search failed.");

        var inspector = window.GetVisualDescendants().OfType<InspectorView>().Single();
        var header = inspector.GetVisualDescendants().OfType<ToggleButton>().Single(b => b.Name == "TransformHeader");
        var x = inspector.GetVisualDescendants().OfType<NumericUpDown>().Single(f => f.Name == "Transform_X");
        header.IsChecked = false;
        if (x.IsEffectivelyVisible) throw new InvalidOperationException("Transform section did not collapse.");
        header.IsChecked = true;
        x.SetCurrentValue(NumericUpDown.ValueProperty, (decimal?)0.25m);
        if (!x.IsEffectivelyVisible || workspace.X != 0.25m)
            throw new InvalidOperationException("Position input did not update the scene.");
        workspace.ResetTransform();
        if (x.Value != 0) throw new InvalidOperationException("Reset did not update the position input.");

        var toggle = inspector.GetVisualDescendants().OfType<ToggleSwitch>().Single();
        toggle.SetCurrentValue(ToggleSwitch.IsCheckedProperty, (bool?)false);
        if (workspace.Visible) throw new InvalidOperationException("Inspector visibility binding failed.");
        workspace.Visible = true;
        var grid = window.GetVisualDescendants().OfType<SceneGrid>().Single();
        var gridToggle = window.GetVisualDescendants().OfType<SceneView>().Single()
            .GetVisualDescendants().OfType<ToggleButton>().Single(b => b.Classes.Contains("tool"));
        gridToggle.SetCurrentValue(ToggleButton.IsCheckedProperty, (bool?)false);
        if (workspace.ShowGrid || grid.IsVisible || toggle.IsChecked != true)
            throw new InvalidOperationException("Visibility controls are out of sync.");
        workspace.ShowGrid = true;
        var console = window.GetVisualDescendants().OfType<ConsoleView>().Single();
        console.GetVisualDescendants().OfType<Button>().Single(b => b.Command == workspace.ClearConsoleCommand)
            .Command!.Execute(null);
        if (workspace.Messages.Count != 0 || !console.GetVisualDescendants().OfType<TextBlock>()
            .Any(t => t.Text == "No messages" && t.IsVisible))
            throw new InvalidOperationException("Clearing the console failed.");
    }

    private async Task CheckQuickActionsAsync()
    {
        for (int i = 0; i < 100 && workspace.QuickActions == null; i++) await Task.Delay(50);
        var buttons = window.GetVisualDescendants().OfType<InspectorView>().First()
            .GetVisualDescendants().OfType<Button>().ToArray();
        buttons.Single(b => b.Content is "+15°").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (workspace.Rotation != 15) throw new InvalidOperationException("Quick Actions rotation failed.");
        buttons.Single(b => b.Content is "Reset").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (workspace.Rotation != 0) throw new InvalidOperationException("Quick Actions reset failed.");
    }

    private async Task CheckFontSizesAsync()
    {
        var menu = window.FontSizeMenu;
        var choices = menu.Items.OfType<MenuItem>().ToArray();
        var views = window.GetVisualDescendants().ToArray();
        var label = views.OfType<TextBlock>().First(block => block.Text == "Position");
        var asset = views.OfType<ProjectView>().First().GetVisualDescendants().OfType<TextBlock>()
            .First(block => block.Text == "triangle.shader");
        var heading = views.OfType<TextBlock>().First(block => block.Text == "Inspector");
        var input = views.OfType<NumericUpDown>().First().GetVisualDescendants().OfType<TextBox>().First();
        var log = views.OfType<ConsoleView>().First().GetVisualDescendants().OfType<SelectableTextBlock>().First();
        var viewport = views.OfType<VulkanViewport>().Single();
        var bounds = viewport.Bounds;
        int zoom = workspace.Zoom;
        if (choices.Length != 3 || !choices[0].IsChecked || label.FontSize != 11)
            throw new InvalidOperationException("Unexpected default editor font size.");
        foreach (int index in new[] { 1, 2, 0 })
        {
            choices[index].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            await Task.Delay(100);
            var size = 11 + index;
            if (!choices[index].IsChecked || choices.Count(option => option.IsChecked) != 1 ||
                label.FontSize != size || asset.FontSize != size || input.FontSize != size ||
                log.FontSize != size || heading.FontSize != size + 1 || menu.FontSize != size ||
                viewport.Bounds != bounds || workspace.Zoom != zoom)
                throw new InvalidOperationException($"Font size {size} failed. Label {label.FontSize}, asset {asset.FontSize}, " +
                    $"input {input.FontSize}, log {log.FontSize}, heading {heading.FontSize}, menu {menu.FontSize}, viewport {viewport.Bounds}.");
        }
    }

    private void Drag(VulkanViewport viewport, ListBox tools, SceneTool tool)
    {
        tools.SelectedItem = tool;
        if (workspace.Tool != tool) throw new InvalidOperationException($"Could not select {tool}.");
        var start = new Point(140, 140);
        var end = new Point(170, 120);
        using var pointer = new Pointer(Pointer.GetNextFreeId(), PointerType.Mouse, true);
        var pressed = new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed);
        var moved = new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.Other);
        var released = new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased);
        viewport.RaiseEvent(new PointerPressedEventArgs(viewport, pointer, viewport, start, 0, pressed, KeyModifiers.None, 1));
        viewport.RaiseEvent(new PointerEventArgs(InputElement.PointerMovedEvent, viewport, pointer, viewport, end, 1, moved, KeyModifiers.None));
        viewport.RaiseEvent(new PointerReleasedEventArgs(viewport, pointer, viewport, end, 2, released, KeyModifiers.None, MouseButton.Left));
    }

    private async Task WaitForFrameAsync(long previous)
    {
        for (int i = 0; i < 200; i++)
        {
            if (workspace.Error != null) throw new InvalidOperationException(workspace.Error);
            if (workspace.Frames > previous) return;
            await Task.Delay(50);
        }
        throw new TimeoutException("The Scene did not present a frame.");
    }
}
