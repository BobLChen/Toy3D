using System;
using System.IO;
using System.Numerics;
using Toy3D.Core;
using Toy3D.Core.Entities;
using Toy3D.Core.Geometry;
using Toy3D.Core.Reflection;
using Toy3D.Scenes;

namespace Toy3D.Gameplay;

/// <summary>Example of one mesh prototype driving thousands of independent entities.</summary>
[EngineType("WaveField")]
public sealed class WaveField : PresentationScript
{
    [EngineProperty(Minimum = 1, Maximum = 256)] public int Columns { get; set; } = 128;
    [EngineProperty(Minimum = 1, Maximum = 256)] public int Rows { get; set; } = 96;
    [EngineProperty(Minimum = 0.01, Maximum = 10, Step = 0.01)] public float Spacing { get; set; } = 0.1f;
    [EngineProperty(Minimum = 0, Maximum = 20, Step = 0.05)] public float Height { get; set; } = 1.5f;
    [EngineProperty(Minimum = -10, Maximum = 10, Step = 0.05)] public float Speed { get; set; } = 1;
    [EngineProperty(Minimum = 0, Maximum = 64)] public int Workers { get; set; }
    public int LastChunks { get; private set; }
    public int LastWorkers { get; private set; }
    private EntityQuery _query;
    private double _clock;
    private bool _active;

    private readonly record struct Wave(float Ripple, float Phase, float Width);

    public override void Start()
    {
        if (Node.Get<EntityRenderer>() is not { Enabled: true } || Columns is < 1 or > 256 || Rows is < 1 or > 256 ||
            !(Spacing is >= 0.01f and <= 10 && Height is >= 0 and <= 20 && Speed is >= -10 and <= 10) || Workers is < 0 or > 64)
            throw new InvalidDataException("Check the wave field dimensions and attach an enabled Entity Renderer.");
        var store = Node.Scene.Entities;
        _query = store.Query.With<EntityVisual>().With<Wave>();
        _clock = 0;
        store.Create(_query, Columns * Rows, new Populate(Node.Id, Columns, Rows, Spacing));
        _active = true;
        Animate(true);
    }

    private readonly record struct Populate(Guid Prototype, int Columns, int Rows, float Spacing) : IEntityInitializer
    {
        public void Initialize(EntityBatch batch)
        {
            var waves = batch.Values<Wave>();
            var visuals = batch.Values<EntityVisual>();
            int z = Math.DivRem(batch.First, Columns, out int x);
            for (int i = 0; i < batch.Count; i++)
            {
                var p = new Vector3(x - (Columns - 1) * 0.5f, 0, z - (Rows - 1) * 0.5f) * Spacing;
                waves[i] = new(Vector3.Distance(p, new(1.6f, 0, -1.3f)) * 2.1f, p.X * 1.35f + p.Z * 0.9f, Spacing * 0.86f);
                visuals[i] = new(Prototype, new(p, Quaternion.Identity, Vector3.One), Vector4.One);
                if (++x == Columns) { x = 0; z++; }
            }
        }
    }

    public override void Update(in FrameTime time)
    {
        _clock += time.DeltaSeconds * Speed;
        Animate(false);
    }

    private void Animate(bool first)
    {
        var store = Node.Scene.Entities;
        store.Run(_query, new AnimateField(Node.Id, (float)_clock, Height, first), Workers);
        LastChunks = store.LastChunks;
        LastWorkers = store.LastWorkers;
    }

    private readonly record struct AnimateField(Guid Prototype, float Time, float Height, bool First) : IEntityJob
    {
        public void Execute(EntityChunk chunk)
        {
            var visuals = chunk.Values<EntityVisual>();
            var waves = chunk.Values<Wave>();
            for (int i = 0; i < visuals.Length; i++)
            {
                ref var visual = ref visuals[i];
                if (visual.Prototype != Prototype) continue;
                var wave = waves[i];
                float t = 0.5f + 0.32f * MathF.Cos(wave.Ripple - Time * 2.3f) + 0.18f * MathF.Sin(wave.Phase + Time * 1.7f);
                float height = wave.Width + Height * t;
                var p = visual.Current.Position;
                p.Y = height * 0.5f;
                visual.Move(new(p, Quaternion.Identity, new(wave.Width, height, wave.Width)));
                if (First) visual.Previous = visual.Current;
                var cyan = new Vector4(0.01f, 0.48f, 0.47f, 1);
                visual.Tint = t < 0.77f ? Vector4.Lerp(new(0.007f, 0.014f, 0.09f, 1), cyan, t * t / 0.5929f)
                    : Vector4.Lerp(cyan, new(1, 0.54f, 0.035f, 1), (t - 0.77f) / 0.23f);
            }
        }
    }

    private readonly record struct Clear(Guid Prototype) : IEntityJob
    {
        public void Execute(EntityChunk chunk)
        {
            var visuals = chunk.Values<EntityVisual>();
            for (int i = 0; i < visuals.Length; i++)
                if (visuals[i].Prototype == Prototype) chunk.Destroy(i);
        }
    }

    public override void Stop()
    {
        if (!_active) return;
        Node.Scene.Entities.Run(_query, new Clear(Node.Id));
        _active = false;
    }
}
