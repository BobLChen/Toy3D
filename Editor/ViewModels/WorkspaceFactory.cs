using Dock.Avalonia.Controls;
using Dock.Model.Controls;
using Dock.Model.Core;
using Dock.Model.Mvvm;
using Dock.Model.Mvvm.Controls;

namespace Toy3D.Editor.ViewModels;

public sealed class ScenePanel(Workspace workspace) : Document
{
    public Workspace Workspace { get; } = workspace;
}

public abstract class Panel(Workspace workspace) : Tool
{
    public Workspace Workspace { get; } = workspace;
}

public sealed class HierarchyPanel(Workspace workspace) : Panel(workspace);
public sealed class InspectorPanel(Workspace workspace) : Panel(workspace);
public sealed class ProjectPanel(Workspace workspace) : Panel(workspace);
public sealed class TimelinePanel(Workspace workspace) : Panel(workspace);
public sealed class ProfilerPanel(Workspace workspace) : Panel(workspace);
public sealed class ConsolePanel(Workspace workspace) : Panel(workspace);

internal sealed class WorkspaceFactory(Workspace workspace) : Factory
{
    internal TimelinePanel? Timeline { get; private set; }
    internal ProfilerPanel? Profiler { get; private set; }
    internal ConsolePanel Console { get; private set; } = null!;

    public override IRootDock CreateLayout()
    {
        var scene = new ScenePanel(workspace)
        {
            Id = "Scene", Title = "Scene", CanClose = false, CanFloat = false, CanDrag = false,
        };
        var viewport = new DocumentDock
        {
            IsCollapsable = false,
            CanCreateDocument = false,
            ActiveDockable = scene,
            VisibleDockables = CreateList<IDockable>(scene),
        };
        // Give assets a column of their own. The console follows the viewport width.
        Console = new ConsolePanel(workspace);
        var browser = Split(Orientation.Vertical, 0.188,
            Pane(new HierarchyPanel(workspace), "Hierarchy", Alignment.Left, 0.535),
            Pane(new ProjectPanel(workspace), "Project", Alignment.Left, 0.465));
        viewport.Proportion = 0.765;
        var bottom = Pane(Console, "Console", Alignment.Bottom, 0.235);
        Timeline = null;
        Profiler = null;
        if (workspace.Studio != null)
        {
            Timeline = new(workspace) { Id = "Timeline", Title = "Timeline", CanClose = false, CanPin = false };
            bottom.VisibleDockables!.Add(Timeline);
            Profiler = new(workspace) { Id = "Profiler", Title = "Profiler", CanClose = false, CanPin = false };
            bottom.VisibleDockables!.Add(Profiler);
        }
        var center = Split(Orientation.Vertical, 0.558, viewport, bottom);
        var body = Split(Orientation.Horizontal, 1, browser, center,
            Pane(new InspectorPanel(workspace), "Inspector", Alignment.Right, 0.254));
        var root = CreateRootDock();
        root.Id = "Root";
        root.IsCollapsable = false;
        root.ActiveDockable = root.DefaultDockable = body;
        root.VisibleDockables = CreateList<IDockable>(body);
        return root;
    }

    private ProportionalDock Split(Orientation direction, double proportion, params IDockable[] panes)
    {
        var items = CreateList<IDockable>();
        foreach (var pane in panes)
        {
            if (items.Count != 0) items.Add(new ProportionalDockSplitter { ResizePreview = true });
            items.Add(pane);
        }
        return new ProportionalDock { Orientation = direction, Proportion = proportion, VisibleDockables = items };
    }

    private ToolDock Pane(Panel panel, string title, Alignment alignment, double proportion)
    {
        panel.Title = panel.Id = title;
        panel.CanClose = false;
        panel.CanPin = false;
        return new ToolDock
        {
            Alignment = alignment,
            Proportion = proportion,
            ActiveDockable = panel,
            VisibleDockables = CreateList<IDockable>(panel),
        };
    }

    public override void InitLayout(IDockable layout)
    {
        HostWindowLocator = new Dictionary<string, Func<IHostWindow?>>
        {
            [nameof(IDockWindow)] = () => new HostWindow(),
        };
        base.InitLayout(layout);
    }
}
