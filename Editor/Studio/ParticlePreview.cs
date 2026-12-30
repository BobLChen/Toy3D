using System.Numerics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using Toy3D.Core;
using Toy3D.Scenes;
using static Toy3D.Editor.Theme.Palette;

namespace Toy3D.Editor.Studio;

/// <summary>Project a bounded run of the real simulator. Preview owns no GPU, audio or physics device.</summary>
internal sealed class ParticlePreview : Control, IDisposable
{
    private readonly SceneWorld _scene = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1.0 / 30) };
    private readonly ParticleEmitter _emitter;
    private readonly Point[] _points = new Point[512];
    private readonly Dictionary<uint, IBrush> _colors = [];
    private readonly Pen _grid = new(Rule);
    public int Live => _emitter.Live.Length;
    public int Spawn => _emitter.SpawnInstructions;
    public int UpdateCount => _emitter.UpdateInstructions;
    public bool Paused { get; set; }

    public ParticlePreview(ParticleEmitter source)
    {
        Height = 196;
        ClipToBounds = true;
        var e = _emitter = _scene.Add<ParticleEmitter>(_scene.Create("Preview"));
        e.Capacity = Math.Min(source.Capacity, _points.Length);
        e.Seed = source.Seed;
        e.Rate = source.Rate;
        e.Burst = source.Burst;
        e.StartColor = source.StartColor;
        e.EndColor = source.EndColor;
        e.StartSize = source.StartSize;
        e.EndSize = source.EndSize;
        e.Spread = source.Spread;
        e.Acceleration = source.Acceleration;
        e.LaunchVelocity = source.LaunchVelocity;
        e.Lifetime = source.Lifetime;
        _timer.Tick += (_, _) =>
        {
            if (Paused || !IsEffectivelyVisible) return;
            if (Live == 0 && e.Rate == 0) e.Emit(e.Burst == 0 ? 80 : e.Burst);
            Tick();
            InvalidateVisual();
        };
    }

    private void Tick() => _emitter.Update(new FrameTime(0, 1.0 / 30, 0, 0, 0));

    public void Restart(ParticleNode[] nodes)
    {
        _timer.Stop();
        _colors.Clear();
        _emitter.Stop();
        _emitter.SetGraph(nodes);
        _emitter.Start();
        if (_emitter.Rate == 0 && _emitter.Burst == 0) _emitter.Emit(80);
        int steps = (int)(Math.Min(1.3, _emitter.Lifetime * (_emitter.Rate > 0 ? 0.95 : 0.35)) * 30);
        for (int i = 0; i < steps; ++i) Tick();
        _timer.Start();
        InvalidateVisual();
    }

    public override void Render(DrawingContext c)
    {
        var rect = new Rect(Bounds.Size);
        c.FillRectangle(Inset, rect, 5);
        double width = rect.Width, height = rect.Height;
        if (width < 24 || height < 24) return;
        var live = _emitter.Live;
        double left = -0.5, right = 0.5, top = -0.5, bottom = 0.5;
        for (int i = 0; i < live.Length; ++i)
        {
            var p = live[i].Position;
            var point = _points[i] = new Point(p.X * 0.92 - p.Z * 0.39, -p.Y * 0.8 + (p.Z * 0.92 + p.X * 0.39) * 0.6);
            left = Math.Min(point.X, left);
            right = Math.Max(point.X, right);
            top = Math.Min(point.Y, top);
            bottom = Math.Max(point.Y, bottom);
        }
        double scale = Math.Min((width - 24) / (right - left), (height - 24) / (bottom - top));
        var origin = new Point((width - (left + right) * scale) * 0.5, (height - (top + bottom) * scale) * 0.5);
        c.DrawLine(_grid, new(0, origin.Y), new(width, origin.Y));
        c.DrawLine(_grid, new(origin.X, 0), new(origin.X, height));
        for (int i = 0; i < live.Length; ++i)
        {
            var (size, rgba) = _emitter.Appearance(i);
            if (size <= 0 || rgba.W <= 0) continue;
            var v = Vector4.Clamp(rgba, Vector4.Zero, Vector4.One);
            static uint Byte(float x) => (uint)MathF.Round(float.Clamp(x, 0, 1) * 31) * 8;
            uint color = (Byte(v.W) << 24) | (Byte(MathF.Sqrt(v.X)) << 16) | (Byte(MathF.Sqrt(v.Y)) << 8) | Byte(MathF.Sqrt(v.Z));
            if (!_colors.TryGetValue(color, out var brush))
            {
                if (_colors.Count >= 2048) _colors.Clear();
                _colors[color] = brush = new SolidColorBrush(Color.FromUInt32(color));
            }
            double radius = Math.Clamp(size * scale * 0.5, 0.75, 14);
            c.DrawEllipse(brush, null, origin + (Avalonia.Vector)_points[i] * scale, radius, radius);
        }
    }

    public void Dispose()
    {
        _timer.Stop();
        _emitter.Stop();
        _scene.Dispose();
    }
}
