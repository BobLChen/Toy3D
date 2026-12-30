using System;
using System.Numerics;
using Toy3D.Core;
using Toy3D.Core.Reflection;
using Toy3D.Scenes;

namespace Toy3D.Gameplay;

/// <summary>A third-person camera boom. The focus follows after movement and animation. Obstacles shorten the boom.</summary>
[EngineType("OrbitCamera")]
public sealed class OrbitCamera : PresentationScript
{
    [EngineProperty] public GameObject? Target { get; set; }
    [EngineProperty] public Vector3 Offset { get; set; } = new(0, 0.5f, 0);
    [EngineProperty(Minimum = 1, Maximum = InputActions.MaxPlayers)] public int InputPlayer { get; set; } = 1;
    [EngineProperty] public bool PlayerInput { get; set; } = true;
    [EngineProperty(Minimum = 0.1)] public float Distance { get; set; } = 5;
    [EngineProperty(Minimum = -85, Maximum = 85)] public float Elevation { get; set; } = 20;
    [EngineProperty] public float Azimuth { get; set; }
    [EngineProperty(Minimum = 0)] public float FollowSeconds { get; set; } = 0.12f;
    [EngineProperty(Minimum = 0)] public float LookSpeed { get; set; } = 140;
    [EngineProperty(Minimum = 0.01)] public float Radius { get; set; } = 0.18f;
    [EngineProperty] public int ObstacleLayers { get; set; } = -1;
    public float ActualDistance { get; private set; }
    private Vector3 _focus;
    private bool _first;

    public override void Start() => _first = true;
    public override void LateUpdate(in FrameTime time)
    {
        if (Target is not { IsAlive: true } target) { _first = true; return; }
        if (target.Scene != Node.Scene || SceneWorld.IsDescendant(target, Node) ||
            !(Distance is >= 0.1f and <= 100000 && Elevation is >= -85 and <= 85 && FollowSeconds >= 0 &&
            LookSpeed >= 0 && Radius >= 0.01f && float.IsFinite(MathF.Abs(Azimuth) + FollowSeconds +
                LookSpeed + Radius + Offset.LengthSquared()))) throw new InvalidOperationException("Invalid camera rig.");
        var input = Node.Scene.Input;
        float dt = (float)time.DeltaSeconds;
        if (PlayerInput)
        {
            Azimuth = (Azimuth - input.Axis("LookX", InputPlayer) * LookSpeed * dt) % 360;
            Elevation = Math.Clamp(Elevation + input.Axis("LookY", InputPlayer) * LookSpeed * dt, -85, 85);
            Distance = Math.Clamp(Distance * MathF.Exp(-0.18f * input.Axis("Zoom", InputPlayer)), 0.1f, 100000);
        }
        var orientation = Quaternion.CreateFromYawPitchRoll(float.DegreesToRadians(Azimuth), -float.DegreesToRadians(Elevation), 0);
        var axis = Vector3.Transform(Vector3.UnitZ, orientation);
        float blend = _first || FollowSeconds <= 0 ? 1 : 1 - MathF.Exp(-dt / FollowSeconds);
        _focus = Vector3.Lerp(_focus, target.World.Translation + Offset, blend);
        var blockers = Node.Scene.Physics.Sweep(QueryShape.Sphere(Radius), _focus, axis * Distance,
            ObstacleLayers, false, target.Get<Collider>());
        float limit = blockers.IsEmpty ? Distance : Math.Max(0, blockers[0].Distance - 0.02f);
        ActualDistance = Math.Min(limit, float.Lerp(ActualDistance, Distance, blend));
        var pose = Matrix4x4.CreateFromQuaternion(orientation);
        pose.Translation = _focus + axis * ActualDistance;
        Node.Scene.SetWorld(Node, pose);
        _first = false;
    }
}
