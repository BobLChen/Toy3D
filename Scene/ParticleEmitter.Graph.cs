using System.Numerics;
using Toy3D.Core.Reflection;

namespace Toy3D.Scenes;

public sealed partial class ParticleEmitter
{
    [EngineProperty(Hidden = true)] private int[] GraphIds { get; set; } = [];
    [EngineProperty(Hidden = true)] private ParticleOp[] Operations { get; set; } = [];
    [EngineProperty(Hidden = true)] private Vector2[] Coordinates { get; set; } = [];
    [EngineProperty(Hidden = true)] private int[] Connections { get; set; } = [];
    [EngineProperty(Hidden = true)] private Vector4[] Parameters { get; set; } = [];

    private struct Sample
    {
        public Vector4 Seed, Tint;
        public float Size;
    }

    private Sample[] _samples = [];
    private ParticleKernel? _kernel;
    public int NodeCount => GraphIds.Length;
    public int SpawnInstructions => _kernel?.SpawnInstructions ?? 0;
    public int UpdateInstructions => _kernel?.UpdateInstructions ?? 0;
    public int GraphParticleBytes => _samples.Length * System.Runtime.CompilerServices.Unsafe.SizeOf<Sample>();

    public ParticleNode[] GetGraph()
    {
        if (NodeCount > ParticleGraph.Limit || Operations.Length != NodeCount || Parameters.Length != NodeCount ||
            Coordinates.Length != NodeCount || Connections.Length != NodeCount * 3)
            throw new InvalidDataException("Mismatched particle graph arrays.");
        var nodes = new ParticleNode[NodeCount];
        for (int i = 0; i < nodes.Length; ++i)
            nodes[i] = new(GraphIds[i], Operations[i], Coordinates[i].X, Coordinates[i].Y,
                Connections[i * 3], Connections[i * 3 + 1], Connections[i * 3 + 2], Parameters[i]);
        return nodes;
    }

    internal void ValidateGraph()
    {
        if (NodeCount == 0 && Operations.Length == 0 && Parameters.Length == 0 && Coordinates.Length == 0 && Connections.Length == 0)
            return;
        ParticleGraph.Validate(GetGraph());
    }

    public void SetGraph(params ParticleNode[] nodes)
    {
        if (_random != null) throw new InvalidOperationException("Stop the emitter before replacing the graph.");
        ParticleGraph.Validate(nodes);
        GraphIds = nodes.Select(n => n.Id).ToArray();
        Operations = nodes.Select(n => n.Operation).ToArray();
        Coordinates = nodes.Select(n => new Vector2(n.X, n.Y)).ToArray();
        Connections = nodes.SelectMany(n => new[] { n.A, n.B, n.Weight }).ToArray();
        Parameters = nodes.Select(n => n.Value).ToArray();
    }

    private void Spawn(int index, in Matrix4x4 pose, Vector4 seed)
    {
        if (_kernel == null) return;
        ref var p = ref _particles[index];
        if (SpawnInstructions > 0)
        {
            var initial = _kernel.Evaluate(true, p, pose.Translation, seed);
            p.Position += Vector3.TransformNormal(initial.Offset, pose);
            p.Previous = p.Position;
            p.Velocity += Vector3.TransformNormal(initial.Impulse, pose);
        }
        if (UpdateInstructions == 0) return;
        if (_samples.Length == 0) _samples = new Sample[_particles.Length];
        var state = _kernel.Evaluate(false, p, pose.Translation, seed);
        _samples[index] = new Sample { Seed = seed, Tint = state.Tint, Size = state.Size };
    }

    public (float Size, Vector4 Tint) Appearance(int index)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)index, (uint)_count);
        ref readonly var p = ref _particles[index];
        float phase = p.Age / p.Lifetime;
        float size = float.Lerp(StartSize, EndSize, phase);
        var color = Vector4.Lerp(StartColor, EndColor, phase);
        if (_samples.Length == 0) return (size, color);
        return (size * _samples[index].Size, color * _samples[index].Tint);
    }
}
