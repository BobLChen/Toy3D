using System.ComponentModel;
using System.Numerics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Toy3D.Core.Geometry;
using Toy3D.Editor.ViewModels;
using Toy3D.Scenes;
using static Toy3D.Editor.Theme.Palette;
using Vector = Avalonia.Vector;

namespace Toy3D.Editor.Studio;

internal sealed class StudioOverlay(Workspace host, StudioSession studio, bool grid = false) : Control
{
    private sealed record Handle(int Index, Vector3 Axis, Point Origin, Point Tip, float UnitsPerPixel);
    private sealed record Pose(GameObject Node, Transform3 Local, Matrix4x4 World);

    private static readonly IBrush[] Colors = [Red, Green, Brush.Parse("#72ACFF")];
    private static readonly Vector3[] Directions = [Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ];
    private static readonly Pen Minor = new(Brush.Parse("#302F394E"), 1);
    private static readonly Pen Major = new(Brush.Parse("#66556078"), 1);
    private static readonly Pen WalkableEdge = new(Brush.Parse("#F7BA61"), 1.5);
    private static readonly Pen Portal = new(Brush.Parse("#809CCDFE"), 1);
    private static readonly Pen Jump = new(Amber, 2);
    private static readonly Pen Route = new(Brush.Parse("#55EFBB"), 2);
    private static readonly Pen Outline = new(Brush.Parse("#BECCBCFF"), 1.2);
    private readonly List<Handle> _handles = [];
    private Handle? _axis;
    private Pose[] _poses = [];
    private Point _start;
    private bool _pan, _orbit;
    private float Aspect => (float)(Bounds.Width / Math.Max(1, Bounds.Height));

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        host.PropertyChanged += Changed;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        host.PropertyChanged -= Changed;
        base.OnDetachedFromVisualTree(e);
    }

    private void Changed(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(Workspace.Tool) or nameof(Workspace.ViewRevision) or
            nameof(Workspace.ShowGrid) or nameof(Workspace.Playing) or "") InvalidateVisual();
    }

    public override void Render(DrawingContext drawing)
    {
        _handles.Clear();
        if (studio.Game)
        {
            if (!grid) drawing.DrawRectangle(Brushes.Transparent, null, new Rect(Bounds.Size));
            return;
        }
        if (Bounds.Width < 1 || Bounds.Height < 1) return;
        var camera = studio.View(Aspect);
        if (grid)
        {
            if (!host.ShowGrid) return;
            float step = MathF.Pow(10, MathF.Floor(MathF.Log10(studio.Distance / 4)));
            var center = new Vector3(MathF.Round(studio.Pivot.X / step), 0, MathF.Round(studio.Pivot.Z / step)) * step;
            for (int i = -20; i <= 20; i++)
            {
                var pen = i % 5 == 0 ? Major : Minor;
                var p = center + new Vector3(0, -0.86f, i * step);
                var q = center + new Vector3(i * step, -0.86f, 0);
                Line(p - Vector3.UnitX * (step * 20), p + Vector3.UnitX * (step * 20), pen);
                Line(q - Vector3.UnitZ * (step * 20), q + Vector3.UnitZ * (step * 20), pen);
            }
            return;
        }

        drawing.DrawRectangle(Brushes.Transparent, null, new Rect(Bounds.Size));
        foreach (var marker in studio.Document.Selected)
        {
            if (marker.Get<NavigationLink>() is not { Landing: { } end } link) continue;
            var a = marker.World.Translation;
            var b = end.World.Translation;
            var pen = link.Enabled && marker.ActiveInHierarchy && end.ActiveInHierarchy ? Jump : Portal;
            DrawLink(a, b, link.Motion == LinkMotion.Jump, link.Bidirectional, pen);
        }
        if (studio.Document.Playing)
        {
            foreach (var node in studio.Document.Selected)
            {
                if (node.Get<NavigationGrid>() is not { Enabled: true } surface || !node.ActiveInHierarchy) continue;
                foreach (ref readonly var jump in surface.GeneratedJumps)
                    DrawLink(jump.Start, jump.End, true, jump.Bidirectional, Jump);
                foreach (ref readonly var edge in surface.Edges)
                    Line(edge.Start + Vector3.UnitY * 0.03f, edge.End + Vector3.UnitY * 0.03f, edge.Boundary ? WalkableEdge : Portal);
            }
            foreach (var actor in studio.World.Nodes)
            {
                if (actor.Get<NavigationAgent>() is not { Enabled: true } agent) continue;
                int crossing = 0;
                for (int i = 1; i < agent.Path.Count; i++)
                {
                    if (crossing < agent.Crossings.Count && agent.Crossings[crossing].StartIndex == i - 1)
                    {
                        var step = agent.Crossings[crossing++];
                        DrawLink(step.Start, step.End, step.Motion == LinkMotion.Jump, false, Jump);
                    }
                    else Line(agent.Path[i - 1] + Vector3.UnitY * 0.06f, agent.Path[i] + Vector3.UnitY * 0.06f, Route);
                }
            }
        }
        foreach (var node in studio.Document.Selected)
        {
            if (node.Get<MeshFilter>() is not { } filter || !node.ActiveInHierarchy) continue;
            var low = new Vector3(-0.5f);
            var high = new Vector3(0.5f);
            if (filter.Shape == Primitive.Plane) low.Y = high.Y = 0;
            if (filter.Shape is Primitive.Triangle or Primitive.Quad) low.Z = high.Z = 0;
            if (filter.Shape == Primitive.Imported || filter.Deformed != null)
            {
                var mesh = filter.Deformed;
                if (mesh == null && !studio.Frame.TryGetMesh(filter.Mesh, out mesh)) continue;
                low = mesh.Bounds[0].Min;
                high = mesh.Bounds[0].Max;
                foreach (var part in mesh.Bounds)
                {
                    low = Vector3.Min(low, part.Min);
                    high = Vector3.Max(high, part.Max);
                }
            }
            var matrix = node.World;
            for (int i = 0; i < 8; i++)
            for (int bit = 1; bit <= 4; bit *= 2)
                if ((i & bit) == 0) Line(Corner(i), Corner(i | bit), Outline);
            Vector3 Corner(int index) => Vector3.Transform(new Vector3((index & 1) == 0 ? low.X : high.X,
                (index & 2) == 0 ? low.Y : high.Y, (index & 4) == 0 ? low.Z : high.Z), matrix);
        }
        if (host.Playing || host.Tool == SceneTool.Select || studio.Document.Selected.FirstOrDefault() is not { } selected) return;
        var world = selected.World;
        var pivot = world.Translation;
        if (!Screen(pivot, out var origin)) return;
        for (int i = 0; i < 3; i++)
        {
            var axis = studio.Local ? Vector3.Normalize(Vector3.TransformNormal(Directions[i], world)) : Directions[i];
            if (!Screen(pivot + axis * (studio.Distance * 0.12f), out var end)) continue;
            var direction = (Vector)(end - origin);
            if (direction.Length < 1) continue;
            float units = studio.Distance * 0.12f / (float)direction.Length;
            direction /= direction.Length;
            var tip = origin + direction * 65;
            var brush = Colors[i];
            _handles.Add(new(i, axis, origin, tip, units));
            var pen = new Pen(brush, 2);
            drawing.DrawLine(new Pen(Brush.Parse("#660B1224"), 4), origin, tip);
            drawing.DrawLine(pen, origin, tip);
            if (host.Tool == SceneTool.Move)
            {
                var normal = new Vector(direction.Y, -direction.X);
                drawing.DrawLine(pen, tip, tip - direction * 9 + normal * 4);
                drawing.DrawLine(pen, tip, tip - direction * 9 - normal * 4);
            }
            else if (host.Tool == SceneTool.Scale) drawing.DrawRectangle(brush, null, new Rect(tip.X - 4, tip.Y - 4, 8, 8));
            else drawing.DrawEllipse(Frame, pen, tip, 6, 6);
        }
        drawing.DrawEllipse(Text, new Pen(Frame, 1), origin, 4, 4);

        bool Screen(Vector3 point, out Point screen)
        {
            var clip = Vector4.Transform(new Vector4(point, 1), camera.ViewProjection);
            screen = default;
            if (clip.W <= 0 || clip.Z < 0 || clip.Z > clip.W) return false;
            screen = new((clip.X / clip.W + 1) * 0.5 * Bounds.Width, (clip.Y / clip.W + 1) * 0.5 * Bounds.Height);
            return double.IsFinite(screen.X + screen.Y);
        }

        void DrawLink(Vector3 a, Vector3 b, bool arc, bool reverse, Pen pen)
        {
            float height = arc ? Math.Min(1.5f, (b - a).Length() * 0.4f) : 0;
            Vector3 At(float t) => Vector3.Lerp(a, b, t) + Vector3.UnitY * (0.07f + 4 * height * t * (1 - t));
            for (int i = 0; i < 20; i++) Line(At(i / 20f), At((i + 1) / 20f), pen);
            Arrow(At(0.86f), At(1));
            if (reverse) Arrow(At(0.14f), At(0));

            void Arrow(Vector3 from, Vector3 to)
            {
                if (!Screen(from, out var p) || !Screen(to, out var q)) return;
                var delta = new Vector(p.X - q.X, p.Y - q.Y);
                if (delta.Length < 1) return;
                var dir = delta / delta.Length;
                var wing = new Vector(dir.Y, -dir.X) * 4;
                drawing.DrawLine(pen, q, q + dir * 9 + wing);
                drawing.DrawLine(pen, q, q + dir * 9 - wing);
            }
        }

        void Line(Vector3 a, Vector3 b, Pen pen)
        {
            // Clip lines crossing the near plane before perspective division.
            float za = Vector3.Transform(a, camera.View).Z, zb = Vector3.Transform(b, camera.View).Z;
            if (za > -0.02f && zb > -0.02f) return;
            if (za > -0.02f) a = Vector3.Lerp(a, b, (-0.02f - za) / (zb - za));
            if (zb > -0.02f) b = Vector3.Lerp(b, a, (-0.02f - zb) / (za - zb));
            if (Screen(a, out var start) && Screen(b, out var finish)) drawing.DrawLine(pen, start, finish);
        }
    }

    private Point? _lastPoint;
    private bool GameInput(PointerEventArgs e)
    {
        if (!studio.Game || !studio.Document.Playing || studio.Document.Paused) return false;
        var map = studio.World.Input;
        var point = e.GetPosition(this);
        if (_lastPoint is { } previous)
        {
            map.Delta("Mouse.X", (float)(point.X - previous.X));
            map.Delta("Mouse.Y", (float)(point.Y - previous.Y));
        }
        map.Pointer = new((float)point.X, (float)point.Y);
        _lastPoint = point;
        var buttons = e.GetCurrentPoint(this).Properties;
        map.Set("Mouse.Left", buttons.IsLeftButtonPressed ? 1 : 0);
        map.Set("Mouse.Middle", buttons.IsMiddleButtonPressed ? 1 : 0);
        map.Set("Mouse.Right", buttons.IsRightButtonPressed ? 1 : 0);
        e.Handled = true;
        return true;
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        if (GameInput(e)) studio.World.Input.Delta("Mouse.Wheel", (float)e.Delta.Y);
        else if (!studio.Game) studio.Zoom(e.Delta.Y);
        e.Handled = true;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        if (GameInput(e)) { Focusable = true; Focus(); e.Pointer.Capture(this); return; }
        if (studio.Game) return;
        var buttons = e.GetCurrentPoint(this).Properties;
        _start = e.GetPosition(this);
        _pan = buttons.IsMiddleButtonPressed;
        _orbit = buttons.IsRightButtonPressed || buttons.IsLeftButtonPressed && e.KeyModifiers.HasFlag(KeyModifiers.Alt);
        if (!_pan && !_orbit && buttons.IsLeftButtonPressed)
        {
            _axis = _handles.MinBy(h => Separation(h, _start));
            if (_axis == null || Separation(_axis, _start) > 9)
            {
                _axis = null;
                Guid? selected = studio.Frame.Pick(new((float)(_start.X / Bounds.Width), (float)(_start.Y / Bounds.Height)));
                studio.Select(selected, (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Shift)) != 0);
                if (selected != null && e.ClickCount == 2) studio.Focus();
                return;
            }
            _poses = studio.Roots().Select(n => new Pose(n, n.Transform.Local, n.World)).ToArray();
            studio.Document.BeginEdit();
        }
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    private static double Separation(Handle handle, Point point)
    {
        var axis = (Vector)(handle.Tip - handle.Origin);
        var delta = (Vector)(point - handle.Origin);
        double t = Math.Clamp((axis.X * delta.X + axis.Y * delta.Y) / axis.SquaredLength, 0.2, 1);
        return (axis * t - delta).Length;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        if (GameInput(e)) return;
        Point point = e.GetPosition(this);
        var delta = (Vector)(point - _start);
        if (_pan || _orbit)
        {
            studio.Navigate((float)delta.X, (float)delta.Y, _pan);
            _start = point;
        }
        else if (_axis is { } handle && studio.Document.Editing)
        {
            var axis = (Vector)(handle.Tip - handle.Origin) / 65;
            var amount = (float)(delta.X * axis.X + delta.Y * axis.Y);
            studio.Guard(() =>
            {
                foreach (var pose in _poses)
                {
                    if (host.Tool == SceneTool.Move)
                    {
                        var move = handle.Axis * (amount * handle.UnitsPerPixel);
                        studio.World.SetWorld(pose.Node, pose.World * Matrix4x4.CreateTranslation(move));
                    }
                    else if (host.Tool == SceneTool.Rotate)
                    {
                        var rotated = pose.World * Matrix4x4.CreateFromAxisAngle(handle.Axis, amount * 0.015f);
                        rotated.Translation = pose.World.Translation;
                        studio.World.SetWorld(pose.Node, rotated);
                    }
                    else if (host.Tool == SceneTool.Scale)
                    {
                        var factor = Math.Clamp(MathF.Exp(amount * 0.01f), 0.01f, 100);
                        var scale = Vector3.One + Directions[handle.Index] * (factor - 1);
                        if (studio.Local)
                            pose.Node.Transform.Local = pose.Local with { Scale = pose.Local.Scale * scale };
                        else
                        {
                            var scaled = pose.World * Matrix4x4.CreateScale(scale);
                            scaled.Translation = pose.World.Translation;
                            studio.World.SetWorld(pose.Node, scaled);
                        }
                    }
                }
                studio.Redraw();
            });
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        if (GameInput(e)) { e.Pointer.Capture(null); return; }
        if (_axis != null && studio.Document.Editing)
            studio.Guard(() => { studio.Document.EndEdit(); studio.Refresh(true); });
        e.Pointer.Capture(null);
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        if (_axis != null && studio.Document.Editing)
            studio.Guard(() => { studio.Document.EndEdit(false); studio.Refresh(); });
        _pan = _orbit = false;
        _axis = null;
        _poses = [];
    }
}
