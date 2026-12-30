using System.Numerics;
using Silk.NET.Input;
using Toy3D.Scenes;

internal sealed class CoastControls
{
    public RenderControls Controls { get; }
    private readonly Transform _camera;
    private readonly Vector3 _home;
    private readonly Quaternion _orientation;
    private readonly Coast _world;
    private readonly SunAndSky? _sky;
    private readonly CoastFilm? _film;
    private readonly CoastLighting? _lighting;
    private float _yaw, _pitch;

    private CoastControls(SceneWorld scene, Coast coast, Transform camera)
    {
        Controls = new(scene, coast);
        _world = coast;
        _camera = camera;
        _home = camera.Position;
        _orientation = camera.Rotation;
        _sky = Find<SunAndSky>(scene);
        _film = Find<CoastFilm>(scene);
        _lighting = Find<CoastLighting>(scene);
        Console.WriteLine($"{scene.Settings.Name} · WASD/QE fly · arrows look · Home reset · F5 weather · F6 time · F7 shadows · " +
            "F8 AO · G ray GI · F9 debug · F10 upscale · F11 frame generation · F12 pause environment");
    }

    private static T? Find<T>(SceneWorld scene) where T : Component =>
        scene.Nodes.Where(n => n.ActiveInHierarchy).Select(n => n.Get<T>()).FirstOrDefault(c => c?.Enabled == true);

    public static CoastControls? Create(SceneWorld? scene) =>
        scene?.Settings.MainCamera is { } camera && Find<Coast>(scene) is { } coast ?
            new CoastControls(scene, coast, camera.Node.Transform) : null;

    public bool Press(Key key)
    {
        switch (key)
        {
            case Key.Home:
                _camera.Position = _home;
                _camera.Rotation = _orientation;
                _yaw = _pitch = 0;
                break;
            case Key.F5 when _sky != null: _sky.Weather = Next(_sky.Weather); break;
            case Key.F6 when _sky != null: _sky.Hour = (_sky.Hour + 3) % 24; break;
            case Key.F7 when _lighting != null: _lighting.Shadows = Next(_lighting.Shadows); break;
            case Key.F8 when _lighting != null: _lighting.Occlusion = Next(_lighting.Occlusion); break;
            case Key.G when _lighting != null: Controls.Set(RenderFeature.GI, !Controls.Enabled(RenderFeature.GI)); break;
            case Key.F9: _world.DebugFeature = RenderFeature.None; _world.View = Next(_world.View); break;
            case Key.F10 when _film != null: _film.Reconstruction = Next(_film.Reconstruction); break;
            case Key.F11 when _film != null:
                Controls.Set(RenderFeature.FrameGeneration, !Controls.Enabled(RenderFeature.FrameGeneration));
                break;
            case Key.F12: _world.Animate = !_world.Animate; break;
            default: return false;
        }
        if (key == Key.F5 && _sky != null) RenderingParameters.EnableSelection(_world, _sky.Weather);
        if (key == Key.F7 && _lighting != null) RenderingParameters.EnableSelection(_world, _lighting.Shadows);
        if (key == Key.F8 && _lighting != null) RenderingParameters.EnableSelection(_world, _lighting.Occlusion);
        if (key == Key.F10 && _film != null) RenderingParameters.EnableSelection(_world, _film.Reconstruction);
        Console.WriteLine($"[{_world.Node.Scene.Settings.Name}] {_sky?.Weather} at {_sky?.Hour:F2} · {_lighting?.Shadows} · {_lighting?.Occlusion} · Ray GI={_lighting?.RayGI} · " +
            $"{_world.View} · requested {_film?.Reconstruction} · frame generation={_film?.FrameGeneration} · animate={_world.Animate}");

        return true;

        static T Next<T>(T value) where T : struct, Enum
        {
            var options = Enum.GetValues<T>();
            return options[(Array.IndexOf(options, value) + 1) % options.Length];
        }
    }

    public void Fly(IKeyboard keyboard, float seconds, bool look)
    {
        float dt = Math.Min(seconds, 0.1f);
        float yaw = Axis(Key.Left, Key.Right), pitch = Axis(Key.Up, Key.Down);
        if (look && (yaw != 0 || pitch != 0))
        {
            _yaw += yaw * dt;
            _pitch = Math.Clamp(_pitch + pitch * dt, -1.5f, 1.5f);
            _camera.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, _yaw) * _orientation *
                Quaternion.CreateFromAxisAngle(Vector3.UnitX, _pitch);
        }
        var move = new Vector3(Axis(Key.D, Key.A), 0, Axis(Key.S, Key.W));
        var velocity = Vector3.Transform(move, _camera.Rotation) + Vector3.UnitY * Axis(Key.E, Key.Q);
        float speed = keyboard.IsKeyPressed(Key.ShiftLeft) ? 80 : 7;
        if (velocity != Vector3.Zero) _camera.Position += Vector3.Normalize(velocity) * dt * speed;

        int Axis(Key positive, Key negative) =>
            (keyboard.IsKeyPressed(positive) ? 1 : 0) - (keyboard.IsKeyPressed(negative) ? 1 : 0);
    }
}
