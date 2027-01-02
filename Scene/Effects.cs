using System.Numerics;
using System.Runtime.CompilerServices;
using Toy3D.Core;
using Toy3D.Core.Reflection;

namespace Toy3D.Scenes;

public enum LocalLightType { Point, Spot }
public enum LocalShadow { Off, ScreenSpace, RayTraced }

[EngineType("LocalLight")]
public sealed class LocalLight : Component
{
    [EngineProperty] public LocalLightType Type { get; set; }
    [EngineProperty] public LocalShadow Shadows { get; set; }
    [EngineProperty(Minimum = 0, Maximum = 1, Step = 0.01)] public float ShadowStrength { get; set; } = 1;
    [EngineProperty(Minimum = 0.001, Maximum = 0.5, Step = 0.001)] public float ShadowBias { get; set; } = 0.02f;
    [EngineProperty(Minimum = 0, Maximum = 5, Step = 0.01)] public float ShadowRadius { get; set; }
    [EngineProperty] public Vector3 Color { get; set; } = Vector3.One;
    [EngineProperty(Minimum = 0, Maximum = 100000, Step = 1)] public float Intensity { get; set; } = 12;
    [EngineProperty(Minimum = 0.01, Maximum = 10000)] public float Range { get; set; } = 6;
    [EngineProperty(Minimum = 0, Maximum = 178)] public float InnerDegrees { get; set; } = 32;
    [EngineProperty(Minimum = 1, Maximum = 179)] public float OuterDegrees { get; set; } = 56;

    internal void Validate()
    {
        if (!Enum.IsDefined(Shadows) || ShadowStrength is not (>= 0 and <= 1) ||
            ShadowBias is not (>= 0.001f and <= 0.5f) || ShadowRadius is not (>= 0 and <= 5))
            throw new InvalidDataException("Invalid local shadow settings.");
        if (!Enum.IsDefined(Type) || !float.IsFinite(Color.LengthSquared()) || Color.X < 0 || Color.Y < 0 || Color.Z < 0 ||
            !(Intensity is >= 0 and <= 100000 && Range is >= 0.01f and <= 10000 && OuterDegrees is >= 1 and <= 179 &&
                InnerDegrees >= 0 && InnerDegrees < OuterDegrees))
            throw new InvalidDataException("Invalid light range, radiance or cone.");
    }
}

public struct Particle
{
    public Vector3 Previous, Position, Velocity;
    public float Age, Lifetime, Angle, Spin;
}

public enum ParticleSimulation { Cpu, Gpu }

/// <summary>ReservedBytes includes GraphBytes. No driver memory or compute readback.</summary>
public readonly record struct CpuParticleStatistics(long Live, long ReservedBytes, long GraphBytes);

public sealed partial class SceneWorld
{
    /// <summary>One count per emitter, independent of cameras and mesh parts.</summary>
    public CpuParticleStatistics GetCpuParticleStatistics()
    {
        long live = 0, reserved = 0, graph = 0;
        foreach (var emitter in Components<ParticleEmitter>())
        {
            live += emitter.Live.Length;
            reserved += emitter.CpuParticleBytes;
            graph += emitter.GraphParticleBytes;
        }
        return new(live, reserved, graph);
    }
}

/// <summary>World-space mesh instances with a bounded dense pool. No entity allocation per particle.</summary>
[EngineType("ParticleEmitter")]
public sealed partial class ParticleEmitter : ScriptComponent
{
    [EngineProperty] public ParticleSimulation Simulation { get; set; }
    public bool UsesGpu { get; private set; }
    internal ParticleStream? Stream { get; private set; }
    /// <summary>High-water mark of the current GPU stream. Expired slots can be reused.</summary>
    public int GpuSlots => Stream?.Slots ?? 0;
    [EngineProperty(Minimum = 1, Maximum = 65536)] public int Capacity { get; set; } = 256;
    [EngineProperty(Minimum = 0, Maximum = 65536)] public int Burst { get; set; }
    [EngineProperty(Minimum = 0, Maximum = 10000)] public float Rate { get; set; } = 32;
    [EngineProperty(Minimum = 0.01, Maximum = 120)] public float Lifetime { get; set; } = 1;
    [EngineProperty] public Vector3 LaunchVelocity { get; set; } = new(0, 3, 0);
    [EngineProperty(Minimum = 0)] public float Spread { get; set; } = 1.4f;
    [EngineProperty] public Vector3 Acceleration { get; set; } = new(0, -4, 0);
    [EngineProperty(Minimum = 0)] public float StartSize { get; set; } = 0.12f;
    [EngineProperty(Minimum = 0)] public float EndSize { get; set; } = 0.02f;
    [EngineProperty] public Vector4 StartColor { get; set; } = Vector4.One;
    [EngineProperty] public Vector4 EndColor { get; set; } = new(1, 0.3f, 0.02f, 0);
    [EngineProperty] public int CollisionLayers { get; set; }
    [EngineProperty(Minimum = 0, Maximum = 1)] public float Bounce { get; set; } = 0.4f;
    [EngineProperty] public int Seed { get; set; } = 1;
    /// <summary>CPU simulation only. Device-local particles are never read back for gameplay.</summary>
    public ReadOnlySpan<Particle> Live => _particles.AsSpan(0, _count);
    /// <summary>Reserved CPU particle state and optional graph columns, excluding array headers.</summary>
    public int CpuParticleBytes => _particles.Length * Unsafe.SizeOf<Particle>() + GraphParticleBytes;
    private Particle[] _particles = [];
    private Random? _random;
    private int _count;
    private double _fraction;

    public override void Start()
    {
        if (!Enum.IsDefined(Simulation) || Capacity is < 1 or > 65536 || Burst is < 0 or > 65536 || !(Rate is >= 0 and <= 10000 &&
            Lifetime is >= 0.01f and <= 120 && Spread >= 0 && StartSize >= 0 && EndSize >= 0 && Bounce is >= 0 and <= 1 &&
            float.IsFinite(StartSize + EndSize + Spread + Acceleration.LengthSquared() + LaunchVelocity.LengthSquared() +
                StartColor.LengthSquared() + EndColor.LengthSquared())))
            throw new InvalidDataException("Invalid emitter parameters.");
        _kernel = NodeCount == 0 ? null : new ParticleKernel(GetGraph());
        UsesGpu = Simulation == ParticleSimulation.Gpu && CollisionLayers == 0 && !Node.Scene.Settings.PathTracing;
        _random = new Random(Seed);
        Emit(Burst);
    }

    public void Emit(int count)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        if (_random == null || count == 0) return;
        if (UsesGpu) { Record(0, count); return; }
        if (Capacity is < 1 or > 65536) throw new InvalidDataException("Invalid CPU particle capacity.");
        count = Math.Min(count, Capacity - _count);
        if (count <= 0) return;
        if (_count + count > _particles.Length) Grow(_count + count);
        var pose = Node.World;
        var launch = Vector3.TransformNormal(LaunchVelocity, pose);
        for (int i = 0; i < count; i++)
        {
            float y = _random.NextSingle() * 2 - 1, a = MathF.Tau * _random.NextSingle();
            float r = MathF.Sqrt(1 - y * y);
            var spread = new Vector3(r * MathF.Cos(a), y, r * MathF.Sin(a));
            float lifetime = Lifetime * (0.8f + 0.2f * _random.NextSingle()), speed = _random.NextSingle();
            _particles[_count] = new Particle
            {
                Position = pose.Translation, Previous = pose.Translation, Lifetime = lifetime,
                Velocity = launch + spread * (Spread * speed), Angle = a, Spin = y * 6,
            };
            if (_kernel != null) Spawn(_count, pose, new(spread, speed));
            _count++;
        }
    }

    private void Grow(int required)
    {
        int length = Math.Min(Capacity, (int)BitOperations.RoundUpToPowerOf2((uint)required));
        // Publish the columns together. Every new row is fully initialized by Emit
        // and Spawn before becoming visible in the live span.
        var particles = Expand(_particles);
        var seeds = _kernel?.UsesSeed == true ? Expand(_seeds) : _seeds;
        var sizes = _kernel?.VariableSize == true ? Expand(_sizes) : _sizes;
        var tints = _kernel?.VariableTint == true ? Expand(_tints) : _tints;
        (_particles, _seeds, _sizes, _tints) = (particles, seeds, sizes, tints);

        T[] Expand<T>(T[] source) where T : unmanaged
        {
            var result = GC.AllocateUninitializedArray<T>(length);
            source.AsSpan(0, _count).CopyTo(result);
            return result;
        }
    }

    public override void Update(in FrameTime time)
    {
        float dt = (float)time.DeltaSeconds;
        if (UsesGpu)
        {
            int births = Births(time.DeltaSeconds);
            if (dt > 0 || births > 0) Record(dt, births);
            return;
        }
        bool collide = CollisionLayers != 0;
        var origin = _kernel is { UsesOrigin: true } ? Node.World.Translation : default;
        float damping = _kernel is { Constants.Drag: > 0 } kernel ? MathF.Exp(-kernel.Constants.Drag * dt) : -1;
        for (int i = _count - 1; i >= 0; i--)
        {
            ref var p = ref _particles[i];
            p.Age += dt;
            if (p.Age >= p.Lifetime)
            {
                p = _particles[--_count];
                if (_seeds.Length != 0) _seeds[i] = _seeds[_count];
                if (_sizes.Length != 0) _sizes[i] = _sizes[_count];
                if (_tints.Length != 0) _tints[i] = _tints[_count];
                continue;
            }
            if (!collide)
            {
                var delta = Integrate(ref p, i, origin, dt, damping);
                p.Position += delta;
            }
        }
        if (collide && _count > 0) MoveWithCollisions(origin, dt, damping);
        Emit(Births(time.DeltaSeconds));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private Vector3 Integrate(ref Particle p, int i, Vector3 origin, float dt, float damping)
    {
        var acceleration = Acceleration;
        float spin = p.Spin;
        if (_kernel is { UpdateInstructions: > 0 } kernel)
        {
            var state = kernel.Evaluate(false, p, origin, _seeds.Length == 0 ? default : _seeds[i]);
            spin += state.Spin;
            acceleration += state.Force;
            if (state.Drag > 0) p.Velocity *= damping >= 0 ? damping : MathF.Exp(-state.Drag * dt);
            if (_tints.Length != 0) _tints[i] = state.Tint;
            if (_sizes.Length != 0) _sizes[i] = state.Size;
        }
        p.Angle += spin * dt;
        p.Previous = p.Position;
        Vector3 delta = (p.Velocity + acceleration * (dt * 0.5f)) * dt;
        p.Velocity += acceleration * dt;
        return delta;
    }

    // Compact expired slots first, then each batch has stable indices for its exact
    // displacements. Keep the displacement itself to avoid losing precision far from zero.
    private void MoveWithCollisions(Vector3 origin, float dt, float damping)
    {
        const int batch = PhysX.RayBatchSize;
        Span<PhysX.MotionRay> rays = stackalloc PhysX.MotionRay[batch];
        Span<Vector3> motions = stackalloc Vector3[batch];
        var physics = Node.Scene.Physics;
        var own = Node.Get<Collider>();
        bool dense = false;
        for (int start = 0; start < _count; start += batch)
        {
            int count = Math.Min(batch, _count - start);
            var particles = _particles.AsSpan(start, count);
            Collider? only = null;
            bool cull = !dense && count >= 8;
            bool trace = true;
            if (cull)
            {
                var min = new Vector3(float.PositiveInfinity);
                var max = new Vector3(float.NegativeInfinity);
                bool moving = false;
                for (int i = 0; i < count; i++)
                {
                    ref var p = ref particles[i];
                    var delta = motions[i] = Integrate(ref p, start + i, origin, dt, damping);
                    if (delta.LengthSquared() <= 1e-10f) continue;
                    moving = true;
                    var end = p.Position + delta;
                    min = Vector3.Min(min, Vector3.Min(p.Position, end));
                    max = Vector3.Max(max, Vector3.Max(p.Position, end));
                }
                trace = moving && physics.MayOverlapMotion(min, max, 0, CollisionLayers, own, out only);
            }
            if (trace)
            {
                for (int i = 0; i < count; i++)
                {
                    ref var p = ref particles[i];
                    if (!cull) motions[i] = Integrate(ref p, start + i, origin, dt, damping);
                    rays[i].Origin = p.Position;
                }
                physics.CastBatch(rays[..count], motions[..count], CollisionLayers, own, only: only);
            }
            int hits = 0;
            for (int i = 0; i < count; i++)
            {
                ref var p = ref particles[i];
                if (trace && rays[i].Count != 0)
                {
                    ref readonly var hit = ref rays[i].Hits[0];
                    p.Position = hit.Point + hit.Normal * 0.002f;
                    p.Velocity = Vector3.Reflect(p.Velocity, hit.Normal) * Bounce;
                    hits++;
                }
                else p.Position += motions[i];
            }
            dense = only == null && hits * 2 >= count;
        }
    }

    private int Births(double dt)
    {
        _fraction += dt * Rate;
        if (_fraction < 1) return 0;
        int count = (int)Math.Min(_fraction, Capacity);
        _fraction -= Math.Floor(_fraction);
        return count;
    }

    private void Record(float dt, int births)
    {
        if (Stream == null && births == 0) return;
        Stream ??= new(this, _kernel);
        if (!Stream.Push(dt, births)) Stream = null;
    }

    public override void Stop()
    {
        Stream = null;
        UsesGpu = false;
        _kernel = null;
        _seeds = _tints = [];
        _sizes = [];
        _particles = [];
        _count = 0;
        _fraction = 0;
        _random = null;
    }
}
