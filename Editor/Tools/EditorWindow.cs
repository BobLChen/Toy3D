using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Toy3D.Editor.ViewModels;

namespace Toy3D.Editor;

[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class MenuItemAttribute(string path, [CallerFilePath] string sourceFile = "") : Attribute
{
    public string Path { get; } = path;
    internal string SourceFile { get; } = sourceFile;
}

/// <summary>A C# tool in the Tools menu. Each successful reload creates a fresh instance.</summary>
public abstract class EditorWindow
{
    private StackPanel _container = null!;
    private Action<string> _error = null!;
    private Dictionary<string, object> _values = [];
    private bool _closed;

    protected Workspace Scene { get; private set; } = null!;
    protected internal StackPanel Root { get; } = new() { Spacing = 6, Margin = new Thickness(12, 10) };

    public abstract void CreateGUI();
    protected virtual void OnDisable() { }

    protected void Log(string message) => Scene.Log(message);

    protected T Add<T>(T control) where T : Control
    {
        _container.Children.Add(control);
        return control;
    }

    protected void Row(Action content)
    {
        var parent = _container;
        _container = Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 });
        try { content(); }
        finally { _container = parent; }
    }

    protected TextBlock Label(string text) => Add(new TextBlock { Text = text, Classes = { "label" } });

    protected Button Button(string text, Action clicked, bool primary = false)
    {
        var button = Add(new Button { Content = text, Classes = { "flat", "toolAction" } });
        button.Classes.Set("primary", primary);
        button.Click += (_, _) => Invoke(clicked);
        return button;
    }

    protected NumericUpDown NumberField(string label, decimal value, decimal minimum, decimal maximum,
        decimal increment = 1, Action<decimal>? changed = null)
    {
        var input = new NumericUpDown
        {
            Width = 72, Minimum = minimum, Maximum = maximum, Increment = increment,
            Value = Math.Clamp(Read(label, value), minimum, maximum),
        };
        input.ValueChanged += (_, e) =>
        {
            if (e.NewValue is decimal number) Write(label, number, changed);
        };
        Field(label, input);
        return input;
    }

    protected TextBox TextField(string label, string value, Action<string>? changed = null)
    {
        var input = new TextBox { Classes = { "search" }, Text = Read(label, value), MinWidth = 142 };
        var last = input.Text;
        input.TextChanged += (_, _) =>
        {
            if (input.Text == last) return;
            last = input.Text;
            Write(label, last ?? "", changed);
        };
        Field(label, input);
        return input;
    }

    protected CheckBox Toggle(string label, bool value, Action<bool>? changed = null)
    {
        var input = Add(new CheckBox { Content = label, IsChecked = Read(label, value), MinHeight = 22 });
        input.IsCheckedChanged += (_, _) => Write(label, input.IsChecked == true, changed);
        return input;
    }

    private void Field(string label, Control input) => Row(() =>
    {
        Label(label).MinWidth = 52;
        Add(input);
    });

    // Only host-owned scalar values cross the assembly boundary, never old controls or delegates.
    private T Read<T>(string key, T fallback) => _values.GetValueOrDefault(key) is T value ? value : fallback;

    private void Write<T>(string key, T value, Action<T>? changed) where T : notnull
    {
        _values[key] = value;
        if (changed != null) Invoke(() => changed(value));
    }

    private void Invoke(Action action)
    {
        if (_closed) return;
        try { action(); }
        catch (Exception ex) { _error(ex.GetBaseException().Message); }
    }

    internal void Build(Workspace scene, EditorWindow? previous, Action<string> error)
    {
        Scene = scene;
        _container = Root;
        _error = error;
        if (previous != null) _values = new(previous._values);
        CreateGUI();
    }

    internal void Disable()
    {
        if (_closed) return;
        _closed = true;
        try { OnDisable(); }
        catch (Exception ex) { _error(ex.GetBaseException().Message); }
    }
}
