#if DEBUG
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.VisualTree;

namespace Toy3D.Editor.Development;

internal static class ViewRefresh
{
    // Render and MeasureOverride may call code in any referenced library.
    // Keep the controls, focus and dock layout alive across updates.
    public static void Invalidate()
    {
        if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop) return;
        foreach (var window in desktop.Windows)
        {
            foreach (var control in window.GetVisualDescendants().OfType<Control>())
            {
                control.InvalidateMeasure();
                control.InvalidateVisual();
            }
        }
    }
}
#endif
