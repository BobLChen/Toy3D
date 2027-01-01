using System.Numerics;
using Toy3D.Assets;

namespace Toy3D.Scenes;

/// <summary>Normalized FBX blend channel. A manual weight takes precedence until cleared.</summary>
public sealed class MorphChannel
{
    public string Name { get; }
    public int Element { get; }
    public float Default { get; }
    public float Weight => _manual ?? Animated;
    public bool Overridden => _manual.HasValue;
    internal float Animated, Target, Upper, Third, Previous;
    private float? _manual;

    internal MorphChannel(int element, string name, float initial)
    {
        Element = element;
        Name = name;
        Default = Animated = Target = Previous = initial;
    }

    public void Override(float value)
    {
        if (!float.IsFinite(value)) throw new ArgumentOutOfRangeException(nameof(value));
        _manual = value;
    }

    public void Reset() => _manual = null;
}

// Shared by the material slots of one mesh on one actor. Use the asset's read-only
// vertices until a channel changes, then reuse the private copy even on return to rest.
internal sealed class MorphSource
{
    private struct Binding(MorphChannel channel, MorphCurve curve)
    {
        private float _last;
        public readonly bool Changed => _last != channel.Weight;

        public void Apply(Span<Vertex> vertices)
        {
            _last = channel.Weight;
            if (_last != 0) curve.Apply(vertices, _last);
        }
    }

    private readonly Binding[] _bindings;
    public Vertex[]? Vertices { get; private set; }
    public ulong Revision { get; private set; } = 1;

    public MorphSource(MorphCurve[] curves, Dictionary<int, MorphChannel> channels)
    {
        _bindings = new Binding[curves.Length];
        for (int i = 0; i < curves.Length; i++) _bindings[i] = new(channels[curves[i].Element], curves[i]);
    }

    public void Update(Vertex[] original)
    {
        foreach (ref readonly var binding in _bindings.AsSpan())
        {
            if (!binding.Changed) continue;
            Vertices ??= new Vertex[original.Length];
            original.CopyTo(Vertices, 0);
            foreach (ref var item in _bindings.AsSpan()) item.Apply(Vertices);
            Revision++;
            return;
        }
    }
}

/// <summary>Immutable sparse offsets for all seam duplicates, shared by instances of the same mesh.</summary>
internal sealed class MorphCurve
{
    private readonly record struct Offset(int Vertex, Vector3 Position, Vector3 Normal);
    private readonly record struct Frame(float At, Offset[] Offsets);
    private readonly Frame[] _frames;
    public int Element { get; }

    public MorphCurve(ModelMorphChannel data, ControlPointMap indices,
        ModelSceneData model, AssetManager assets, ref int remaining)
    {
        Element = data.Element;
        var keys = new SortedDictionary<float, Offset[]> { [0] = [] };
        foreach (var key in data.Keys)
        {
            if (key.Weight == 0) continue;
            var shape = assets.ReadFields(model.Elements[key.Shape].Asset, AssetKind.Morph, MorphTarget.Load);
            var offsets = new List<Offset>();
            for (int i = 0; i < shape.ControlPoints.Length; i++)
            {
                float multiplier = shape.Weights.Length == 0 ? 1 : shape.Weights[i];
                var position = shape.Positions[i] * multiplier;
                var normal = shape.Normals.Length == 0 ? default : shape.Normals[i] * multiplier;
                if (!float.IsFinite(position.LengthSquared() + normal.LengthSquared()))
                    throw new InvalidDataException("Non-finite morph offset.");
                for (int index = indices.First(shape.ControlPoints[i]); index >= 0; index = indices.Next(index))
                {
                    if (--remaining < 0) throw new InvalidDataException("Too many morph offsets.");
                    offsets.Add(new(index, position, normal));
                }
            }
            keys[key.Weight] = offsets.ToArray();
        }
        _frames = keys.Select(k => new Frame(k.Key, k.Value)).ToArray();
    }

    public void Apply(Span<Vertex> vertices, float weight)
    {
        int upper = 0;
        while (upper < _frames.Length && _frames[upper].At < weight) upper++;
        if (upper == 0 || upper == _frames.Length)
            Add(vertices, _frames[Math.Min(upper, _frames.Length - 1)], 1);
        else
        {
            var a = _frames[upper - 1];
            var b = _frames[upper];
            float t = (weight - a.At) / (b.At - a.At);
            Add(vertices, a, 1 - t);
            Add(vertices, b, t);
        }
    }

    private static void Add(Span<Vertex> vertices, Frame frame, float weight)
    {
        if (weight == 0) return;
        foreach (var offset in frame.Offsets)
        {
            ref var v = ref vertices[offset.Vertex];
            v = new(v.Position + offset.Position * weight, v.Normal + offset.Normal * weight, v.UV);
        }
    }
}
