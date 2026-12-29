using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;

namespace Toy3D.Editor;

internal static class NewToolDialog
{
    public static async Task ShowAsync(Window owner, string directory)
    {
        var name = new TextBox { Classes = { "search" }, Text = "MyTool", MaxLength = 64 };
        var hint = new TextBlock { Classes = { "note" }, TextWrapping = Avalonia.Media.TextWrapping.Wrap };
        var create = new Button { Classes = { "flat", "toolAction", "primary" }, Content = "Create", IsDefault = true };
        var cancel = new Button { Classes = { "flat", "toolAction" }, Content = "Cancel", IsCancel = true };
        var dialog = new Window
        {
            Classes = { "toolDialog" },
            Title = "New C# Window",
            Width = 370,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            CanResize = false,
            ShowInTaskbar = false,
            Content = new StackPanel
            {
                Margin = new Thickness(16), Spacing = 8,
                Children =
                {
                    new TextBlock { Text = "Tool name", Classes = { "section" } }, name, hint,
                    new StackPanel
                    {
                        Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
                        Spacing = 6, Margin = new Thickness(0, 6, 0, 0), Children = { cancel, create },
                    },
                },
            },
        };

        void Validate()
        {
            var text = name.Text ?? "";
            var valid = text.Length is > 0 and <= 64 && char.IsLetter(text[0]) &&
                text.All(c => char.IsLetterOrDigit(c) || c == '_');
            var exists = valid && File.Exists(Path.Combine(directory, text + "Window.cs"));
            create.IsEnabled = valid && !exists;
            hint.Text = !valid ? "Start with a letter. Use letters, digits or underscores."
                : exists ? "A tool with this name already exists." : $"Scripts/Editor/{text}Window.cs";
        }

        name.TextChanged += (_, _) => Validate();
        dialog.Opened += (_, _) => { name.Focus(); name.SelectAll(); };
        cancel.Click += (_, _) => dialog.Close();
        create.Click += (_, _) =>
        {
            Validate();
            if (!create.IsEnabled) return;
            try
            {
                WriteTemplate(directory, name.Text!);
                dialog.Close();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { hint.Text = e.Message; }
        };
        Validate();
        await dialog.ShowDialog(owner);
    }

    private static void WriteTemplate(string directory, string name)
    {
        var path = Path.Combine(directory, name + "Window.cs");
        using var output = new StreamWriter(File.Open(path, FileMode.CreateNew, FileAccess.Write, FileShare.None));
        output.WriteLine($$"""
            using Toy3D.Editor;

            [MenuItem("{{name}}")]
            public sealed class {{name}}Window : EditorWindow
            {
                public override void CreateGUI()
                {
                    Label("Scene rotation");
                    Row(() =>
                    {
                        Button("Rotate +15°", () => Scene.Rotation = (Scene.Rotation + 15) % 360, primary: true);
                        Button("Reset", Scene.ResetTransform);
                    });
                }
            }
            """);
    }
}
