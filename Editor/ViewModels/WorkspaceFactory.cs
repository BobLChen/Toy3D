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
public sealed class ConsolePanel(Workspace workspace) : Panel(workspace);

internal sealed class WorkspaceFactory(Workspace workspace) : Factory
{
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
        const double sidebar = 0.215;
        var upper = Split(Orientation.Horizontal, 0.76,
            Pane(new HierarchyPanel(workspace), "Hierarchy", Alignment.Left, sidebar), viewport);
        Console = new ConsolePanel(workspace);
        var lower = Split(Orientation.Horizontal, 0.24,
            Pane(new ProjectPanel(workspace), "Project", Alignment.Bottom, sidebar),
            Pane(Console, "Console", Alignment.Bottom, 1 - sidebar));
        var body = Split(Orientation.Horizontal, 1,
            Split(Orientation.Vertical, 0.775, upper, lower),
            Pane(new InspectorPanel(workspace), "Inspector", Alignment.Right, 0.225));
        var root = CreateRootDock();
        root.Id = "Root";
        root.IsCollapsable = false;
        root.ActiveDockable = root.DefaultDockable = body;
        root.VisibleDockables = CreateList<IDockable>(body);
        return root;
    }

    private ProportionalDock Split(Orientation direction, double proportion, IDockable a, IDockable b) => new()
    {
        Orientation = direction,
        Proportion = proportion,
        VisibleDockables = CreateList<IDockable>(a, new ProportionalDockSplitter { ResizePreview = true }, b),
    };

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
