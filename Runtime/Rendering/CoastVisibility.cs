using System.Numerics;
using static Toy3D.Rendering.CoastTerrain;

namespace Toy3D.Rendering;

/// <summary>Direct-draw fallback. Uses the same local coordinates, group IDs and frustum as the compute pass.</summary>
internal sealed class CoastVisibility
{
    internal const int GroupCount = 13;
    public List<uint>[] Groups { get; } = Enumerable.Range(0, GroupCount).Select(_ => new List<uint>()).ToArray();

    // Only trees can cross-fade between two primary groups and use either shadow group.
    // Terrain cascades index distinct lists with a fixed Capacity stride.
    internal static uint IndexWords(uint instances) => checked(4 * instances + 3 * Capacity);

    internal static void Layout(ReadOnlySpan<Item> items, Span<uint> offsets, uint first)
    {
        if (items.Length > MaxObjects || offsets.Length != GroupCount + 1)
            throw new ArgumentOutOfRangeException();
        offsets.Clear();
        foreach (ref readonly var item in items)
        {
            int kind = (int)item.Shape.W;
            if ((uint)kind > (int)Kind.Building || kind != item.Shape.W)
                throw new InvalidDataException("Unknown terrain instance kind.");
            if (kind is (int)Kind.Pine or (int)Kind.Impostor)
            {
                offsets[2]++;
                offsets[3]++;
                offsets[8]++;
                offsets[9]++;
            }
            else
            {
                offsets[kind == (int)Kind.Ground && item.Shape.Y >= 2 ? 12 : kind]++;
                offsets[kind + 6]++;
            }
        }
        if (offsets[6] > Capacity) throw new InvalidDataException("Terrain page count exceeds the shadow budget.");
        if (offsets[6] != 0) offsets[6] = 3 * Capacity;
        for (int i = 0; i < GroupCount; i++)
        {
            uint count = offsets[i];
            offsets[i] = first;
            first = checked(first + count);
        }
        offsets[GroupCount] = first;
    }

    public uint Overlap { get; private set; }
    public uint[] Map { get; } = new uint[256 * 256];

    public static bool Intersects(Matrix4x4 m, Vector3 center, float radius)
    {
        var x = new Vector4(m.M11, m.M21, m.M31, m.M41);
        var y = new Vector4(m.M12, m.M22, m.M32, m.M42);
        var z = new Vector4(m.M13, m.M23, m.M33, m.M43);
        var w = new Vector4(m.M14, m.M24, m.M34, m.M44);
        return Inside(w + x) && Inside(w - x) && Inside(w + y) && Inside(w - y) && Inside(z) && Inside(w - z);

        bool Inside(Vector4 p) =>
            Vector4.Dot(p, new(center, 1)) >= -radius * new Vector3(p.X, p.Y, p.Z).Length();
    }

    // Matches appendCaster in cull.comp.glsl. The atlas has three square orthographic views.
    internal static uint RejectedCascades(ReadOnlySpan<Matrix4x4> lights, Vector3 center, float radius)
    {
        if (lights.IsEmpty) return 0;
        uint rejected = lights.Length == 1 ? 3u : 0u;
        int level = 3 - lights.Length;
        foreach (ref readonly var light in lights)
        {
            var clip = Vector3.Transform(center, light);
            float extent = radius * new Vector3(light.M11, light.M21, light.M31).Length();
            if (Math.Max(Math.Abs(clip.X), Math.Abs(clip.Y)) > 1.0001f + extent) rejected |= 1u << level;
            level++;
        }
        return rejected;
    }

    public void Build(IReadOnlyList<Item> items, Matrix4x4 vp, Vector3 eye, bool frustum, bool impostors, bool diagnostic,
        ReadOnlySpan<Matrix4x4> lights = default)
    {
        Overlap = 0;
        foreach (var group in Groups) group.Clear();
        if (diagnostic) Array.Clear(Map);
        for (int i = 0; i < items.Count; i++)
        {
            var instance = items[i];
            var b = instance.Bounds;
            var center = new Vector3(b.X, b.Y, b.Z);
            var kind = (Kind)instance.Shape.W;
            if (kind == Kind.Impostor) kind = Kind.Pine;
            float distance = Vector3.Distance(eye, center);
            var shadowKind = kind == Kind.Pine && impostors && distance >= 59 ? Kind.Impostor : kind;
            if (distance < 510 + instance.Radius && (kind != Kind.Grass || distance < 22))
            {
                uint rejected = RejectedCascades(lights, center, instance.Radius);
                if (rejected != 7) Groups[6 + (int)shadowKind].Add((uint)i | (rejected << 16));
            }
            if (instance.Hidden || kind == Kind.Grass && distance > 43) continue;
            float height = MathF.Abs(center.Y - eye.Y);
            bool card = kind == Kind.Pine && impostors && distance > 47 && height < 0.87f * distance;
            bool crossFade = card && (distance < 59 || height > 0.75f * distance);
            if (card && !crossFade) kind = Kind.Impostor;
            bool visible = !frustum || Intersects(vp, center, instance.Radius);
            int group = kind == Kind.Ground && instance.Shape.Y >= 2 ? 12 : (int)kind;
            if (visible)
            {
                Groups[group].Add((uint)i);
                if (crossFade)
                {
                    Groups[(int)Kind.Impostor].Add((uint)i);
                    Overlap++;
                }
            }
            if (diagnostic) Mark(center, eye, visible);
        }
    }

    public void Mark(Vector3 center, Vector3 eye, bool visible)
    {
        int x = (int)MathF.Floor(center.X - eye.X + 128);
        int z = (int)MathF.Floor(center.Z - eye.Z + 128);
        if ((uint)x >= 256 || (uint)z >= 256) return;
        int cell = x + 256 * z;
        Map[cell] = Math.Max(Map[cell], visible ? 1u : 2u);
    }
}
