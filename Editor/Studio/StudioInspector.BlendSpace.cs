using System.Globalization;
using System.Numerics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Toy3D.Assets;
using Toy3D.Scenes;
using static Toy3D.Editor.Studio.StudioUI;
using static Toy3D.Editor.Theme.Palette;
using static Toy3D.Editor.Views.EditorUI;

namespace Toy3D.Editor.Studio;

internal sealed partial class StudioInspector
{
    private void BlendPad(StackPanel group, AnimationPlayer player, AssetRecord[] clips)
    {
        var positions = player.BlendPoints;
        var ids = player.BlendClips;
        var pad = new MotionPad(positions) { Tag = "Blend points" };
        pad.MovePoint = (i, point) => Studio.Edit(_ => positions[i] = point);
        group.Children.Add(pad);
        var names = clips.Select(c => c.Path).ToArray();
        group.Children.Add(Note(player.MotionMatching ? "Right / forward speed. Root −1 uses these values for in-place clips." : "Drag a point or enter its X and Y coordinates."));
        for (int i = 0; i < positions.Length; i++)
        {
            int at = i;
            var index = Label($"{i + 1}");
            index.VerticalAlignment = VerticalAlignment.Center;
            index.Foreground = Highlight;
            TextBox Axis(int axis)
            {
                var box = Input(positions[at][axis].ToString("G5", CultureInfo.InvariantCulture),
                    text => Studio.Edit(_ => positions[at][axis] = float.Parse(text, CultureInfo.InvariantCulture)));
                ToolTip.SetTip(box, axis == 0 ? "X coordinate" : "Y coordinate");
                Grid.SetColumn(box, 1 + axis);
                return box;
            }
            var pick = Choice(names, Array.FindIndex(clips, c => c.Id == ids[at]),
                j => Studio.Edit(_ => ids[at] = clips[j].Id));
            var remove = IconButton("Minus", "Remove point", () => Studio.Edit(_ =>
            {
                player.BlendClips = ids.Where((_, j) => j != at).ToArray();
                player.BlendPoints = positions.Where((_, j) => j != at).ToArray();
            }));
            remove.IsEnabled = ids.Length > 3;
            Grid.SetColumn(pick, 3);
            Grid.SetColumn(remove, 4);
            group.Children.Add(new Grid
            {
                ColumnDefinitions = new("17,49,49,*,Auto"), ColumnSpacing = 4,
                Children = { index, Axis(0), Axis(1), pick, remove },
            });
        }
        var add = ActionButton("Add point", () => Studio.Edit(_ =>
        {
            var face = new BlendSpace2D(positions).Triangles[0];
            var center = positions[face.A] / 3 + positions[face.B] / 3 + positions[face.C] / 3;
            player.BlendPoints = [.. positions, center];
            player.BlendClips = [.. ids, clips.FirstOrDefault(c => !ids.Contains(c.Id))?.Id ?? ids[0]];
        }), "Plus");
        add.Tag = "Add blend point";
        add.IsEnabled = ids.Length < AnimationPlayer.MaxBlendClips;
        var clear = ActionButton("Single clip", () => Studio.Edit(_ =>
        {
            player.Clip = ids[0];
            player.BlendClips = [];
            player.BlendPoints = [];
            player.MotionMatching = false;
        }));
        Grid.SetColumn(clear, 1);
        group.Children.Add(new Grid { ColumnDefinitions = new("*,*"), ColumnSpacing = 5, Children = { add, clear } });
    }

    private Action PreviewPad(StackPanel group, AnimationPlayer player)
    {
        var studio = Studio;
        var pad = new MotionPad(player.BlendPoints) { Tag = "Blend pad" };
        var summary = Note("");
        group.Children.Add(pad);
        var chart = AddMotionChart(group, player);
        pad.Scrub = point => studio.Guard(() =>
        {
            if (!player.IsAlive || !player.Blending) return;
            player.OverridePoint(point);
            studio.Redraw();
            Refresh();
        });
        group.Children.Add(summary);
        group.Children.Add(ActionButton("Use animation drivers", () => studio.Guard(() =>
        {
            if (player.Blending) player.OverridePoint(null);
            studio.Redraw();
            Refresh();
        })));
        return Refresh;

        void Refresh()
        {
            pad.IsEnabled = player.Blending;
            if (!player.Blending) return;
            chart?.InvalidateVisual();
            pad.Marker = player.CurrentPoint;
            pad.InvalidateVisual();
            string Line(Guid id, float weight) => id == Guid.Empty ? "" :
                $"\n{Path.GetFileNameWithoutExtension(studio.Assets.Catalog[id].Path)}   {weight:P0}";
            summary.Text = player.MotionMatching ? MotionSummary(player) : $"X  {player.CurrentPoint.X:F2}     Y  {player.CurrentPoint.Y:F2}" +
                Line(player.ActiveClip, player.PrimaryWeight) + Line(player.UpperClip, player.UpperWeight) +
                Line(player.ThirdClip, player.ThirdWeight);
        }
    }

    private sealed class MotionPad : Control
    {
        private static readonly Pen GridLine = new(Rule), Axis = new(Edge), EdgeLine = new(Accent, 1.2), Outline = new(Frame, 2);
        private readonly Vector2[] _points;
        private readonly BlendSpace2D _space;
        private readonly Vector2 _min, _max;
        private int _drag = -1;
        public Action<int, Vector2>? MovePoint;
        public Action<Vector2>? Scrub;
        public Vector2? Marker;

        public MotionPad(Vector2[] points)
        {
            Height = 168;
            ClipToBounds = true;
            _points = points.ToArray();
            _space = new(points);
            _min = points.Aggregate(Vector2.Min);
            _max = points.Aggregate(Vector2.Max);
        }

        private double W => Math.Max(1, Bounds.Width - 52);
        private double H => Bounds.Height - 36;

        private Point Project(Vector2 p) => new(26 + W * ((double)p.X - _min.X) / ((double)_max.X - _min.X),
            18 + H * ((double)_max.Y - p.Y) / ((double)_max.Y - _min.Y));

        private Vector2 Unproject(Point p) => new(
            (float)double.Lerp(_min.X, _max.X, (Math.Clamp(p.X, 0, Bounds.Width) - 26) / W),
            (float)double.Lerp(_max.Y, _min.Y, (Math.Clamp(p.Y, 0, Bounds.Height) - 18) / H));

        protected override void OnPointerPressed(PointerPressedEventArgs e)
        {
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
            var point = e.GetPosition(this);
            if (Scrub != null) Scrub(Unproject(point));
            else
            {
                _drag = Array.FindIndex(_points, p => { var d = Project(p) - point; return d.X * d.X + d.Y * d.Y <= 81; });
                if (_drag < 0) return;
            }
            e.Pointer.Capture(this);
            e.Handled = true;
        }

        protected override void OnPointerMoved(PointerEventArgs e)
        {
            if (e.Pointer.Captured != this) return;
            var next = Unproject(e.GetPosition(this));
            if (_drag >= 0) _points[_drag] = next;
            else Scrub?.Invoke(next);
            InvalidateVisual();
            e.Handled = true;
        }

        protected override void OnPointerReleased(PointerReleasedEventArgs e)
        {
            if (e.Pointer.Captured != this) return;
            int index = _drag;
            _drag = -1;
            e.Pointer.Capture(null);
            if (index >= 0) MovePoint?.Invoke(index, _points[index]);
            e.Handled = true;
        }

        public override void Render(DrawingContext context)
        {
            context.FillRectangle(Inset, new Rect(Bounds.Size), 4);
            for (int i = 0; i <= 8; i++)
            {
                double x = 26 + W * i / 8, y = 18 + H * i / 8;
                context.DrawLine(GridLine, new(x, 8), new(x, Bounds.Height - 8));
                context.DrawLine(GridLine, new(9, y), new(Bounds.Width - 9, y));
            }
            var origin = Project(Vector2.Zero);
            if (origin.X > 0 && origin.X < Bounds.Width)
                context.DrawLine(Axis, new(origin.X, 0), new(origin.X, Bounds.Height));
            if (origin.Y > 0 && origin.Y < Bounds.Height)
                context.DrawLine(Axis, new(0, origin.Y), new(Bounds.Width, origin.Y));
            foreach (var (a, b, c) in _space.Triangles)
            {
                Line(a, b);
                Line(b, c);
                Line(c, a);
            }
            for (int i = 0; i < _points.Length; i++)
            {
                var p = Project(_points[i]);
                context.DrawEllipse(i == _drag ? Green : Highlight, Outline, p, 5, 5);
                var number = new FormattedText($"{i + 1}", CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                    new Typeface(CodeFont), 11, Text);
                context.DrawText(number, new(p.X + 7, p.Y - 13));
            }
            if (Marker is { } value)
            {
                var (f, w) = _space.Sample(value);
                var p = Project(_points[f.A] * w.X + _points[f.B] * w.Y + _points[f.C] * w.Z);
                context.DrawEllipse(null, new Pen(Amber, 2), p, 7, 7);
                context.DrawEllipse(Amber, null, p, 2, 2);
            }
            void Line(int a, int b) => context.DrawLine(EdgeLine, Project(_points[a]), Project(_points[b]));
        }
    }
}
