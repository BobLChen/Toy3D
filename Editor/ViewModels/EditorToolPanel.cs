using Avalonia.Controls;

namespace Toy3D.Editor.ViewModels;

public sealed class EditorToolPanel : Panel
{
    internal EditorToolPanel(Workspace workspace, string key) : base(workspace)
    {
        Key = key;
        Id = "EditorTool." + key;
        CanPin = false;
        CanClose = true;
    }

    internal string Key { get; }
    internal EditorWindow? Window { get; private set; }
    public Control? View => Window?.Root;

    internal void Replace(EditorWindow? window)
    {
        var previous = Window;
        Window = window;
        OnPropertyChanged(nameof(View));
        previous?.Disable();
    }
}
