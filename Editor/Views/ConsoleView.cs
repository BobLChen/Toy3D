using Avalonia.Controls.Templates;
using Avalonia.Controls;
using Avalonia.Data.Converters;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia;
using Toy3D.Editor.ViewModels;
using static Toy3D.Editor.Theme.Palette;
using static Toy3D.Editor.Views.EditorUI;

namespace Toy3D.Editor.Views;

public sealed class ConsoleView : WorkspaceView
{
    protected override Control CreateGUI() => new Grid
    {
        RowDefinitions = new("32,*"),
        Children =
        {
            new Border
            {
                BorderBrush = Rule, BorderThickness = new Thickness(0, 0, 0, 1),
                Child = new Grid
                {
                    ColumnDefinitions = new("Auto,Auto,*,Auto"), Margin = new Thickness(14, 0, 6, 0),
                    Children =
                    {
                        Label("Runtime"),
                        new Border
                        {
                            [Grid.ColumnProperty] = 1, Background = Selected, CornerRadius = new CornerRadius(5),
                            Padding = new Thickness(6, 1), Margin = new Thickness(7, 0, 0, 0),
                            VerticalAlignment = VerticalAlignment.Center,
                            Child = new TextBlock
                            {
                                Classes = { "label" }, Foreground = Highlight, FontWeight = FontWeight.SemiBold, [!TextBlock.TextProperty] = Read(w => w.Messages.Count),
                            },
                        },
                        new Button
                        {
                            [Grid.ColumnProperty] = 3, Classes = { "flat" }, Command = Scene.ClearConsoleCommand,
                            [ToolTip.TipProperty] = "Clear console", Content = Row(4, SmallIcon("Clear"), new TextBlock { Text = "Clear" }),
                        },
                    },
                },
            },
            new TextBlock
            {
                [Grid.RowProperty] = 1, Text = "No messages", Classes = { "note" },
                [!IsVisibleProperty] = CompiledBinding.Create((Workspace w) => w.Messages.Count,
                    converter: new FuncValueConverter<int, bool>(count => count == 0)),
                HorizontalAlignment = HorizontalAlignment.Center,
            },
            new ScrollViewer
            {
                [Grid.RowProperty] = 1,
                Content = new ItemsControl
                {
                    ItemsSource = Scene.Messages,
                    ItemTemplate = new FuncDataTemplate<LogEntry>((entry, _) => Message(entry)),
                },
            },
        },
    };

    private static Grid Message(LogEntry entry)
    {
        var (text, fill) = entry.Level switch
        {
            LogLevel.Ready => (Green, "#18332F"),
            LogLevel.Error => (Red, "#402431"),
            _ => (Highlight, "#2D2945"),
        };
        return new Grid
        {
            ColumnDefinitions = new("Auto,61,*"), ColumnSpacing = 14, Margin = new Thickness(14, 4),
            Children =
            {
                new TextBlock { Classes = { "note" }, FontFamily = CodeFont, Text = entry.Time },
                new Border
                {
                    [Grid.ColumnProperty] = 1, Background = Brush.Parse(fill), CornerRadius = new CornerRadius(4),
                    Height = 18, VerticalAlignment = VerticalAlignment.Center,
                    Child = new StackPanel
                    {
                        Orientation = Orientation.Horizontal, Spacing = 4, HorizontalAlignment = HorizontalAlignment.Center,
                        Children =
                        {
                            new Glyph { Kind = entry.Level.ToString(), Width = 12, Height = 12, Foreground = text },
                            new TextBlock
                            {
                                Text = entry.Level.ToString(), Foreground = text, FontSize = 10,
                                FontWeight = FontWeight.Medium, VerticalAlignment = VerticalAlignment.Center,
                            },
                        },
                    },
                },
                new SelectableTextBlock
                {
                    [Grid.ColumnProperty] = 2, Text = entry.Message, TextWrapping = TextWrapping.Wrap,
                    VerticalAlignment = VerticalAlignment.Center, Foreground = entry.Level == LogLevel.Error ? Red : Text,
                },
            },
        };
    }
}
