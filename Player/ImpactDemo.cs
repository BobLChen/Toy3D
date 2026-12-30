using System.Numerics;
using Toy3D.Core;
using Toy3D.Core.Geometry;
using Toy3D.Rendering;
using Toy3D.Scenes;
using Toy3D.UI;

/// <summary>Controls for the packaged Impact scene. All motion and contacts come from the scene components.</summary>
internal sealed class ImpactDemo : IDisposable
{
    private readonly record struct Start(RigidBody Body, Transform3 Transform, Vector3 Linear, Vector3 Angular);
    private readonly EngineHost _engine;
    private readonly Start[] _start;
    private readonly Collider _ball;
    private readonly UiCanvas _canvas = new();
    private readonly Action<UiCanvas> _draw;
    public int Hits { get; private set; }

    public ImpactDemo(SceneWorld scene, EngineHost engine)
    {
        _engine = engine;
        _draw = Draw;
        _start = scene.Nodes.Select(n => n.Get<RigidBody>()).OfType<RigidBody>()
            .Select(b => new Start(b, b.Node.Transform.Local, b.LinearVelocity, b.AngularVelocity)).ToArray();
        _ball = scene.Nodes.Single(n => n.Name == "Striker").Get<Collider>()!;
        _ball.Entered += Hit;
    }

    private void Hit(Collision collision)
    {
        if (collision.Other.Node.Get<RigidBody>() == null) return;
        Hits++;
        _canvas.Invalidate();
    }

    public void Replay()
    {
        foreach (var entry in _start)
        {
            entry.Body.Node.Transform.Local = entry.Transform;
            entry.Body.LinearVelocity = entry.Linear;
            entry.Body.AngularVelocity = entry.Angular;
        }
        Hits = 0;
        _engine.Paused = false;
        _canvas.Invalidate();
    }

    public void TogglePause()
    {
        _engine.Paused = !_engine.Paused;
        _canvas.Invalidate();
    }

    public void Step()
    {
        if (!_engine.Paused) TogglePause();
        _engine.Step();
    }

    public void AddTo(SceneFrame frame, int width, int height)
    {
        var size = new Vector2(330, 74);
        float scale = Math.Clamp(Math.Min(width / 940f, height / 530f), 0.4f, 1.25f);
        var place = CanvasPlacement.Screen(new(width, height), size, new Vector2(20 * scale), scale);
        frame.Overlays.Add(place.Layer(_canvas.Render(size, scale, _draw)));
    }

    private void Draw(UiCanvas c)
    {
        var t = c.Theme;
        c.Panel(c.Bounds, t.Panel, 10);
        c.Circle(19, 22, 4, _engine.Paused ? new(255, 194, 78) : t.Accent);
        c.Label(new(32, 8, 150, 26), _engine.Paused ? "Impact   /   Paused" : "Impact   /   PhysX", 16, t.Text, Face.Strong);
        c.Label(new(182, 9, 132, 25), $"{Hits} block contacts", 12, t.Accent, Face.Mono, TextAlign.Right);
        c.Line(16, 39, 314, 39, t.Edge);
        c.Label(new(16, 42, 300, 28), _engine.Paused ? "R  Replay     Space  Resume     .  Step" :
            "R  Replay     Space  Pause      .  Step", 12, t.Muted, Face.Mono);
    }

    public void Dispose()
    {
        _ball.Entered -= Hit;
        _canvas.Dispose();
    }
}
