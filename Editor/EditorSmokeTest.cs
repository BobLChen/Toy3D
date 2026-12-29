using Avalonia;
using Avalonia.Controls;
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
            var project = window.GetVisualDescendants().OfType<ProjectView>().First();
            var shader = project.GetVisualDescendants().OfType<Button>()
                .First(button => button.CommandParameter is "triangle.vert");
            shader.Command?.Execute(shader.CommandParameter);
            if (!workspace.InspectingAsset || !workspace.Source.Contains("gl_Position"))
                throw new InvalidOperationException("Vertex shader preview failed.");
            await Task.Delay(200);
            workspace.SelectTriangle();
            var scene = window.GetVisualDescendants().OfType<SceneView>().First();
            var tools = scene.GetVisualDescendants().OfType<ListBox>().Single();
            var viewport = scene.GetVisualDescendants().OfType<VulkanViewport>().Single();
            Drag(viewport, tools, SceneTool.Move);
            Drag(viewport, tools, SceneTool.Rotate);
            Drag(viewport, tools, SceneTool.Scale);
            if (workspace.X <= 0 || workspace.Y <= 0 || workspace.Rotation <= 0 || workspace.Scale <= 1)
                throw new InvalidOperationException("Viewport drag did not update the inspector.");
            workspace.ResetTransform();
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
            Console.WriteLine($"[Editor] Smoke test passed. {workspace.Frames} frames, {workspace.Resolution}.");
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            Environment.ExitCode = 1;
        }
        finally { window.Close(); }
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
            .First(block => block.Text == "triangle.vert");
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
