#if DEBUG
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.VisualTree;
using Toy3D.Editor.Views;
using Toy3D.Editor.Studio;

namespace Toy3D.Editor.Development;

internal static class ViewRefresh
{
    public static void Invalidate(Type[]? types)
    {
        if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop) return;
        // Edits inside lambdas can be reported on a compiler-generated nested type.
        var changed = new HashSet<Type>();
        foreach (var type in types ?? [])
            for (Type? current = type; current != null; current = current.DeclaringType)
                changed.Add(current);

        bool shared = changed.Contains(typeof(EditorUI)) || changed.Contains(typeof(StudioUI));
        foreach (var window in desktop.Windows.ToArray())
        {
            if (window is MainWindow main && (shared || changed.Contains(typeof(MainWindow))))
                main.CreateGUI();
            foreach (var view in window.GetVisualDescendants().OfType<WorkspaceView>().ToArray())
            {
                if (shared || changed.Contains(typeof(WorkspaceView)) || changed.Contains(view.GetType()) ||
                    view is StudioPanel && changed.Contains(typeof(StudioPanel)))
                    view.Rebuild();
            }

            // Changes in other assemblies can affect rendering and layout without rebuilding the UI.
            foreach (var control in window.GetVisualDescendants().OfType<Control>())
            {
                control.InvalidateMeasure();
                control.InvalidateVisual();
            }
        }
    }
}
#endif
