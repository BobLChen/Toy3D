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
        RowDefinitions = new("27,*"),
        Children =
        {
            new Border
            {
                BorderBrush = Rule, BorderThickness = new Thickness(0, 0, 0, 1),
                Child = new Grid
                {
                    ColumnDefinitions = new("Auto,Auto,*,Auto"), Margin = new Thickness(9, 0, 3, 0),
                    Children =
                    {
                        Label("Runtime"),
                        new Border
                        {
                            [Grid.ColumnProperty] = 1, Background = Hover, CornerRadius = new CornerRadius(3),
                            Padding = new Thickness(5, 0), Margin = new Thickness(5, 0, 0, 0),
                            VerticalAlignment = VerticalAlignment.Center,
                            Child = new TextBlock
                            {
                                Classes = { "label" }, FontSize = 11, [!TextBlock.TextProperty] = Read(w => w.Messages.Count),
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

    private static Border Message(LogEntry entry) => new()
    {
        BorderBrush = Raised, BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(9, 3),
        Child = new Grid
        {
            ColumnDefinitions = new("Auto,64,*"),
            Children =
            {
                new Glyph { Kind = entry.Level.ToString(), Classes = { "small" }, Margin = new Thickness(0, 0, 7, 0) },
                new TextBlock { [Grid.ColumnProperty] = 1, Classes = { "note" }, FontFamily = CodeFont, Text = entry.Time },
                new SelectableTextBlock
                {
                    [Grid.ColumnProperty] = 2, Text = entry.Message, TextWrapping = TextWrapping.Wrap,
                    VerticalAlignment = VerticalAlignment.Center, Foreground = Text,
                },
            },
        },
    };
}
