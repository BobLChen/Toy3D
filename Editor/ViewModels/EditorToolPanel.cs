using Avalonia.Controls;

namespace Toy3D.Editor.ViewModels;

public sealed class EditorToolPanel : Panel
{
    private Decorator? _presenter;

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

    // Dock can attach the destination before detaching the old tab. Move the
    // live control synchronously so the window keeps its inputs and handlers.
    internal void Attach(Decorator presenter)
    {
        if (_presenter != null) _presenter.Child = null;
        _presenter = presenter;
        presenter.Child = View;
    }

    internal void Detach(Decorator presenter)
    {
        if (_presenter != presenter) return;
        presenter.Child = null;
        _presenter = null;
    }

    internal void Replace(EditorWindow? window)
    {
        var previous = Window;
        Window = window;
        if (_presenter != null) _presenter.Child = View;
        OnPropertyChanged(nameof(View));
        previous?.Disable();
    }
}
