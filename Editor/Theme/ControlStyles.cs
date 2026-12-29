using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Toy3D.Editor.Views;
using static Avalonia.Styling.Selectors;
using static Toy3D.Editor.Theme.Palette;

namespace Toy3D.Editor.Theme;

internal static class ControlStyles
{
    internal static Style For(Func<Selector?, Selector> selector, params (AvaloniaProperty Property, object Value)[] values)
    {
        var style = new Style(selector);
        foreach (var (property, value) in values) style.Setters.Add(new Setter(property, value));
        return style;
    }

    public static void Apply(Styles styles)
    {
        styles.Add(For(s => Or(s.Is<Window>(), s.Is<UserControl>(), s.OfType<MenuItem>(), s.OfType<ToolTip>(), s.OfType<Menu>()),
            (TemplatedControl.FontFamilyProperty, EditorFont),
            (TemplatedControl.FontSizeProperty, EditorUI.SizeResource("EditorFontSize"))));
        styles.Add(For(s => s.OfType<Window>().Class("toolDialog"),
            (Window.BackgroundProperty, Surface), (Window.ForegroundProperty, Text)));
        styles.Add(For(s => s.OfType<Glyph>(),
            (Glyph.WidthProperty, 16d), (Glyph.HeightProperty, 16d),
            (Glyph.VerticalAlignmentProperty, VerticalAlignment.Center),
            (Glyph.HorizontalAlignmentProperty, HorizontalAlignment.Center)));
        styles.Add(For(s => s.OfType<Glyph>().Class("small"), (Glyph.WidthProperty, 15d), (Glyph.HeightProperty, 15d)));
        foreach (var (kind, color) in new[] { ("Code", Highlight), ("Vertex", Green), ("Ready", Green), ("Fragment", Purple),
                     ("Json", Amber), ("Info", Highlight), ("Error", Red) })
            styles.Add(For(s => s.OfType<Glyph>().PropertyEquals(Glyph.KindProperty, kind), (Glyph.ForegroundProperty, color)));

        styles.Add(For(s => Or(s.OfType<TextBlock>().Class("label"), s.OfType<TextBlock>().Class("section"),
                s.OfType<TextBlock>().Class("note")),
            (TextBlock.VerticalAlignmentProperty, VerticalAlignment.Center),
            (TextBlock.FontSizeProperty, EditorUI.SizeResource("EditorFontSize")),
            (TextBlock.ForegroundProperty, Secondary)));
        styles.Add(For(s => s.OfType<TextBlock>().Class("section"),
            (TextBlock.FontSizeProperty, EditorUI.SizeResource("SectionFontSize")),
            (TextBlock.FontWeightProperty, FontWeight.SemiBold), (TextBlock.ForegroundProperty, Text)));
        styles.Add(For(s => s.OfType<TextBlock>().Class("note"), (TextBlock.ForegroundProperty, Muted)));
        styles.Add(For(s => s.OfType<Border>().Class("divider"),
            (Border.WidthProperty, 1d), (Border.HeightProperty, 16d),
            (Border.MarginProperty, new Thickness(7, 0)), (Border.BackgroundProperty, Edge)));
        styles.Add(For(s => s.OfType<Border>().Class("group"),
            (Border.BackgroundProperty, Inset), (Border.BorderBrushProperty, Edge),
            (Border.BorderThicknessProperty, new Thickness(1)), (Border.CornerRadiusProperty, new CornerRadius(8)),
            (Border.PaddingProperty, new Thickness(3))));
        Buttons(styles);
        Fields(styles);
        GroupHeaders(styles);
    }

    private static void Buttons(Styles styles)
    {
        static Selector Flat(Selector? s) => s.OfType<Button>().Class("flat");
        static Selector Toggle(Selector? s) => s.OfType<ToggleButton>().Class("flat");
        static Selector Presenter(Selector s) => s.Template().OfType<ContentPresenter>();

        styles.Add(For(s => Or(Flat(s), Toggle(s)),
            (Button.PaddingProperty, new Thickness(9, 0)), (Button.HeightProperty, ToolButtonSize),
            (Button.MinHeightProperty, 0d), (Button.MinWidthProperty, 0d),
            (Button.CornerRadiusProperty, new CornerRadius(5)), (Button.BackgroundProperty, Brushes.Transparent),
            (Button.BorderThicknessProperty, new Thickness(0)), (Button.ForegroundProperty, Secondary),
            (Button.HorizontalContentAlignmentProperty, HorizontalAlignment.Center),
            (Button.VerticalContentAlignmentProperty, VerticalAlignment.Center)));
        styles.Add(For(s => s.OfType<ContentControl>().Class("quickActions").Descendant().OfType<Button>().Class("flat"),
            (Button.BackgroundProperty, Raised), (Button.HeightProperty, FieldHeight),
            (Button.BorderBrushProperty, Edge), (Button.BorderThicknessProperty, new Thickness(1)),
            (Button.ForegroundProperty, Text)));
        styles.Add(For(s => Flat(s).Class("toolAction"),
            (Button.HeightProperty, FieldHeight), (Button.PaddingProperty, new Thickness(11, 0)),
            (Button.ForegroundProperty, Text), (Button.BackgroundProperty, Raised),
            (Button.BorderBrushProperty, Edge), (Button.BorderThicknessProperty, new Thickness(1))));
        styles.Add(For(s => Flat(s).Class("toolAction").Class("primary"),
            (Button.BackgroundProperty, Highlight), (Button.ForegroundProperty, Frame),
            (Button.BorderThicknessProperty, new Thickness(0))));
        styles.Add(For(s => Or(Flat(s).Class("tool"), Toggle(s).Class("tool")),
            (Button.WidthProperty, ToolButtonSize), (Button.PaddingProperty, new Thickness(0))));
        styles.Add(For(s => Or(Flat(s).Class("row"), Toggle(s).Class("row")),
            (Button.HorizontalAlignmentProperty, HorizontalAlignment.Stretch),
            (Button.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch),
            (Button.ForegroundProperty, Text)));
        styles.Add(For(s => Or(Presenter(Flat(s).Class(":pointerover")), Presenter(Toggle(s).Class(":pointerover"))),
            (ContentPresenter.BackgroundProperty, Hover), (ContentPresenter.ForegroundProperty, Text)));
        styles.Add(For(s => Or(Presenter(Flat(s).Class(":pressed")), Presenter(Toggle(s).Class(":checked")),
                Presenter(Flat(s).Class("selected"))),
            (ContentPresenter.BackgroundProperty, Selected), (ContentPresenter.ForegroundProperty, Highlight)));
        styles.Add(For(s => Presenter(Flat(s).Class("asset").Class("selected")),
            (ContentPresenter.BorderBrushProperty, Accent), (ContentPresenter.ForegroundProperty, Text)));
        styles.Add(For(s => Presenter(Flat(s).Class(":disabled")),
            (ContentPresenter.BackgroundProperty, Brushes.Transparent),
            (ContentPresenter.ForegroundProperty, Brush.Parse("#75788A"))));
    }

    private static void Fields(Styles styles)
    {
        static Selector Search(Selector? s) => s.OfType<TextBox>().Class("search");
        static Selector Combo(Selector? s) => s.OfType<ComboBox>().Class("field");

        styles.Add(For(s => Or(s.OfType<NumericUpDown>(), Combo(s), Search(s)),
            (TemplatedControl.HorizontalAlignmentProperty, HorizontalAlignment.Stretch),
            (TemplatedControl.HeightProperty, FieldHeight), (TemplatedControl.MinHeightProperty, 0d),
            (TemplatedControl.BackgroundProperty, Raised), (TemplatedControl.BorderBrushProperty, Rule),
            (TemplatedControl.BorderThicknessProperty, new Thickness(1)),
            (TemplatedControl.CornerRadiusProperty, new CornerRadius(5)),
            (TemplatedControl.FontSizeProperty, EditorUI.SizeResource("EditorFontSize")),
            (TemplatedControl.ForegroundProperty, Text), (TemplatedControl.PaddingProperty, new Thickness(8, 0))));
        styles.Add(For(Search, (TextBox.BackgroundProperty, Inset), (TextBox.VerticalContentAlignmentProperty, VerticalAlignment.Center),
            (TextBox.PlaceholderForegroundProperty, Secondary)));
        styles.Add(For(Combo, (ComboBox.VerticalContentAlignmentProperty, VerticalAlignment.Center)));
        styles.Add(For(s => s.OfType<NumericUpDown>(),
            (NumericUpDown.VerticalContentAlignmentProperty, VerticalAlignment.Center),
            (NumericUpDown.ShowButtonSpinnerProperty, false), (NumericUpDown.ClipValueToMinMaxProperty, true),
            (NumericUpDown.TextAlignmentProperty, TextAlignment.Left), (NumericUpDown.FontFamilyProperty, CodeFont)));
        styles.Add(For(s => Or(s.OfType<NumericUpDown>().Class(":pointerover"), Combo(s).Class(":pointerover"),
                Search(s).Class(":pointerover")), (TemplatedControl.BorderBrushProperty, Muted)));
        styles.Add(For(s => Or(s.OfType<NumericUpDown>().Class(":focus-within"), Search(s).Class(":focus-within")),
            (TemplatedControl.BorderBrushProperty, Highlight)));
    }

    private static void GroupHeaders(Styles styles)
    {
        static Selector HeaderButton(Selector? s) => s.OfType<ToggleButton>().Class("groupHeader");

        styles.Add(For(HeaderButton,
            (ToggleButton.HeightProperty, 33d), (ToggleButton.MinHeightProperty, 0d),
            (ToggleButton.HorizontalAlignmentProperty, HorizontalAlignment.Stretch),
            (ToggleButton.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch),
            (ToggleButton.VerticalContentAlignmentProperty, VerticalAlignment.Center),
            (ToggleButton.TemplateProperty, new FuncControlTemplate<ToggleButton>(GroupHeader))));
        styles.Add(For(s => HeaderButton(s).Class(":checked").Template().OfType<Glyph>().Name("Arrow"),
            (Glyph.RenderTransformProperty, new RotateTransform(90))));
        styles.Add(For(s => HeaderButton(s).Template().OfType<Border>().Name("Bar"),
            (Border.BackgroundProperty, Surface)));
        styles.Add(For(s => HeaderButton(s).Class(":pointerover").Template().OfType<Border>().Name("Bar"),
            (Border.BackgroundProperty, Raised)));
    }

    private static Control GroupHeader(ToggleButton button, INameScope scope) => new Border
    {
        Name = "Bar", BorderBrush = Rule,
        BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(13, 0),
        Child = new Grid
        {
            ColumnDefinitions = new("*,Auto"),
            Children =
            {
                new Glyph { [Grid.ColumnProperty] = 1, Name = "Arrow", Kind = "Right", Width = 14, Height = 14, Foreground = Muted },
                new ContentPresenter
                {
                    Margin = new Thickness(1, 0, 0, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                    [!ContentPresenter.ContentProperty] = new TemplateBinding(ContentControl.ContentProperty),
                },
            },
        },
    };
}
