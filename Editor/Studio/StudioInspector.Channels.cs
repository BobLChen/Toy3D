using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Toy3D.Scenes;
using static Toy3D.Editor.Studio.StudioUI;
using static Toy3D.Editor.Theme.Palette;

namespace Toy3D.Editor.Studio;

internal sealed partial class StudioInspector
{
    private Guid _channelTrack;
    private TimelineChannel _channel;

    private TimelineChannel ChannelPicker(StackPanel rows, TimelineTrack track, int segment, Action<int> select)
    {
        var available = new List<TimelineChannel> { TimelineChannel.All };
        if (track.AnimatePose)
            available.AddRange([TimelineChannel.PositionX, TimelineChannel.PositionY, TimelineChannel.PositionZ,
                TimelineChannel.Rotation, TimelineChannel.ScaleX, TimelineChannel.ScaleY, TimelineChannel.ScaleZ]);
        if (track.AnimateLens && track.Node.Get<Camera>() != null) available.Add(TimelineChannel.FieldOfView);
        if (track.AnimateLight && (track.Node.Get<LocalLight>() != null || track.Node.Get<DirectionalLight>() != null))
            available.AddRange([TimelineChannel.Intensity, TimelineChannel.Red, TimelineChannel.Green, TimelineChannel.Blue]);
        if (_channelTrack != track.Id || !available.Contains(_channel)) _channel = TimelineChannel.All;
        _channelTrack = track.Id;
        var channel = _channel;
        if (available.Count == 1) return channel;
        string Name(TimelineChannel c)
        {
            if (c == TimelineChannel.All) return "All channels";
            return Words(c.ToString()) + (track.EasingAt(segment, c) != null ? "  ·  Custom" : "");
        }
        var picker = Choice(available.Select(Name).ToArray(), available.IndexOf(channel), i =>
        {
            _channel = available[i];
            Studio.Refresh();
        });
        picker.Tag = "Easing channel";
        rows.Children.Add(Field("Channel", picker, 68));
        if (channel is TimelineChannel.All or TimelineChannel.Rotation) return channel;
        void Write(int key, float value) => Studio.Edit(_ => track.SetValue(key, channel, value));
        var overview = new ChannelPlot(track, channel, segment, select, Write) { Tag = "Channel curve" };
        ToolTip.SetTip(overview, "Click to select a segment. Drag a key vertically to change its value.");
        rows.Children.Add(overview);
        var endpoints = new Grid { ColumnDefinitions = new("*,*") };
        for (int column = 0; column < 2; ++column)
        {
            int key = segment + column;
            var value = Input(track.ValueAt(key, channel).ToString("G7", CultureInfo.InvariantCulture), text => Studio.Guard(() =>
            {
                if (!float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out float v) || !float.IsFinite(v))
                    throw new InvalidDataException("Enter a finite key value.");
                Write(key, v);
            }));
            string title = column == 0 ? "From" : "To";
            value.Tag = "Channel " + title;
            var field = Field(title, value, column == 0 ? 44 : 27);
            field.Margin = column == 0 ? new Thickness(0, 0, 5, 0) : new Thickness(5, 0, 0, 0);
            Grid.SetColumn(field, column);
            endpoints.Children.Add(field);
        }
        rows.Children.Add(endpoints);
        return channel;
    }

    private sealed class ChannelPlot : Control
    {
        private static readonly Pen Lattice = new(Rule), Line = new(Highlight, 1.8), Outline = new(Inset, 1.3);
        private readonly double[] _times;
        private readonly float[] _values;
        private readonly System.Numerics.Vector4?[] _handles;
        private readonly int _segment;
        private readonly Action<int> _select;
        private readonly Action<int, float> _write;
        private readonly double _min, _max;
        private int _drag = -1;
        private double _press;
        private float _pending;
        private double W => Math.Max(1, Bounds.Width - 24);
        private double H => Math.Max(1, Bounds.Height - 24);

        public ChannelPlot(TimelineTrack track, TimelineChannel channel, int segment, Action<int> select, Action<int, float> write)
        {
            _segment = segment;
            _select = select;
            _write = write;
            _times = track.Times;
            _values = new float[_times.Length];
            _handles = new System.Numerics.Vector4?[_times.Length - 1];
            for (int i = 0; i < _times.Length; ++i)
            {
                _values[i] = track.ValueAt(i, channel);
                if (i == _handles.Length) continue;
                _handles[i] = track.EasingAt(i, channel) ?? track.EasingAt(i) ??
                    (track.Curve == TimelineCurve.Hold ? null : DefaultHandles(track.Curve));
            }
            double low = _values.Min(), high = _values.Max();
            double extra = low == high ? Math.Max(0.5, Math.Abs(low) * 0.1) : 0;
            _min = low - extra;
            _max = high + extra;
            ClipToBounds = true;
        }

        protected override Size MeasureOverride(Size availableSize) => new(0, 94);
        private Point Key(int index) => new(12 + W * ((_times[index] - _times[0]) / (_times[^1] - _times[0])),
            12 + H * ((_max - (index == _drag ? _pending : _values[index])) / (_max - _min)));

        protected override void OnPointerPressed(PointerPressedEventArgs e)
        {
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
            var p = e.GetPosition(this);
            int segment = 0;
            double nearest = 64;
            for (int i = 0; i < _values.Length; ++i)
            {
                var v = p - Key(i);
                if (v.X >= 0) segment = i;
                double squared = v.X * v.X + v.Y * v.Y;
                if (squared < nearest) { nearest = squared; _drag = i; }
            }
            if (_drag >= 0)
            {
                _pending = _values[_drag];
                _press = p.Y;
                e.Pointer.Capture(this);
                InvalidateVisual();
            }
            else _select(Math.Min(segment, _times.Length - 2));
            e.Handled = true;
        }

        protected override void OnPointerMoved(PointerEventArgs e)
        {
            if (_drag < 0 || e.Pointer.Captured != this) return;
            double movement = (_press - e.GetPosition(this).Y) / H;
            double value = _values[_drag] + movement * (_max - _min);
            if (float.IsFinite((float)value)) _pending = (float)value;
            InvalidateVisual();
            e.Handled = true;
        }

        protected override void OnPointerReleased(PointerReleasedEventArgs e)
        {
            if (_drag < 0 || e.Pointer.Captured != this) return;
            int key = _drag;
            _drag = -1;
            e.Pointer.Capture(null);
            if (_pending != _values[key]) _write(key, _pending);
            else _select(Math.Min(key, _times.Length - 2));
            InvalidateVisual();
            e.Handled = true;
        }

        protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
        {
            _drag = -1;
            InvalidateVisual();
            base.OnPointerCaptureLost(e);
        }

        public override void Render(DrawingContext context)
        {
            if (Bounds.Height < 24 || Bounds.Width < 24) return;
            context.FillRectangle(Inset, new Rect(Bounds.Size), 4);
            double left = Key(_segment).X, right = Key(_segment + 1).X;
            context.FillRectangle(Selected, new Rect(left, 4, right - left, Bounds.Height - 8));
            for (int i = 0; i <= 4; ++i)
            {
                double y = 12 + H * i / 4;
                context.DrawLine(Lattice, new(12, y), new(12 + W, y));
            }
            var path = new StreamGeometry();
            using (var scope = path.Open())
            {
                scope.BeginFigure(Key(0), false);
                for (int i = 0; i < _handles.Length; ++i)
                {
                    var a = Key(i);
                    var b = Key(i + 1);
                    Point Handle(double x, double y) => new(a.X + x * (b.X - a.X), a.Y + y * (b.Y - a.Y));
                    if (_handles[i] is { } p) scope.CubicBezierTo(Handle(p.X, p.Y), Handle(p.Z, p.W), b);
                    else { scope.LineTo(new(b.X, a.Y)); scope.LineTo(b); }
                }
                scope.EndFigure(false);
            }
            context.DrawGeometry(null, Line, path);
            double previous = double.NegativeInfinity;
            for (int i = 0; i < _values.Length; ++i)
            {
                var point = Key(i);
                var tint = i == _segment ? Green : i == _segment + 1 ? Amber : Highlight;
                if (point.X < previous + 5 && tint == Highlight && i != _drag) continue;
                previous = point.X;
                double size = i == _drag ? 5.5 : tint == Highlight ? 3 : 4.5;
                context.DrawEllipse(tint, Outline, point, size, size);
            }
            if (_drag < 0) return;
            var label = new FormattedText(_pending.ToString("G5", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight, new Typeface(CodeFont), 11, Text);
            context.FillRectangle(Inset, new Rect(2, 2, label.Width + 10, label.Height + 4), 3);
            context.DrawText(label, new(7, 4));
        }
    }
}
