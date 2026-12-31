using System.Numerics;
using Toy3D.Core.Geometry;
using Toy3D.Rendering;

namespace WestLake;

// A cell's potentially visible set is independent of camera orientation. Build on first visit
// and retain a bounded number of sets. Only continuous solid columns can certify occlusion.
internal sealed class LakeVisibility
{
    private readonly byte[] _columns = new byte[Lake.Plane];
    private readonly Dictionary<Cell, bool[]> _cache = [];
    private const int Side = 8, Height = 4;

    public LakeVisibility(Lake lake)
    {
        for (int z = 0; z < Lake.Depth; ++z)
        for (int x = 0; x < Lake.Width; ++x)
            Refresh(lake, x, z);
    }

    public void Refresh(Lake lake, int x, int z)
    {
        int h = 0;
        while (h < Lake.Height && Lake.Solid(lake.Get(x, h, z))) ++h;
        _columns[x + z * Lake.Width] = (byte)h;
        _cache.Clear();
    }

    public bool[] Hidden(Vector3 eye, ReadOnlySpan<ProceduralSurface> surfaces)
    {
        var cell = new Cell((int)eye.X / Side * Side, (int)eye.Y / Height * Height, (int)eye.Z / Side * Side);
        if (_cache.TryGetValue(cell, out var existing)) return existing;
        if (_cache.Count >= 128) _cache.Remove(_cache.Keys.First());
        var set = new bool[surfaces.Length];
        var source = new Bounds(cell.Position, cell.Position + new Vector3(Side, Height, Side));
        for (int i = 0; i < set.Length; ++i)
        {
            ref readonly var surface = ref surfaces[i];
            set[i] = Occluded(source, surface.Mesh.Bounds[surface.Part]);
        }
        _cache.Add(cell, set);
        return set;
    }

    internal bool Occluded(Bounds a, Bounds b) =>
        Across(a, b, false) || Across(a, b, true);

    private bool Across(Bounds a, Bounds b, bool swap)
    {
        int axis = swap ? 2 : 0, lateral = 2 - axis;
        if (a.Min[axis] > b.Max[axis]) (a, b) = (b, a);
        float start = a.Max[axis], end = b.Min[axis];
        if (start + 1 > end) return false;
        // At a separating plane, every segment between the two boxes crosses inside
        // this conservative interval. Skipped slices can only leave extra geometry visible.
        float nearScale = 1 / (b.Max[axis] - start), farScale = 1 / (end - a.Min[axis]);
        int step = Math.Max(1, (int)((end - start) / 48));
        for (int i = (int)MathF.Ceiling(start); i < end && i < (swap ? Lake.Depth : Lake.Width); i += step)
        {
            if (i + .5f >= end) break;
            float t0 = (i + .5f - start) * nearScale, t1 = (i + .5f - a.Min[axis]) * farScale;
            float top = float.Lerp(a.Max.Y, b.Max.Y, a.Max.Y > b.Max.Y ? t0 : t1) + .01f;
            int low = (int)MathF.Floor(float.Lerp(a.Min[lateral], b.Min[lateral],
                a.Min[lateral] < b.Min[lateral] ? t0 : t1) - .01f);
            int high = (int)MathF.Floor(float.Lerp(a.Max[lateral], b.Max[lateral],
                a.Max[lateral] > b.Max[lateral] ? t0 : t1) + .01f);
            if (low < 0 || high >= (swap ? Lake.Width : Lake.Depth)) continue;
            int j = low;
            while (j <= high && _columns[swap ? j + i * Lake.Width : i + j * Lake.Width] > top) ++j;
            if (j > high) return true;
        }
        return false;
    }
}
