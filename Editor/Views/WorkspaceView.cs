using Avalonia.Controls;
using Toy3D.Editor.Theme;
using Toy3D.Editor.ViewModels;

namespace Toy3D.Editor.Views;

public abstract class WorkspaceView : UserControl
{
    protected Workspace Scene => (Workspace)DataContext!;

    protected override void OnInitialized()
    {
        base.OnInitialized();
        Background = Palette.Surface;
        Foreground = Palette.Text;
        Rebuild();
    }

    protected abstract Control CreateGUI();

    internal void Rebuild() => Content = CreateGUI();
}
