using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using Dock.Avalonia.Themes;
using Dock.Avalonia.Themes.Fluent;
using Toy3D.Editor.Theme;
using Toy3D.Editor.Studio;
using Toy3D.Editor.ViewModels;
using Toy3D.Editor.Views;

namespace Toy3D.Editor;

public sealed class App : Application
{
    public override void Initialize()
    {
        RequestedThemeVariant = ThemeVariant.Dark;
        Styles.Add(new FluentTheme
        {
            DensityStyle = DensityStyle.Compact,
            Palettes = { [ThemeVariant.Dark] = new ColorPaletteResources { Accent = Color.Parse("#9F8AFF") } },
        });
        Styles.Add(new DockFluentTheme { DensityStyle = DockDensityStyle.Compact });
        new DockFluentThemeManager().SwitchPreset(0);
        Palette.Register(Resources);
        Icons.Register(Resources);
        ControlStyles.Apply(Styles);
        DockStyles.Apply(Styles);

        DataTemplates.Add(new FuncDataTemplate<ScenePanel>((p, _) => new SceneView { DataContext = p.Workspace }));
        DataTemplates.Add(new FuncDataTemplate<HierarchyPanel>((p, _) => p.Workspace.Studio == null
            ? new HierarchyView { DataContext = p.Workspace } : new StudioHierarchy { DataContext = p.Workspace }));
        DataTemplates.Add(new FuncDataTemplate<InspectorPanel>((p, _) => p.Workspace.Studio == null
            ? new InspectorView { DataContext = p.Workspace } : new StudioInspector { DataContext = p.Workspace }));
        DataTemplates.Add(new FuncDataTemplate<ProjectPanel>((p, _) => p.Workspace.Studio == null
            ? new ProjectView { DataContext = p.Workspace } : new StudioProject { DataContext = p.Workspace }));
        DataTemplates.Add(new FuncDataTemplate<TimelinePanel>((p, _) => new StudioTimeline { DataContext = p.Workspace }));
        DataTemplates.Add(new FuncDataTemplate<ProfilerPanel>((p, _) => new StudioProfiler { DataContext = p.Workspace }));
        DataTemplates.Add(new FuncDataTemplate<ConsolePanel>((p, _) => new ConsoleView { DataContext = p.Workspace }));
        DataTemplates.Add(new FuncDataTemplate<EditorToolPanel>((panel, _) => ToolView(panel)));
    }

    private static ScrollViewer ToolView(EditorToolPanel panel)
    {
        var presenter = new Decorator();
        presenter.AttachedToVisualTree += (_, _) => panel.Attach(presenter);
        presenter.DetachedFromVisualTree += (_, _) => panel.Detach(presenter);
        return new ScrollViewer
        {
            Background = Palette.Surface,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = presenter,
        };
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            // Carry smoke test and rendering failures through Avalonia's normal shutdown.
            desktop.Exit += (_, e) =>
            {
                if (Environment.ExitCode != 0) e.ApplicationExitCode = Environment.ExitCode;
            };
            desktop.MainWindow = new MainWindow();
        }
        base.OnFrameworkInitializationCompleted();
    }
}
