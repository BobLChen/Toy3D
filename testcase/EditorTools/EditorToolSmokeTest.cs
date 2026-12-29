using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Dock.Model.Core;
using Toy3D.Editor.ViewModels;

namespace Toy3D.Editor;

internal sealed class EditorToolSmokeTest(MainWindow window, Workspace workspace)
{
    private readonly string _directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        "Documents", "Codex", $"Toy3D-EditorTools-{Guid.NewGuid():N}");
    private string Sample => Path.Combine(_directory, "TransformNudge.cs");
    private string Script => Path.Combine(_directory, "MyToolWindow.cs");
    private string Subfolder => Path.Combine(_directory, "Math");
    private string Helper => Path.Combine(Subfolder, "Step.cs");
    private IDock Dock => (IDock)workspace.DockFactory.Console.Owner!;
    private EditorToolPanel? Active => Dock.ActiveDockable as EditorToolPanel;

    public string Prepare(string source)
    {
        Console.WriteLine($"[Editor] Testing tools in {_directory}");
        var sample = File.ReadAllText(Path.Combine(source, Path.GetFileName(Sample)));
        Directory.CreateDirectory(_directory);
        File.WriteAllText(Sample, sample);
        return _directory;
    }

    public async Task RunAsync()
    {
        try
        {
            await WaitAsync(() => workspace.Frames > 0 && Menu("Scene/Transform Nudge") != null, "startup");
            Check(Dock.ActiveDockable == workspace.DockFactory.Console, "Startup changed focus.");
            Open("Scene/Transform Nudge");
            await WaitAsync(() => FindButton("Right") != null, "sample window");
            Click("Right");
            Check(workspace.X == 0.1m, "Sample did not move the scene.");
            Click("Reset");
            Console.WriteLine("[Editor] Opened Transform Nudge and moved the triangle.");
            await Task.Delay(300);

            Open("New C# Window…");
            await WaitAsync(() => window.OwnedWindows.Any(w => w.Title == "New C# Window"), "new tool dialog");
            var dialog = window.OwnedWindows.Single(w => w.Title == "New C# Window");
            var name = dialog.GetVisualDescendants().OfType<TextBox>().Single();
            var create = dialog.GetVisualDescendants().OfType<Button>().Single(b => b.Content is "Create");
            name.Text = "../Bad";
            await WaitAsync(() => !create.IsEnabled, "invalid file name rejection");
            name.Text = "MyTool";
            await WaitAsync(() => create.IsEnabled, "valid file name");
            create.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitAsync(() => Active?.Title == "MyTool" && FindButton("Rotate +15°") != null, "generated tool");
            var original = Active!;
            Click("Rotate +15°");
            Check(workspace.Rotation == 15, "Template callback failed.");
            Console.WriteLine("[Editor] Generated and auto-opened a new C# window.");

            var updated = File.ReadAllText(Script)
                .Replace("15", "30").Replace("MenuItem(\"MyTool\")", "MenuItem(\"Scene/Spin\")")
                .Replace("Label(\"Scene rotation\");", "NumberField(\"Speed\", 2, 1, 10);")
                .Replace("public override void CreateGUI()", """
                    protected override void OnDisable() => Log("Spin disabled");
                    public override void CreateGUI()
                    """);
            File.WriteAllText(Script, updated);
            await WaitAsync(() => FindButton("Rotate +30°") != null && Menu("Scene/Spin") != null, "saved code");
            Check(Active == original && Menu("MyTool") == null, "The dock or menu was not updated in place.");
            Click("Rotate +30°");
            Check(workspace.Rotation == 45, "Old click handler survived the edit.");
            original.View!.GetVisualDescendants().OfType<NumericUpDown>().Single().Value = 7;
            Console.WriteLine("[Editor] Rebuilt the same tab and changed its callback.");
            File.WriteAllText(Script, "#error deliberate test failure");
            await WaitAsync(() => window.ToolError.IsVisible && Logged("CS1029"), "compiler error");
            Click("Rotate +30°");
            Check(workspace.Rotation == 75, "Compiler error discarded the working window.");
            window.ToolError.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitAsync(() => Dock.ActiveDockable == workspace.DockFactory.Console, "error console");
            await Task.Delay(200);
            Open("Scene/Spin");
            await WaitAsync(() => FindButton("Rotate +30°") != null, "previous version");

            File.WriteAllText(Script, updated.Replace("Row(() =>", """
                throw new System.InvalidOperationException("failed while building UI");
                Row(() =>
                """));
            await WaitAsync(() => Logged("failed while building UI"), "CreateGUI error");
            Check(Active == original && FindButton("Rotate +30°") != null, "Failed UI replaced the live view.");
            File.WriteAllText(Script, updated.Replace("30", "45"));
            await WaitAsync(() => !window.ToolError.IsVisible && FindButton("Rotate +45°") != null, "repair");
            Check(original.View!.GetVisualDescendants().OfType<NumericUpDown>().Single().Value == 7,
                "Value lost after reload.");
            Click("Rotate +45°");
            Check(workspace.Rotation == 120, "Repaired callback failed.");
            Console.WriteLine("[Editor] Recovered from compile and UI failures with state intact.");

            Directory.CreateDirectory(Subfolder);
            File.WriteAllText(Helper, "public static class Step { public const int Degrees = 60; }");
            File.WriteAllText(Script, updated.Replace("\"Rotate +30°\"", "$\"Rotate +{Step.Degrees}°\"")
                .Replace("Rotation + 30", "Rotation + Step.Degrees"));
            await WaitAsync(() => FindButton("Rotate +60°") != null, "nested helper");
            Click("Rotate +60°");
            Check(workspace.Rotation == 180, "Nested helper was not compiled.");
            var view = original.View;
            File.WriteAllText(Helper, "public static class Step { public const int Degrees = 90; }");
            await WaitAsync(() => original.View != view && FindButton("Rotate +90°") != null, "helper-only edit");
            Click("Rotate +90°");
            Check(workspace.Rotation == 270, "Helper-only edit was ignored.");

            workspace.ClearConsole();
            var close = window.GetVisualDescendants().OfType<Button>()
                .Single(b => b.Name == "PART_CloseButton" && b.IsEffectivelyVisible);
            Check(close.CommandParameter == original && close.Command?.CanExecute(original) == true, "Close disabled.");
            close.Command!.Execute(close.CommandParameter);
            await WaitAsync(() => original.View == null && Logged("Spin disabled"), "OnDisable on close");
            Open("Scene/Spin");
            await WaitAsync(() => Active != original && FindButton("Rotate +90°") != null, "reopen");
            var reopened = Active!;
            var input = reopened.View!.GetVisualDescendants().OfType<NumericUpDown>().Single();
            input.Value = 8;
            workspace.DockFactory.FloatDockable(reopened);
            await WaitAsync(() => TopLevel.GetTopLevel(reopened.View!) is Window floating && floating != window &&
                floating.IsVisible && FindButtonIn(reopened, "Rotate +90°") != null, "floating window");
            workspace.DockFactory.MoveDockable((IDock)reopened.Owner!, Dock, reopened, workspace.DockFactory.Console);
            Open("Scene/Spin");
            await WaitAsync(() => Active == reopened && TopLevel.GetTopLevel(reopened.View!) == window &&
                FindButton("Rotate +90°") != null, "dock after floating");
            Check(input.Value == 8 && TopLevel.GetTopLevel(input) == window, "Re-docking lost the tool's input.");
            Click("Rotate +90°");
            Check(workspace.Rotation == 0, "Re-docking lost the callback.");
            File.Delete(Script);
            File.Delete(Helper);
            await WaitAsync(() => Menu("Scene/Spin") == null && Dock.VisibleDockables!.Count == 2, "delete");
            workspace.ResetLayout();
            Open("Scene/Transform Nudge");
            await WaitAsync(() => FindButton("Right") != null, "open after layout reset");
            File.Delete(Sample);
            await WaitAsync(() => Menu("Scene") == null && Dock.VisibleDockables!.Count == 1 &&
                Dock.ActiveDockable == workspace.DockFactory.Console, "remove last tool");
            Console.WriteLine($"[Editor] Tool smoke test passed. {workspace.Frames} frames.");
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            Environment.ExitCode = 1;
        }
        finally
        {
            window.Close();
            File.Delete(Script);
            File.Delete(Sample);
            if (Directory.Exists(Subfolder))
            {
                File.Delete(Helper);
                Directory.Delete(Subfolder);
            }
            Directory.Delete(_directory);
        }
    }

    private bool Logged(string text) => workspace.Messages.Any(m => m.Message.Contains(text));

    private MenuItem? Menu(string path)
    {
        MenuItem? item = window.ToolsMenu;
        foreach (var part in path.Split('/'))
            item = item?.Items.OfType<MenuItem>().SingleOrDefault(m => m.Header as string == part);
        return item;
    }

    private void Open(string path) => Menu(path)!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
    private Button? FindButton(string text) => FindButtonIn(Active, text);
    private static Button? FindButtonIn(EditorToolPanel? panel, string text) =>
        panel?.View?.GetVisualDescendants().OfType<Button>()
            .SingleOrDefault(b => b.Content as string == text && b.IsEffectivelyVisible && b.Bounds.Width > 0);
    private void Click(string text) => FindButton(text)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static void Check(bool valid, string reason)
    {
        if (!valid) throw new InvalidOperationException(reason);
    }

    private async Task WaitAsync(Func<bool> condition, string step)
    {
        for (int i = 0; i < 200; ++i)
        {
            if (workspace.Error != null) throw new InvalidOperationException(workspace.Error);
            if (condition()) return;
            await Task.Delay(50);
        }
        throw new TimeoutException($"Tool test timed out at {step}. Active tab: {Dock.ActiveDockable?.Title}.");
    }
}
