using System.Globalization;
using System.Numerics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Toy3D.Scenes;
using static Toy3D.Editor.Studio.StudioUI;
using static Toy3D.Editor.Theme.Palette;
using static Toy3D.Editor.Views.EditorUI;

namespace Toy3D.Editor.Studio;

internal sealed partial class StudioInspector
{
    private static readonly Vector4[] Presets =
    [
        new(1f / 3, 1f / 3, 2f / 3, 2f / 3), new(0.42f, 0, 1, 1), new(0, 0, 0.58f, 1),
        new(0.42f, 0, 0.58f, 1), new(0.16f, 1, 0.3f, 1),
    ];

    private void EasingEditor(StackPanel body, TimelineTrack track)
    {
        var times = track.Times;
        int index = Array.BinarySearch(times, Studio.TimelineCursor);
        index = Math.Clamp(index < 0 ? ~index - 1 : index, 0, times.Length - 2);
        var rows = Group(body, "Segment easing", "Keyframe");
        rows.Tag = "Easing editor";
        var segments = Enumerable.Range(0, times.Length - 1)
            .Select(i => $"{times[i]:0.###}   →   {times[i + 1]:0.###} s").ToArray();
        void Select(int i)
        {
            Studio.TimelineCursor = times[i];
            Studio.Refresh();
        }
        var range = Choice(segments, index, Select);
        range.Tag = "Easing segment";
        rows.Children.Add(Field("Segment", range, 68));
        var channel = ChannelPicker(rows, track, index, Select);
        var custom = track.EasingAt(index, channel);
        var effective = custom ?? track.EasingAt(index);
        var controls = effective ?? DefaultHandles(track.Curve);
        bool hold = !effective.HasValue && track.Curve == TimelineCurve.Hold;
        int preset = custom.HasValue ? Array.IndexOf(Presets, controls) + 1 : 0;
        string inherit = channel == TimelineChannel.All ? $"Track · {track.Curve}" : "Use segment";
        string[] options = [inherit, "Linear", "Ease in", "Ease out", "Ease in out", "Quick start"];
        if (custom.HasValue && preset == 0) { preset = options.Length; options = [.. options, "Custom"]; }
        var shape = Choice(options, preset, i =>
        {
            if (i <= Presets.Length) Set(i == 0 ? null : Presets[i - 1]);
        });
        shape.Tag = "Easing preset";
        rows.Children.Add(Field("Shape", shape, 68));
        var curve = new EasingPlot(controls, hold, p => Set(p)) { Tag = "Easing handles" };
        ToolTip.SetTip(curve, hold ? "Choose a shape to override Hold." : "Drag either handle. X is elapsed time, Y is progress.");
        rows.Children.Add(curve);
        if (hold) return;
        rows.Children.Add(Pair("Start", 0, Green));
        rows.Children.Add(Pair("End", 2, Amber));

        void Set(Vector4? next) => Studio.Edit(_ => track.SetEasing(index, channel, next));

        Grid Pair(string title, int first, IBrush tint)
        {
            var name = Label(title);
            name.Foreground = tint;
            var row = new Grid { ColumnDefinitions = new("44,*,*"), Children = { name } };
            for (int j = first; j < first + 2; ++j)
            {
                int component = j;
                var field = Input(controls[j].ToString("0.####", CultureInfo.InvariantCulture), text => Studio.Guard(() =>
                {
                    if (!float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out float value) ||
                        !(value is >= 0 and <= 1)) throw new InvalidDataException("Use a value from 0 to 1.");
                    var next = controls;
                    next[component] = value;
                    Set(next);
                }));
                string axis = j == first ? "X" : "Y";
                field.Tag = $"Easing {title} {axis}";
                var cell = Field(axis, field, 17);
                cell.Margin = new(6, 0, 0, 0);
                Grid.SetColumn(cell, j - first + 1);
                row.Children.Add(cell);
            }
            return row;
        }
    }

    private static Vector4 DefaultHandles(TimelineCurve curve) =>
        curve == TimelineCurve.Linear ? Presets[0] : new Vector4(1f / 3, 0, 2f / 3, 1);

    private sealed class EasingPlot(Vector4 saved, bool hold, Action<Vector4> commit) : Control
    {
        private static readonly Pen Lattice = new(Rule), Guide = new(Edge), Line = new(Highlight, 2.2);
        private static readonly Pen Start = new(Green, 1.3), End = new(Amber, 1.3), Outline = new(Inset, 1.5);
        private readonly Vector4 _saved = saved;
        private Vector4 _controls = saved;
        private int _drag = -1;
        private double W => Math.Max(1, Bounds.Width - 32);
        private double H => Math.Max(1, Bounds.Height - 32);
        private Point Project(double x, double y) => new(16 + W * x, 16 + H * (1 - y));
        private Point Handle(int index) => Project(_controls[index], _controls[index + 1]);
        protected override Size MeasureOverride(Size availableSize) => new(0, 154);

        protected override void OnPointerPressed(PointerPressedEventArgs e)
        {
            if (hold || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
            var p = e.GetPosition(this);
            static double Squared(Point v) => v.X * v.X + v.Y * v.Y;
            double a = Squared(p - Handle(0)), b = Squared(p - Handle(2));
            if (Math.Min(a, b) > 144) return;
            _drag = a < b ? 0 : 2;
            e.Pointer.Capture(this);
            InvalidateVisual();
            e.Handled = true;
        }

        protected override void OnPointerMoved(PointerEventArgs e)
        {
            if (_drag < 0 || e.Pointer.Captured != this) return;
            var p = e.GetPosition(this);
            _controls[_drag] = (float)Math.Clamp((p.X - 16) / W, 0, 1);
            _controls[_drag + 1] = (float)Math.Clamp(1 - (p.Y - 16) / H, 0, 1);
            InvalidateVisual();
            e.Handled = true;
        }

        protected override void OnPointerReleased(PointerReleasedEventArgs e)
        {
            if (_drag < 0 || e.Pointer.Captured != this) return;
            var next = _controls;
            _drag = -1;
            e.Pointer.Capture(null);
            if (next != _saved) commit(next);
            InvalidateVisual();
            e.Handled = true;
        }

        protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
        {
            if (_drag >= 0) { _controls = _saved; _drag = -1; InvalidateVisual(); }
            base.OnPointerCaptureLost(e);
        }

        public override void Render(DrawingContext context)
        {
            context.FillRectangle(Inset, new Rect(Bounds.Size), 4);
            for (int i = 0; i <= 8; i++)
            {
                double t = i / 8.0;
                var pen = i == 4 ? Guide : Lattice;
                context.DrawLine(pen, Project(t, 0), Project(t, 1));
                context.DrawLine(pen, Project(0, t), Project(1, t));
            }
            var a = Project(0, 0);
            var b = Project(1, 1);
            context.DrawLine(Guide, a, b);
            if (hold)
            {
                context.DrawLine(Line, a, Project(1, 0));
                context.DrawLine(Line, Project(1, 0), b);
                return;
            }
            var first = Handle(0);
            var second = Handle(2);
            context.DrawLine(Start, a, first);
            context.DrawLine(End, b, second);
            var path = new StreamGeometry();
            using (var scope = path.Open())
            {
                scope.BeginFigure(a, false);
                scope.CubicBezierTo(first, second, b);
                scope.EndFigure(false);
            }
            context.DrawGeometry(null, Line, path);
            context.DrawEllipse(Highlight, Outline, a, 3.5, 3.5);
            context.DrawEllipse(Highlight, Outline, b, 3.5, 3.5);
            DrawHandle(0, first, Green);
            DrawHandle(2, second, Amber);

            void DrawHandle(int index, Point p, IBrush brush)
            {
                if (_drag == index) context.DrawEllipse(null, new Pen(brush), p, 8, 8);
                context.DrawEllipse(brush, Outline, p, 5.5, 5.5);
            }
        }
    }
}
