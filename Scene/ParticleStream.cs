using System.Numerics;
using System.Runtime.InteropServices;

namespace Toy3D.Scenes;

/// <summary>A bounded log of emitter parameters. Each camera consumes steps independently, including after a skipped frame.</summary>
internal sealed class ParticleStream
{
    public const int History = 64;
    [StructLayout(LayoutKind.Sequential)]
    public readonly record struct Step(uint First, uint Count, uint Serial, uint Seed, Matrix4x4 Pose,
        Vector3 Launch, float Spread, Vector3 Acceleration, float Delta, Vector4 Lifetime);

    [StructLayout(LayoutKind.Sequential)]
    public readonly record struct Instruction(uint Operation, uint Destination, uint Sources, uint Reserved, Vector4 Value)
    {
        public Instruction(ParticleKernel.Instruction op) : this((uint)op.Op, (uint)op.Destination,
            (uint)(op.A | op.B << 8 | op.Weight << 16), 0, op.Value) { }
    }

    public readonly ParticleEmitter Emitter;
    public readonly int Capacity, SpawnCount;
    public readonly Instruction[] Program;
    public int Slots { get; private set; }
    public long Sequence { get; private set; }
    private readonly Step[] _steps = new Step[History];
    private int _next;
    private uint _serial;
    private float _remaining;

    public ParticleStream(ParticleEmitter emitter, ParticleKernel? kernel)
    {
        Emitter = emitter;
        Capacity = emitter.Capacity;
        if (Capacity is < 1 or > 65536) throw new InvalidDataException("Invalid GPU particle capacity.");
        if (kernel == null) { Program = []; return; }
        SpawnCount = kernel.SpawnInstructions;
        Program = new Instruction[SpawnCount + kernel.UpdateInstructions];
        int index = 0;
        foreach (var op in kernel.Spawn) Program[index++] = new(op);
        foreach (var op in kernel.Tick) Program[index++] = new(op);
    }

    public Step At(long sequence) => _steps[(int)(sequence % History)];

    public bool Push(float dt, int births)
    {
        _remaining -= dt;
        if (births > 0) _remaining = Math.Max(_remaining, Emitter.Lifetime);
        if (_remaining <= 0) return false;
        int count = Math.Min(births, Capacity);
        _steps[(int)(Sequence++ % History)] = new((uint)_next, (uint)count, _serial, (uint)Emitter.Seed,
            Emitter.Node.World, Emitter.LaunchVelocity, Emitter.Spread, Emitter.Acceleration, dt,
            new(Emitter.Lifetime, 0, 0, 0));
        // Fixed slots recycle the oldest birth when the GPU pool is saturated.
        _next = (_next + count) % Capacity;
        _serial += (uint)count;
        Slots = Math.Min(Capacity, Slots + count);
        return true;
    }
}
