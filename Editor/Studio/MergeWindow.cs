using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Toy3D.Assets.Build;
using static Toy3D.Editor.Studio.StudioUI;
using static Toy3D.Editor.Theme.Palette;
using static Toy3D.Editor.Views.EditorUI;

namespace Toy3D.Editor.Studio;

internal sealed class MergeWindow : Window
{
    private readonly MergeChoice[] _choices;
    private readonly Button[] _local, _disk;
    private readonly TextBlock _count = Caption("", Muted);
    private readonly Button _save;

    public MergeWindow(string name, SceneMerge review, bool live = false)
    {
        Title = $"Review changes    ·    {name}";
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Width = 870;
        MinWidth = 680;
        Height = Math.Clamp(181 + 103 * review.Conflicts.Count, 345, 715);
        MinHeight = 345;
        ShowInTaskbar = false;
        Background = Surface;
        Classes.Add("toolDialog");
        var conflicts = review.Conflicts;
        _choices = new MergeChoice[conflicts.Count];
        _local = new Button[conflicts.Count];
        _disk = new Button[conflicts.Count];
        _save = ActionButton(live ? "Apply to session" : "Merge and save", () => Close(_choices), primary: true);
        _save.IsEnabled = false;
        var heading = new StackPanel
        {
            Spacing = 5, Margin = new(20, 16, 20, 10),
            Children =
            {
                Caption("Resolve conflicting changes", Text, 16, FontWeight.SemiBold),
                Caption("Choose which value to keep in each row. All other changes will be combined.", Secondary),
            },
        };
        var labels = new Grid
        {
            ColumnDefinitions = new("*,*"), Background = Header, [Grid.RowProperty] = 1,
            Children =
            {
                Column("Your changes", Highlight, () => All(MergeChoice.Local), 0),
                Column(live ? "Shared session" : "On disk", Green, () => All(MergeChoice.Incoming), 1),
            },
        };
        var items = new StackPanel { Margin = new(18, 1, 14, 12) };
        for (int i = 0; i < conflicts.Count; i++)
        {
            int index = i;
            var item = conflicts[i];
            var field = Caption($"{item.Name}    /    {item.Type}  ·  {item.Field}", Text, 12, FontWeight.SemiBold);
            field.TextTrimming = TextTrimming.CharacterEllipsis;
            ToolTip.SetTip(field, $"{item.Type}  ·  {item.Id}");
            var original = Caption($"Base    {item.Original}", Muted);
            original.TextTrimming = TextTrimming.CharacterEllipsis;
            ToolTip.SetTip(original, item.Original);
            _local[i] = Value(item.Local, $"Local {item.Field}", () => Choose(index, MergeChoice.Local), 0);
            _disk[i] = Value(item.Incoming, $"Disk {item.Field}", () => Choose(index, MergeChoice.Incoming), 1);
            items.Children.Add(new StackPanel
            {
                Spacing = 5, Margin = new(0, 13, 0, 5),
                Children = { field, original, new Grid
                {
                    ColumnDefinitions = new("*,*"), ColumnSpacing = 10, Children = { _local[i], _disk[i] },
                } },
            });
        }
        var buttons = Row(8, ActionButton("Cancel", () => Close()), _save);
        buttons.HorizontalAlignment = HorizontalAlignment.Right;
        var footer = new Border
        {
            Background = Header, Padding = new(20, 12), [Grid.RowProperty] = 3,
            Child = new Grid { Children = { _count, buttons } },
        };
        Content = new Grid
        {
            Background = Surface, RowDefinitions = new("Auto,42,*,Auto"), Children =
            {
                heading, labels, new ScrollViewer { Content = items, [Grid.RowProperty] = 2 }, footer,
            },
        };
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
        UpdateStatus();
    }

    private static Grid Column(string title, IBrush color, Action all, int column)
    {
        var select = ActionButton("Use all", all);
        select.HorizontalAlignment = HorizontalAlignment.Right;
        return new Grid
        {
            Margin = new(column == 0 ? 20 : 5, 0, column == 0 ? 5 : 20, 0),
            [Grid.ColumnProperty] = column, Children = { Caption(title, color, 12, FontWeight.SemiBold), select },
        };
    }

    private static TextBlock Caption(string text, IBrush color, double size = 11, FontWeight? weight = null) => new()
    {
        Text = text, Foreground = color, FontSize = size, VerticalAlignment = VerticalAlignment.Center,
        FontWeight = weight ?? FontWeight.Normal,
    };

    private static Button Value(string text, string tag, Action pick, int column)
    {
        var button = new Button
        {
            Tag = tag, Classes = { "flat" }, Height = 46, Padding = new(12, 4), CornerRadius = new(5),
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            BorderThickness = new(1), BorderBrush = Rule, Background = Inset,
            [Grid.ColumnProperty] = column, [ToolTip.TipProperty] = text,
            Content = new TextBlock
            {
                Text = text, FontFamily = CodeFont, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis,
                TextWrapping = TextWrapping.Wrap, MaxLines = 2, LineHeight = 16,
            },
        };
        button.Click += (_, _) => pick();
        return button;
    }

    private void All(MergeChoice choice)
    {
        for (int i = 0; i < _choices.Length; i++) Set(i, choice);
        UpdateStatus();
    }

    private void Choose(int index, MergeChoice choice)
    {
        Set(index, choice);
        UpdateStatus();
    }

    private void Set(int i, MergeChoice choice)
    {
        _choices[i] = choice;
        _local[i].BorderBrush = choice == MergeChoice.Local ? Highlight : Rule;
        _local[i].Background = choice == MergeChoice.Local ? Selected : Inset;
        _disk[i].BorderBrush = choice == MergeChoice.Incoming ? Green : Rule;
        _disk[i].Background = choice == MergeChoice.Incoming ? Raised : Inset;
    }

    private void UpdateStatus()
    {
        int done = _choices.Count(c => c != MergeChoice.Unresolved);
        _save.IsEnabled = done == _choices.Length;
        _count.Foreground = _save.IsEnabled ? Green : Amber;
        _count.Text = $"{done} of {_choices.Length} resolved";
    }
}
