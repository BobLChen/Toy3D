using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Toy3D.Editor.Views;
using static Toy3D.Editor.Theme.Palette;
using static Toy3D.Editor.Views.EditorUI;

namespace Toy3D.Editor.Studio;

internal abstract class StudioPanel : WorkspaceView
{
    private StudioSession? _session;
    private bool _queued;
    protected StudioSession Studio => _session ?? Scene.Studio!;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _session = Scene.Studio!;
        _session.Changed += Update;
        Update();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (_session != null) _session.Changed -= Update;
        _session = null;
        base.OnDetachedFromVisualTree(e);
    }

    private void Update()
    {
        if (_queued) return;
        _queued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _queued = false;
            if (_session != null && _session == Scene.Studio) Rebuild();
        });
    }
}

internal static class StudioUI
{
    public static Button ActionButton(string title, Action execute, string? icon = null, bool primary = false)
    {
        var button = new Button
        {
            Classes = { "flat", "toolAction" },
            Content = icon == null ? title : Row(6, SmallIcon(icon), new TextBlock { Text = title }),
            Padding = new Thickness(9, 0),
        };
        if (primary) button.Classes.Add("primary");
        button.Click += (_, _) => execute();
        return button;
    }

    public static Button IconButton(string icon, string hint, Action execute)
    {
        var button = new Button { Classes = { "flat", "tool" }, Content = SmallIcon(icon), [ToolTip.TipProperty] = hint };
        button.Click += (_, _) => execute();
        return button;
    }

    public static MenuItem Item(string title, Action execute, string? gesture = null)
    {
        var item = new MenuItem { Header = title };
        if (gesture != null) item.InputGesture = KeyGesture.Parse(gesture);
        item.Click += (_, _) => execute();
        return item;
    }

    public static Grid Field(string title, Control control, double width = 83)
    {
        var label = Label(title);
        label.TextTrimming = TextTrimming.CharacterEllipsis;
        label.Margin = new Thickness(0, 0, 5, 0);
        ToolTip.SetTip(label, title);
        Grid.SetColumn(control, 1);
        return new Grid
        {
            ColumnDefinitions = new($"{(int)width},*"), Children = { label, control },
        };
    }

    public static TextBox Input(string text, Action<string> apply, string? placeholder = null)
    {
        var input = new TextBox
        {
            Text = text, Classes = { "search" }, PlaceholderText = placeholder, MaxLength = 1024,
            Padding = new Thickness(7, 0), MinWidth = 0,
        };
        string original = text;
        void Commit()
        {
            if (!input.IsAttachedToVisualTree()) return;
            string next = input.Text?.Trim() ?? "";
            if (next == original) return;
            original = next;
            apply(next);
        }
        input.LostFocus += (_, _) => Commit();
        input.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { Commit(); e.Handled = true; }
            if (e.Key == Key.Escape) { input.Text = original; e.Handled = true; }
        };
        return input;
    }

    public static ComboBox Choice(string[] options, int index, Action<int> select)
    {
        var combo = new ComboBox { ItemsSource = options, SelectedIndex = index, Classes = { "field" }, MinWidth = 0 };
        combo.SelectionChanged += (_, _) =>
        {
            if (combo.SelectedIndex < 0 || index == combo.SelectedIndex) return;
            index = combo.SelectedIndex;
            select(index);
        };
        return combo;
    }

    public static Border SectionBar(string title, string icon, Control? actions = null)
    {
        var dock = new DockPanel { LastChildFill = true };
        if (actions != null)
        {
            DockPanel.SetDock(actions, Avalonia.Controls.Dock.Right);
            dock.Children.Add(actions);
        }
        dock.Children.Add(Row(7, SmallIcon(icon, Highlight), Label(title, "section")));
        return new Border
        {
            Height = 34, Background = Header, Padding = new Thickness(11, 0, 6, 0), Child = dock,
            BorderBrush = Rule, BorderThickness = new Thickness(0, 1, 0, 1),
        };
    }

    public static TextBlock Note(string message) => new()
    {
        Classes = { "note" }, Text = message, TextWrapping = TextWrapping.Wrap, LineHeight = 17,
    };

    public static void Menu(Button owner, IEnumerable<MenuItem> items)
    {
        var menu = new ContextMenu { ItemsSource = items.ToArray() };
        owner.ContextMenu = menu;
        owner.Click += (_, _) => menu.Open(owner);
    }

    public static MainWindow Window(Control control) =>
        TopLevel.GetTopLevel(control) as MainWindow ??
        (Application.Current?.ApplicationLifetime as Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)
            ?.MainWindow as MainWindow ?? throw new InvalidOperationException("Editor window unavailable.");
}
