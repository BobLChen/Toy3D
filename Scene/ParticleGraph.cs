using System.Numerics;

namespace Toy3D.Scenes;

public enum ParticleOp
{
    Constant, Direction, Ring, Random, Phase, Age, Position, Velocity, Speed,
    Add, Multiply, Mix, OneMinus, Sine, Smooth, Normalize, Swirl,
    SpawnOffset, Impulse, Force, Drag, Spin, Tint, Size,
}

/// <summary>Float4 ports. Scalars are broadcast, scalar consumers read X. Zero denotes an open input.</summary>
public sealed record ParticleNode(int Id, ParticleOp Operation, float X, float Y,
    int A = 0, int B = 0, int Weight = 0, Vector4 Value = default)
{
    public bool Output => Operation >= ParticleOp.SpawnOffset;
    public bool Spawn => Operation is ParticleOp.SpawnOffset or ParticleOp.Impulse;
    public int Ports => Operation switch
    {
        ParticleOp.Mix => 3,
        ParticleOp.Add or ParticleOp.Multiply => 2,
        >= ParticleOp.OneMinus => 1,
        _ => 0,
    };

    public int Input(int i) => i switch { 0 => A, 1 => B, 2 => Weight, _ => throw new ArgumentOutOfRangeException(nameof(i)) };

    public ParticleNode Connect(int port, int source) => port switch
    {
        0 when Ports > 0 => this with { A = source },
        1 when Ports > 1 => this with { B = source },
        2 when Ports > 2 => this with { Weight = source },
        _ => throw new ArgumentOutOfRangeException(nameof(port)),
    };
}

public static class ParticleGraph
{
    public const int Limit = 64;

    public static ParticleNode[] Halo() =>
    [
        new(1, ParticleOp.Ring, 0, 22),
        new(2, ParticleOp.Constant, 0, 166, Value: new(0.75f)),
        new(3, ParticleOp.Multiply, 222, 72, 1, 2),
        new(4, ParticleOp.SpawnOffset, 447, 72, 3),
        new(5, ParticleOp.Swirl, 222, 204, 1),
        new(6, ParticleOp.Impulse, 447, 204, 5),
        new(7, ParticleOp.Constant, 0, 310, Value: new(0.15f, 3, 4, 1)),
        new(8, ParticleOp.Constant, 0, 448, Value: new(4, 0.5f, 2, 1)),
        new(9, ParticleOp.Phase, 0, 586),
        new(10, ParticleOp.Mix, 222, 386, 7, 8, 9),
        new(11, ParticleOp.Tint, 447, 386, 10),
        new(12, ParticleOp.OneMinus, 222, 580, 9),
        new(13, ParticleOp.Size, 447, 580, 12),
    ];

    public static ParticleNode[] Vortex() =>
    [
        new(1, ParticleOp.Direction, 0, 0),
        new(2, ParticleOp.SpawnOffset, 223, 0, 1),
        new(3, ParticleOp.Position, 0, 148),
        new(4, ParticleOp.Swirl, 223, 171, 3),
        new(5, ParticleOp.Constant, 0, 294, Value: new(5)),
        new(6, ParticleOp.Multiply, 447, 191, 4, 5),
        new(7, ParticleOp.Force, 667, 191, 6),
        new(8, ParticleOp.Constant, 0, 448, Value: new(1.8f)),
        new(9, ParticleOp.Drag, 223, 448, 8),
        new(10, ParticleOp.Speed, 447, 448),
        new(11, ParticleOp.Size, 667, 448, 10),
    ];

    public static void Validate(ParticleNode[] nodes) => _ = new ParticleKernel(nodes);
}

/// <summary>Compile only dependencies of connected outputs into separate spawn and simulation passes.</summary>
internal sealed class ParticleKernel
{
    internal readonly record struct Instruction(ParticleOp Op, int Destination, int A, int B, int Weight, Vector4 Value);
    private readonly Instruction[] _spawn, _tick, _cpuTick;
    internal bool UsesSeed { get; }
    internal bool UsesOrigin { get; }
    internal bool VariableSize { get; }
    internal bool VariableTint { get; }
    internal Result Constants { get; }
    private readonly Vector4[] _registers = new Vector4[ParticleGraph.Limit + 1];
    internal ReadOnlySpan<Instruction> Spawn => _spawn;
    internal ReadOnlySpan<Instruction> Tick => _tick;
    public int SpawnInstructions => _spawn.Length;
    public int UpdateInstructions => _tick.Length;

    public ParticleKernel(ParticleNode[] nodes)
    {
        ArgumentNullException.ThrowIfNull(nodes);
        if (nodes.Length > ParticleGraph.Limit) throw new InvalidDataException("Use up to 64 nodes per emitter.");
        var byId = new ParticleNode?[ParticleGraph.Limit + 1];
        var used = new HashSet<ParticleOp>();
        foreach (var n in nodes)
        {
            if (n == null || n.Id is < 1 or > ParticleGraph.Limit || byId[n.Id] != null || !Enum.IsDefined(n.Operation) ||
                !(Math.Abs(n.X) <= 100000 && Math.Abs(n.Y) <= 100000 && Vector4.LessThanOrEqualAll(Vector4.Abs(n.Value), new(10000))))
                throw new InvalidDataException("Invalid particle node, ID, coordinate or value.");
            if (n.Output && !used.Add(n.Operation)) throw new InvalidDataException($"Only one {n.Operation} output is allowed.");
            byId[n.Id] = n;
        }
        foreach (var n in nodes)
        for (int port = 0; port < 3; ++port)
        {
            int id = n.Input(port);
            if (id == 0) continue;
            if (port >= n.Ports || id is < 1 or > ParticleGraph.Limit || byId[id] is not { Output: false })
                throw new InvalidDataException($"Invalid link on particle node #{n.Id}.");
        }

        var state = new byte[byId.Length];
        var order = new List<Instruction>(nodes.Length);
        _spawn = Build(true);
        _tick = Build(false);
        foreach (var node in nodes) Visit(node); // Reject cycles even in disconnected working branches.

        // The GPU consumes the original instructions. On the CPU each node owns
        // one register, so invariant values can stay there between evaluations.
        Span<bool> varying = stackalloc bool[ParticleGraph.Limit + 1];
        varying.Clear();
        Span<Instruction> fixedOps = stackalloc Instruction[_tick.Length];
        int fixedCount = 0;
        order.Clear();
        foreach (ref readonly var op in _tick.AsSpan())
        {
            bool changes = op.Op is >= ParticleOp.Direction and <= ParticleOp.Speed ||
                varying[op.A] || varying[op.B] || varying[op.Weight];
            varying[op.Destination] = changes;
            if (!changes)
            {
                fixedOps[fixedCount++] = op;
                continue;
            }
            order.Add(op);
            if (op.Op is ParticleOp.Direction or ParticleOp.Ring or ParticleOp.Random) UsesSeed = true;
            if (op.Op == ParticleOp.Position) UsesOrigin = true;
            if (op.Op == ParticleOp.Size) VariableSize = true;
            if (op.Op == ParticleOp.Tint) VariableTint = true;
        }
        _cpuTick = fixedCount == 0 ? _tick : order.ToArray();
        Constants = Execute(fixedOps[..fixedCount], default, default, default, true);

        Instruction[] Build(bool spawn)
        {
            Array.Clear(state);
            order.Clear();
            foreach (var node in nodes)
                if (node.Output && node.A != 0 && node.Spawn == spawn) Visit(node);
            return order.ToArray();
        }

        void Visit(ParticleNode node)
        {
            if (state[node.Id] == 2) return;
            if (state[node.Id] == 1) throw new InvalidDataException("A particle link would create a cycle.");
            state[node.Id] = 1;
            for (int i = 0; i < node.Ports; ++i)
                if (node.Input(i) is > 0 and var id) Visit(byId[id]!);
            order.Add(new(node.Operation, node.Id, node.A, node.B, node.Weight, node.Value));
            state[node.Id] = 2;
        }
    }

    public struct Result
    {
        public Vector3 Offset, Impulse, Force;
        public float Drag, Spin, Size;
        public Vector4 Tint;
    }

    public Result Evaluate(bool spawn, in Particle particle, Vector3 origin, Vector4 seed)
    {
        if (!spawn && _cpuTick.Length == 0) return Constants;
        return Execute(spawn ? _spawn : _cpuTick, particle, origin, seed, spawn);
    }

    private Result Execute(ReadOnlySpan<Instruction> program, in Particle particle, Vector3 origin, Vector4 seed, bool initialize)
    {
        var output = initialize ? new Result { Size = 1, Tint = Vector4.One } : Constants;
        var r = _registers;
        foreach (ref readonly var op in program)
        {
            var a = r[op.A];
            Vector4 value;
            switch (op.Op)
            {
                case ParticleOp.Constant: value = op.Value; break;
                case ParticleOp.Direction: value = new(seed.X, seed.Y, seed.Z, 0); break;
                case ParticleOp.Ring: value = Unit(new(seed.X, 0, seed.Z)); break;
                case ParticleOp.Random: value = new(seed.W); break;
                case ParticleOp.Phase: value = new(particle.Age / particle.Lifetime); break;
                case ParticleOp.Age: value = new(particle.Age); break;
                case ParticleOp.Position: value = new(particle.Position - origin, 0); break;
                case ParticleOp.Velocity: value = new(particle.Velocity, 0); break;
                case ParticleOp.Speed: value = new(particle.Velocity.Length()); break;
                case ParticleOp.Add: value = a + r[op.B]; break;
                case ParticleOp.Multiply: value = a * r[op.B]; break;
                case ParticleOp.Mix: value = Vector4.Lerp(a, r[op.B], Math.Clamp(r[op.Weight].X, 0, 1)); break;
                case ParticleOp.OneMinus: value = Vector4.One - a; break;
                case ParticleOp.Sine: value = Vector4.Sin(a); break;
                case ParticleOp.Smooth:
                    a = Vector4.Clamp(a, Vector4.Zero, Vector4.One);
                    value = a * a * (new Vector4(3) - 2 * a); break;
                case ParticleOp.Normalize: value = Unit(a.AsVector3()); break;
                case ParticleOp.Swirl: value = new(-a.Z, 0, a.X, 0); break;
                case ParticleOp.SpawnOffset: output.Offset = a.AsVector3(); continue;
                case ParticleOp.Impulse: output.Impulse = a.AsVector3(); continue;
                case ParticleOp.Force: output.Force = a.AsVector3(); continue;
                case ParticleOp.Drag: output.Drag = Math.Clamp(a.X, 0, 100); continue;
                case ParticleOp.Spin: output.Spin = a.X; continue;
                case ParticleOp.Tint: output.Tint = Vector4.Clamp(a, Vector4.Zero, new(100)); continue;
                case ParticleOp.Size: output.Size = Math.Clamp(a.X, 0, 100); continue;
                default: throw new InvalidOperationException("Unknown particle opcode.");
            }
            r[op.Destination] = Vector4.Clamp(value, new(-10000), new(10000));
        }
        return output;

        static Vector4 Unit(Vector3 v) => v.LengthSquared() <= 1e-12f ? default : new(Vector3.Normalize(v), 0);
    }
}
