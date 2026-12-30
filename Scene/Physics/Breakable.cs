using System.Numerics;
using Toy3D.Assets;
using Toy3D.Core;
using Toy3D.Core.Geometry;
using Toy3D.Core.Reflection;

namespace Toy3D.Scenes;

/// <summary>Splits a box or imported solid into rigid pieces when an impact exceeds the configured impulse.</summary>
[EngineType("Breakable")]
public sealed class Breakable : ScriptComponent
{
    [EngineProperty(Minimum = 0)] public float Threshold { get; set; } = 8;
    [EngineProperty(Minimum = 1, Maximum = 8)] public int Columns { get; set; } = 3;
    [EngineProperty(Minimum = 1, Maximum = 8)] public int Rows { get; set; } = 3;
    [EngineProperty(Minimum = 1, Maximum = 8)] public int Layers { get; set; } = 1;
    [EngineProperty(Minimum = 2, Maximum = 64)] public int MeshPieces { get; set; } = 8;
    [EngineProperty] public bool Precompute { get; set; }
    [EngineProperty] public int FractureSeed { get; set; } = 17;
    [EngineProperty] public Vector4 InteriorTint { get; set; } = new(0.8f, 0.5f, 0.25f, 1);
    [EngineProperty(Minimum = 1, Maximum = 4)] public int FractureLevels { get; set; } = 1;
    [EngineProperty(Minimum = 0, Maximum = 1, Step = 0.05)] public float ChildThresholdScale { get; set; } = 0.5f;
    [EngineProperty(Minimum = 0.001)] public float StaticMass { get; set; } = 10;
    [EngineProperty(Minimum = 0)] public float SeparationSpeed { get; set; } = 1.5f;
    [EngineProperty(Minimum = 0)] public float DebrisSeconds { get; set; } = 10;
    [EngineProperty] public int ImpactLayers { get; set; } = -1;

    [EngineProperty(Hidden = true)] public bool Broken { get; private set; }
    [EngineProperty(Hidden = true)] public GameObject? Debris { get; private set; }
    [EngineProperty(Hidden = true)] private GameObject? FragmentGroup { get; set; }
    private sealed record Prepared(Guid Asset, string Revision, int Seed, Vector4 Tint, MeshSlicer.Shard[] Shards);
    private Prepared? _prepared;
    public long PreparedBytes => _prepared?.Shards.Sum(s => s.Piece.Mesh.Vertices.LongLength * 32 +
        s.Piece.Mesh.Indices.LongLength * sizeof(uint)) ?? 0;
    private Collider? _collider;
    private MeshRenderer? _renderer;
    [EngineProperty(Hidden = true, Name = "WasVisible")] private bool _visible;
    [EngineProperty(Hidden = true, Name = "DebrisAge")] private double _age;

    public bool Imported => Node.Get<Collider>()?.Shape is ColliderShape.ConvexHull or ColliderShape.TriangleMesh;
    private int PieceCount => Imported ? MeshPieces : Columns * Rows * Layers;

    private float TotalMass(RigidBody? body)
    {
        if (Imported && (MeshPieces is < 2 or > 64 || !float.IsFinite(InteriorTint.LengthSquared())))
            throw new InvalidDataException("Use 2–64 mesh pieces and a finite interior color.");
        if (!Imported && (Columns is < 1 or > 8 || Rows is < 1 or > 8 || Layers is < 1 or > 8 ||
            Columns * Rows * Layers is < 2 or > 128) || FractureLevels is < 1 or > 4 ||
            !(Threshold >= 0 && SeparationSpeed >= 0 && DebrisSeconds >= 0 && ChildThresholdScale is >= 0 and <= 1) ||
            !float.IsFinite(Threshold + SeparationSpeed + DebrisSeconds))
            throw new InvalidDataException("Breakable requires 2–128 cells and finite, non-negative parameters.");
        int pieces = PieceCount;
        float mass = body?.Mass ?? StaticMass;
        int leaves = 1;
        for (int i = 0; i < FractureLevels; i++)
        {
            leaves *= pieces;
            if (leaves > 256) throw new InvalidDataException("A fracture tree supports at most 256 final pieces.");
            mass /= pieces;
            if (!(mass >= 0.001f && float.IsFinite(mass))) throw new InvalidDataException("Each piece must weigh at least 1 g.");
        }
        return body?.Mass ?? StaticMass;
    }

    private RigidBody? Body => Node.Get<RigidBody>() is { Enabled: true } body ? body : null;

    public override void Start()
    {
        if (Node.Get<Collider>() is not { IsTrigger: false } collider || collider.Enabled == Broken ||
            !Imported && collider.Shape != ColliderShape.Box)
            throw new InvalidDataException("Breakable requires a solid box or mesh collider, enabled until fracture.");
        if (FragmentGroup != null && (FragmentGroup != Node.Parent || FragmentGroup.Components.Count != 1))
            throw new InvalidDataException("A generated fragment must belong to its debris group.");
        if (!double.IsFinite(_age) || _age < 0 || Debris != null && (!Broken || Debris.Parent != FragmentGroup ||
            SceneWorld.IsDescendant(Node, Debris) || Debris.Scene != Node.Scene ||
            Debris.Components.Count != 1))
            throw new InvalidDataException("Invalid saved fracture state.");
        _ = TotalMass(Body);
        if (Imported)
        {
            var filter = SourceMesh(collider);
            if (Precompute && !Broken) _ = Fragments(filter, null, true);
            else if (Node.Get<MeshFragment>() is { } fragment) fragment.Resolve(Node.Scene.Assets!);
            else
            {
                using var lease = Node.Scene.Assets!.AcquireMesh(filter.Mesh);
                MeshSlicer.Validate(lease.Value);
            }
        }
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
    public void Fracture(Vector3 impulse = default) => Break(impulse, null);

    /// <summary>Cut a solid in two along a local plane. Distance is measured along the unit normal.</summary>
    public void Slice(Vector3 normal, float distance, Vector3 impulse = default)
    {
        if (!Imported) throw new InvalidOperationException("Slice requires an imported solid.");
        if (!(normal.LengthSquared() > 1e-12f && float.IsFinite(normal.LengthSquared())) || !float.IsFinite(distance))
            throw new ArgumentException("Choose a finite plane with a nonzero normal.");
        Break(impulse, new(Vector3.Normalize(normal), distance));
    }

    private MeshFilter SourceMesh(Collider collider)
    {
        if (Node.Get<MeshFilter>() is not { Shape: Primitive.Imported, Submesh: -1, Skin: null } filter ||
            Node.Get<Cloth>() != null || collider.Mesh != Guid.Empty && collider.Mesh != filter.Mesh ||
            collider.Center != default || Node.Scene.Assets == null)
            throw new InvalidDataException("Use the full static model for rendering and collision, with zero collider offset.");
        return filter;
    }

    /// <summary>Prepare one fracture level for reuse. No scene objects or native bodies are created here.</summary>
    public void PrepareFracture()
    {
        if (!Imported || _collider == null) throw new InvalidOperationException("Start an imported solid first.");
        _ = TotalMass(Body);
        _ = Fragments(SourceMesh(_collider), null, true);
    }

    public void ReleasePrepared() => _prepared = null;

    private MeshSlicer.Shard[] Fragments(MeshFilter filter, Vector4? plane, bool retain)
    {
        var assets = Node.Scene.Assets!;
        string revision = assets.Catalog[filter.Mesh].Revision;
        var parent = Node.Get<MeshFragment>();
        var tint = parent?.Interior ?? InteriorTint;
        if (plane == null && _prepared is { } cache && cache.Asset == filter.Mesh && cache.Revision == revision &&
            cache.Seed == FractureSeed && cache.Tint == tint && cache.Shards.Length == MeshPieces)
            return cache.Shards;
        using var lease = parent == null ? assets.AcquireMesh(filter.Mesh) : null;
        var mesh = parent?.Resolve(assets) ?? lease!.Value;
        var shards = MeshSlicer.Shatter(mesh, parent?.Cuts ?? [], plane.HasValue ? 2 : MeshPieces, FractureSeed, tint, plane);
        if (plane == null) _prepared = retain ? new(filter.Mesh, revision, FractureSeed, tint, shards) : null;
        return shards;
    }

    private void Break(Vector3 impulse, Vector4? plane)
    {
        if (Broken || _collider is not { IsAlive: true, Enabled: true } source || !Enabled || !Node.ActiveInHierarchy) return;
        var world = Node.Scene;
        var matrix = Node.World;
        var transform = Transform3.FromMatrix(matrix);
        var body = Body;
        float total = TotalMass(body);
        int count = plane.HasValue ? 2 : PieceCount;
        var drift = impulse / total;
        if (!float.IsFinite(drift.LengthSquared())) throw new ArgumentOutOfRangeException(nameof(impulse));
        var step = Imported ? Vector3.One : source.Size / new Vector3(Columns, Rows, Layers);
        var size = Vector3.Abs(step * transform.Scale) * 0.985f;
        var origin = Vector3.Transform(source.Center, matrix);
        MeshSlicer.Shard[]? shards = null;
        Guid asset = default;
        double volume = 0;
        var tint = InteriorTint;
        if (Imported)
        {
            var filter = SourceMesh(source);
            asset = filter.Mesh;
            tint = Node.Get<MeshFragment>()?.Interior ?? InteriorTint;
            shards = Fragments(filter, plane, Precompute);
            volume = shards.Sum(s => s.Piece.Volume);
            var pivot = Vector3.Zero;
            foreach (var shard in shards) pivot += shard.Piece.Center * (float)(shard.Piece.Volume / volume);
            origin = Vector3.Transform(pivot, matrix);
            // Remove net separation momentum when fragment masses and directions differ.
            foreach (var shard in shards)
            {
                var delta = Vector3.Transform(shard.Piece.Center, matrix) - origin;
                if (delta.LengthSquared() > 1e-10f)
                    drift -= Vector3.Normalize(delta) * (SeparationSpeed * (float)(shard.Piece.Volume / volume));
            }
        }
        _renderer = Node.Get<MeshRenderer>();
        _visible = _renderer is { Enabled: true };
        // Nested debris groups are siblings of their broken fragment. They inherit the
        // root lifetime without inheriting that fragment's dynamic body or scaled pose.
        var group = world.Create(Node.Name + " debris", FragmentGroup);
        try
        {
            for (int i = 0; i < count; i++)
            {
                var local = shards != null ? shards[i].Piece.Center : source.Center - source.Size * 0.5f +
                    new Vector3(i % Columns + 0.5f, i / Columns % Rows + 0.5f, i / (Columns * Rows) + 0.5f) * step;
                float mass = shards == null ? total / count : total * (float)(shards[i].Piece.Volume / volume);
                if (mass < 0.001f * MathF.Pow(PieceCount, FractureLevels - 1))
                    throw new InvalidDataException("Insufficient mass for the smallest fragment.");
                var position = Vector3.Transform(local, matrix);
                var piece = world.Create("Fragment", group);
                if (FragmentGroup == null) piece.Transform.Local = new(position, transform.Rotation, size);
                else world.SetWorld(piece, new Transform3(position, transform.Rotation, size).Matrix);
                if (shards != null)
                {
                    var filter = world.Add<MeshFilter>(piece);
                    filter.Shape = Primitive.Imported;
                    filter.Mesh = asset;
                    filter.Deformed = shards[i].Piece.Mesh;
                    var fragment = world.Add<MeshFragment>(piece);
                    fragment.Cuts = shards[i].Cuts;
                    fragment.Interior = tint;
                }
                if (_visible && _renderer != null)
                {
                    if (shards == null) world.Add<MeshFilter>(piece).Shape = Primitive.Cube;
                    var renderer = world.Add<MeshRenderer>(piece);
                    renderer.Material = _renderer.Material;
                    renderer.UseModelMaterials = _renderer.UseModelMaterials;
                    renderer.TintOverride = _renderer.TintOverride;
                    renderer.TextureOverride = _renderer.TextureOverride;
                }
                var shape = world.Add<Collider>(piece);
                if (shards != null) shape.Shape = ColliderShape.ConvexHull;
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
                    child.MeshPieces = MeshPieces;
                    child.FractureSeed = unchecked(FractureSeed * 31 + i);
                    child.InteriorTint = tint;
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
        ReleasePrepared();
        if (_collider == null) return;
        _collider.Entered -= Impact;
        Repair();
        _renderer = null;
        _collider = null;
    }
}
