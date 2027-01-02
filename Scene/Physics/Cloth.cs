using System.Numerics;
using Toy3D.Assets;
using Toy3D.Core;
using Toy3D.Core.Geometry;
using Toy3D.Core.Reflection;

namespace Toy3D.Scenes;

public enum ClothPins { Top, Corners, Left, Free }

/// <summary>World-space cloth on a local XY grid or imported triangle surface. XPBD distance constraints and one-way PhysX contacts.</summary>
[EngineType("Cloth")]
public sealed partial class Cloth : ScriptComponent
{
    [EngineProperty(Minimum = 2, Maximum = 48)] public int Columns { get; set; } = 16;
    [EngineProperty(Minimum = 2, Maximum = 48)] public int Rows { get; set; } = 12;
    [EngineProperty] public ClothPins Pins { get; set; }
    [EngineProperty(Minimum = 1, Maximum = 16)] public int Iterations { get; set; } = 6;
    [EngineProperty(Minimum = 0, Maximum = 1)] public float Damping { get; set; } = 0.04f;
    [EngineProperty(Minimum = 0, Maximum = 1, Step = 0.00001)] public float Compliance { get; set; } = 0.00001f;
    [EngineProperty(Minimum = 0, Maximum = 1, Step = 0.001)] public float BendCompliance { get; set; } = 0.005f;
    [EngineProperty] public Vector3 Wind { get; set; } = new(0, 0, 4);
    [EngineProperty(Minimum = 0, Maximum = 1)] public float Gust { get; set; } = 0.45f;
    [EngineProperty(Minimum = 0, Maximum = 10)] public float GravityScale { get; set; } = 1;
    [EngineProperty(Minimum = 0, Maximum = 1)] public float CollisionRadius { get; set; } = 0.02f;
    [EngineProperty] public int CollisionLayers { get; set; } = -1;
    [EngineProperty(Minimum = 0, Maximum = 1, Step = 0.002)] public float SelfDistance { get; set; }

    private readonly record struct Link(int A, int B, float Length, bool Bend);
    private readonly List<Link> _links = [];
    private Vector3[] _positions = [], _previous = [];
    private Vertex[] _vertices = [];
    private uint[] _indices = [];
    private float[] _lambda = [];
    private bool[] _pinned = [];
    private MeshFilter? _filter;
    private int _width, _height;
    private ClothPins _pins;
    private float _seconds;
    private bool _dirty;
    public ReadOnlySpan<Vector3> Positions => _positions;

    public override void Start() => Reset();

    private void Validate()
    {
        if (Columns is < 2 or > 48 || Rows is < 2 or > 48 || !Enum.IsDefined(Pins) || PinBand is not (>= 0 and <= 1) ||
            Iterations is < 1 or > 16 || Damping is not (>= 0 and <= 1) || Compliance is not (>= 0 and <= 1) ||
            BendCompliance is not (>= 0 and <= 1) || CollisionRadius is not (>= 0 and <= 1) ||
            TearStrain is not (>= 0 and <= 10) || TearsPerStep is < 1 or > 32 ||
            SelfDistance is not (>= 0 and <= 1) || Gust is not (>= 0 and <= 1) ||
            GravityScale is not (>= 0 and <= 10) || !(Wind.LengthSquared() <= 1e8f))
            throw new InvalidDataException("Invalid cloth dimensions, constraints or forces.");
    }

    public void Reset()
    {
        Validate();
        if (Node.Get<MeshFilter>() is not { Shape: Primitive.Quad or Primitive.Imported } filter || filter.Skin != null)
            throw new InvalidDataException("Cloth requires a quad or a static imported mesh.");
        _surface?.Dispose();
        _surface = null;
        _filter = filter;
        _width = Columns + 1;
        _height = Rows + 1;
        _pins = Pins;
        _seconds = 0;
        _restPose = Node.World;
        TornEdges = 0;
        _cut = [];
        _tearWork = null;
        _neighbors = [];
        if (filter.Shape == Primitive.Imported)
        {
            LoadSurface(filter);
            return;
        }
        int count = _width * _height;
        _positions = new Vector3[count];
        _previous = new Vector3[count];
        _pinned = new bool[count];
        _vertices = new Vertex[count];
        _indices = new uint[Columns * Rows * 6];
        _links.Clear();
        var pose = Node.World;
        for (int y = 0, it = 0; y < _height; y++)
        for (int x = 0; x < _width; x++)
        {
            int i = y * _width + x;
            _pinned[i] = Pins switch
            {
                ClothPins.Top => y == 0,
                ClothPins.Corners => y == 0 && (x == 0 || x == Columns),
                ClothPins.Left => x == 0,
                _ => false,
            };
            var uv = new Vector2((float)x / Columns, (float)y / Rows);
            _vertices[i] = new(Rest(uv), Vector3.UnitZ, uv);
            _positions[i] = _previous[i] = Vector3.Transform(Rest(uv), pose);
            if (x > 0) Join(i, i - 1);
            if (y > 0) Join(i, i - _width);
            if (x > 1) Join(i, i - 2, true);
            if (y > 1) Join(i, i - 2 * _width, true);
            if (x == 0 || y == 0) continue;
            Join(i, i - _width - 1);
            Join(i - 1, i - _width);
            _indices[it++] = (uint)(i - _width - 1);
            _indices[it++] = (uint)(i - 1);
            _indices[it++] = (uint)(i - _width);
            _indices[it++] = (uint)(i - _width);
            _indices[it++] = (uint)(i - 1);
            _indices[it++] = (uint)i;
        }
        _lambda = new float[_links.Count];
        _spacing = Math.Min(Vector3.Distance(_positions[0], _positions[1]),
            Vector3.Distance(_positions[0], _positions[_width]));
        ClearContacts();
        _dirty = true;
        Upload();

        void Join(int a, int b, bool bend = false)
        {
            if (!_pinned[a] || !_pinned[b])
                _links.Add(new(a, b, Vector3.Distance(_positions[a], _positions[b]), bend));
        }
    }

    private static Vector3 Rest(Vector2 uv) => new(uv.X - 0.5f, 0.5f - uv.Y, 0);

    public override void FixedUpdate(in FrameTime time)
    {
        Validate();
        if (_width != Columns + 1 || _height != Rows + 1 || _pins != Pins || _filter is not { IsAlive: true } ||
            (_surface == null ? _filter.Shape != Primitive.Quad : !_surface.Matches(this, _filter))) Reset();
        float dt = (float)time.FixedDeltaSeconds;
        _seconds += dt;
        var pose = Node.World;
        var gravity = Node.Scene.Settings.Gravity * GravityScale;
        float damping = MathF.Pow(1 - Damping, dt * 60);
        for (int i = 0; i < _positions.Length; i++)
        {
            if (_pinned[i])
            {
                _previous[i] = _positions[i] = Vector3.Transform(_surface?.Rest[i] ?? Rest(_vertices[i].UV), pose);
                continue;
            }
            var p = _positions[i];
            float wave = 1 + Gust * MathF.Sin(_seconds * 3 + p.X * 2 + p.Y);
            _positions[i] += (p - _previous[i]) * damping + (gravity + Wind * wave) * (dt * dt);
            _previous[i] = p;
        }

        if (TearStrain > 0)
        {
            if (_surface == null) Tear();
            else TearSurface();
        }
        Array.Clear(_lambda);
        float stretch = Compliance / (dt * dt), bend = BendCompliance / (dt * dt);
        for (int pass = 0; pass < Iterations; pass++)
        for (int j = 0; j < _links.Count; j++)
        {
            int k = (pass & 1) == 0 ? j : _links.Count - j - 1;
            var link = _links[k];
            var delta = _positions[link.B] - _positions[link.A];
            float length = delta.Length();
            if (length < 1e-8f) continue;
            float alpha = link.Bend ? bend : stretch;
            int weight = _pinned[link.A] || _pinned[link.B] ? 1 : 2;
            float change = (link.Length - length - alpha * _lambda[k]) / (weight + alpha);
            _lambda[k] += change;
            var correction = delta * (change / length);
            if (!_pinned[link.A]) _positions[link.A] -= correction;
            if (!_pinned[link.B]) _positions[link.B] += correction;
        }
        SelfContacts = SelfCandidates = 0;
        if (SelfDistance > 0 && _spacing > 1e-6f) SeparateLayers();
        else if (_next.Length != 0) ClearContacts();
        if (CollisionRadius > 0 && CollisionLayers != 0 && Node.Scene.Physics.Loaded)
            SweepParticles(Node.Scene.Physics, CollisionRadius, CollisionLayers, Node.Get<Collider>(), _pinned, _previous, _positions);
        _dirty = true;
    }

    internal static int SweepParticles(PhysicsWorld physics, float radius, int layers, Collider? ignore,
        ReadOnlySpan<bool> pinned, Span<Vector3> previous, Span<Vector3> positions)
    {
        var sphere = QueryShape.Sphere(radius);
        int sweeps = 0;
        const int batch = PhysX.RayBatchSize;
        Span<PhysX.MotionRay> rays = stackalloc PhysX.MotionRay[batch];
        Span<Vector3> motions = stackalloc Vector3[batch];
        bool dense = false;
        for (int start = 0, end; start < positions.Length; start = end)
        {
            // Avoid an uncullable tail of fewer than eight particles.
            int left = positions.Length - start;
            int count = left <= batch ? left : Math.Min(batch, left - 8);
            end = start + count;
            Collider? only = null;
            if (!dense && count >= 8)
            {
                var min = new Vector3(float.PositiveInfinity);
                var max = new Vector3(float.NegativeInfinity);
                bool moving = false;
                for (int i = start; i < end; ++i)
                {
                    if (pinned[i]) continue;
                    var a = previous[i];
                    var b = positions[i];
                    float length = Vector3.Distance(a, b);
                    if (length < 1e-7f) continue;
                    if (!(length <= 1e6f)) throw new ArgumentOutOfRangeException(nameof(positions));
                    moving = true;
                    min = Vector3.Min(min, Vector3.Min(a, b));
                    max = Vector3.Max(max, Vector3.Max(a, b));
                }
                if (!moving) continue;
                if (!physics.MayOverlapMotion(min, max, radius, layers, ignore, out only)) continue;
            }
            for (int i = 0; i < count; i++)
            {
                int index = start + i;
                rays[i].Origin = previous[index];
                motions[i] = pinned[index] ? default : positions[index] - previous[index];
            }
            sweeps += physics.CastBatch(rays[..count], motions[..count], layers, ignore, sphere, only);
            int hits = 0;
            for (int i = 0; i < count; i++)
            {
                ref readonly var ray = ref rays[i];
                if (ray.Count == 0) continue;
                int index = start + i;
                float contact = ray.Hits[0].Distance;
                positions[index] = previous[index] + motions[i] * (Math.Max(0, contact - 0.0005f) / ray.Distance);
                previous[index] = positions[index];
                hits++;
            }
            // A resting sheet can touch the same floor across many consecutive batches.
            dense = only == null && hits * 2 >= count;
        }
        return sweeps;
    }

    public override void LateUpdate(in FrameTime time)
    {
        if (_dirty) Upload();
    }

    private void Upload()
    {
        var inverse = Transform3.Inverse(Node.World);
        for (int i = 0; i < _vertices.Length; i++)
            _vertices[i] = _vertices[i] with { Position = Vector3.Transform(_positions[i], inverse) };
        if (TornEdges > 0 || _surface != null) UpdateTriangleNormals();
        else UpdateNormals();
        _filter!.Deformed = _surface?.Render(_vertices) ?? new(_vertices, _indices);
        _dirty = false;
    }

    private void UpdateNormals()
    {
        for (int i = 0; i < _vertices.Length; i++)
        {
            int x = i % _width;
            var du = _vertices[x == Columns ? i : i + 1].Position - _vertices[x == 0 ? i : i - 1].Position;
            var dv = _vertices[i < _width ? i : i - _width].Position -
                _vertices[i + _width >= _vertices.Length ? i : i + _width].Position;
            var n = Vector3.Cross(du, dv);
            _vertices[i] = _vertices[i] with { Normal = n.LengthSquared() > 1e-12f ? Vector3.Normalize(n) : Vector3.UnitZ };
        }
    }

    public override void Stop()
    {
        if (_filter != null) _filter.Deformed = null;
        _filter = null;
        _surface?.Dispose();
        _surface = null;
        _positions = _previous = [];
        _vertices = [];
        _pinned = [];
        _indices = [];
        _lambda = [];
        TornEdges = 0;
        _cut = [];
        _tearWork = null;
        _neighbors = [];
        _spacing = 0;
        ClearContacts();
        _links.Clear();
    }
}
