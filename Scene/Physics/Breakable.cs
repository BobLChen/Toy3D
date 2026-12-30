using System.Numerics;
using Toy3D.Core;
using Toy3D.Core.Geometry;
using Toy3D.Core.Reflection;

namespace Toy3D.Scenes;

/// <summary>Splits a solid box into rigid cells when an impact exceeds the configured impulse.</summary>
[EngineType("Breakable")]
public sealed class Breakable : ScriptComponent
{
    [EngineProperty(Minimum = 0)] public float Threshold { get; set; } = 8;
    [EngineProperty(Minimum = 1, Maximum = 8)] public int Columns { get; set; } = 3;
    [EngineProperty(Minimum = 1, Maximum = 8)] public int Rows { get; set; } = 3;
    [EngineProperty(Minimum = 1, Maximum = 8)] public int Layers { get; set; } = 1;
    [EngineProperty(Minimum = 1, Maximum = 4)] public int FractureLevels { get; set; } = 1;
    [EngineProperty(Minimum = 0, Maximum = 1, Step = 0.05)] public float ChildThresholdScale { get; set; } = 0.5f;
    [EngineProperty(Minimum = 0.001)] public float StaticMass { get; set; } = 10;
    [EngineProperty(Minimum = 0)] public float SeparationSpeed { get; set; } = 1.5f;
    [EngineProperty(Minimum = 0)] public float DebrisSeconds { get; set; } = 10;
    [EngineProperty] public int ImpactLayers { get; set; } = -1;

    [EngineProperty(Hidden = true)] public bool Broken { get; private set; }
    [EngineProperty(Hidden = true)] public GameObject? Debris { get; private set; }
    [EngineProperty(Hidden = true)] private GameObject? FragmentGroup { get; set; }
    private Collider? _collider;
    private MeshRenderer? _renderer;
    [EngineProperty(Hidden = true, Name = "WasVisible")] private bool _visible;
    [EngineProperty(Hidden = true, Name = "DebrisAge")] private double _age;

    private float CellMass(RigidBody? body)
    {
        if (Columns is < 1 or > 8 || Rows is < 1 or > 8 || Layers is < 1 or > 8 ||
            Columns * Rows * Layers is < 2 or > 128 || FractureLevels is < 1 or > 4 ||
            !(Threshold >= 0 && SeparationSpeed >= 0 && DebrisSeconds >= 0 && ChildThresholdScale is >= 0 and <= 1) ||
            !float.IsFinite(Threshold + SeparationSpeed + DebrisSeconds))
            throw new InvalidDataException("Breakable requires 2–128 cells and finite, non-negative parameters.");
        int pieces = Columns * Rows * Layers;
        float mass = body?.Mass ?? StaticMass;
        int leaves = 1;
        for (int i = 0; i < FractureLevels; i++)
        {
            leaves *= pieces;
            if (leaves > 256) throw new InvalidDataException("A fracture tree supports at most 256 final pieces.");
            mass /= pieces;
            if (!(mass >= 0.001f && float.IsFinite(mass))) throw new InvalidDataException("Each piece must weigh at least 1 g.");
        }
        return (body?.Mass ?? StaticMass) / pieces;
    }

    private RigidBody? Body => Node.Get<RigidBody>() is { Enabled: true } body ? body : null;

    public override void Start()
    {
        if (Node.Get<Collider>() is not { IsTrigger: false, Shape: ColliderShape.Box } collider || collider.Enabled == Broken)
            throw new InvalidDataException("Breakable requires a solid box collider, enabled until fracture.");
        if (FragmentGroup != null && (FragmentGroup != Node.Parent || FragmentGroup.Components.Count != 1))
            throw new InvalidDataException("A generated fragment must belong to its debris group.");
        if (!double.IsFinite(_age) || _age < 0 || Debris != null && (!Broken || Debris.Parent != FragmentGroup ||
            SceneWorld.IsDescendant(Node, Debris) || Debris.Scene != Node.Scene ||
            Debris.Components.Count != 1))
            throw new InvalidDataException("Invalid saved fracture state.");
        _ = CellMass(Body);
        _renderer = Node.Get<MeshRenderer>();
        _collider = collider;
        _collider.Entered += Impact;
    }

    private void Impact(Collision hit)
    {
        if (hit.IsTrigger || (ImpactLayers & (1 << hit.Other.Layer)) == 0 || hit.Impulse.Length() < Threshold) return;
        // A dynamic parent has already received the impulse during the solver step.
        Fracture(Body is { IsKinematic: false } ? default : hit.Impulse);
    }

    /// <summary>Optional additional linear impulse, in N·s, shared across all pieces.</summary>
    public void Fracture(Vector3 impulse = default)
    {
        if (Broken || _collider is not { IsAlive: true, Enabled: true } source || !Enabled || !Node.ActiveInHierarchy) return;
        var world = Node.Scene;
        var matrix = Node.World;
        var transform = Transform3.FromMatrix(matrix);
        var body = Body;
        float mass = CellMass(body);
        var drift = impulse / (mass * Columns * Rows * Layers);
        if (!float.IsFinite(drift.LengthSquared())) throw new ArgumentOutOfRangeException(nameof(impulse));
        var step = source.Size / new Vector3(Columns, Rows, Layers);
        var size = Vector3.Abs(step * transform.Scale) * 0.985f;
        var origin = Vector3.Transform(source.Center, matrix);
        _renderer = Node.Get<MeshRenderer>();
        _visible = _renderer is { Enabled: true };
        // Nested debris groups are siblings of their broken fragment. They inherit the
        // root lifetime without inheriting that fragment's dynamic body or scaled pose.
        var group = world.Create(Node.Name + " debris", FragmentGroup);
        try
        {
            for (int z = 0; z < Layers; z++)
            for (int y = 0; y < Rows; y++)
            for (int x = 0; x < Columns; x++)
            {
                var local = source.Center - source.Size * 0.5f + new Vector3(x + 0.5f, y + 0.5f, z + 0.5f) * step;
                var position = Vector3.Transform(local, matrix);
                var piece = world.Create("Fragment", group);
                if (FragmentGroup == null) piece.Transform.Local = new(position, transform.Rotation, size);
                else world.SetWorld(piece, new Transform3(position, transform.Rotation, size).Matrix);
                if (_visible && _renderer != null)
                {
                    world.Add<MeshFilter>(piece).Shape = Primitive.Cube;
                    var renderer = world.Add<MeshRenderer>(piece);
                    renderer.Material = _renderer.Material;
                    renderer.TintOverride = _renderer.TintOverride;
                    renderer.TextureOverride = _renderer.TextureOverride;
                }
                var shape = world.Add<Collider>(piece);
                shape.Layer = source.Layer;
                shape.CollisionMask = source.CollisionMask;
                shape.StaticFriction = source.StaticFriction;
                shape.DynamicFriction = source.DynamicFriction;
                shape.Restitution = source.Restitution;
                var part = world.Add<RigidBody>(piece);
                part.Mass = mass;
                part.Continuous = body?.Continuous ?? true;
                part.UseGravity = body?.UseGravity ?? true;
                part.AngularVelocity = body?.AngularVelocity ?? default;
                var radial = position - origin;
                if (radial.LengthSquared() > 1e-10f) radial = Vector3.Normalize(radial);
                part.LinearVelocity = (body?.VelocityAt(position) ?? default) + drift + radial * SeparationSpeed;
                part.Validate();
                if (FractureLevels > 1)
                {
                    var child = world.Add<Breakable>(piece);
                    child.FragmentGroup = group;
                    child.FractureLevels = FractureLevels - 1;
                    child.ChildThresholdScale = ChildThresholdScale;
                    child.Threshold = Threshold * ChildThresholdScale;
                    child.Columns = Columns;
                    child.Rows = Rows;
                    child.Layers = Layers;
                    child.SeparationSpeed = SeparationSpeed;
                    child.ImpactLayers = ImpactLayers;
                    child.StaticMass = mass;
                    child.DebrisSeconds = 0;
                }
            }
        }
        catch { world.Delete(group); throw; }
        Debris = group;
        _age = 0;
        Broken = true;
        source.Enabled = false;
        if (_renderer != null) _renderer.Enabled = false;
    }

    public override void FixedUpdate(in FrameTime time)
    {
        if (Debris != null && DebrisSeconds > 0 && (_age += time.FixedDeltaSeconds) >= DebrisSeconds) Clear();
    }

    private void Clear()
    {
        if (Debris is { IsAlive: true } group) group.Scene.Delete(group);
        Debris = null;
    }

    public void Repair()
    {
        if (!Broken) return;
        Clear();
        if (_renderer is { IsAlive: true }) _renderer.Enabled = _visible;
        if (_collider is { IsAlive: true }) _collider.Enabled = true;
        _age = 0;
        Broken = false;
    }

    public override void Stop()
    {
        if (_collider == null) return;
        _collider.Entered -= Impact;
        Repair();
        _renderer = null;
        _collider = null;
    }
}
