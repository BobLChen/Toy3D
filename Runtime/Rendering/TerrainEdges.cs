using System.Numerics;

namespace Toy3D.Rendering;

internal sealed partial class CoastTerrain
{
    // Coordinates use half-metre units so that shared endpoints stay identical on either side of zero.
    // Fix only changed edges. The render thread can still reference every old page until the batch commits.
    private static Page Stitch(Page page, Dictionary<Address, Page> pages, bool fresh)
    {
        var key = page.Key;
        int step = 1 << key.Level;
        int startX = key.X * Cells * step, startZ = key.Z * Cells * step;
        Page? patched = null;
        Corner(0, 0);
        Corner(0, Cells);
        Corner(Cells, 0);
        Corner(Cells, Cells);
        Edge(0, 0, 1, 0);
        Edge(0, Cells, 1, 0);
        Edge(0, 0, 0, 1);
        Edge(Cells, 0, 0, 1);
        patched?.RefreshBounds();
        return patched ?? page;

        void Patch(int index, Vector4 value)
        {
            if (value == page.Texels[index]) return;
            patched ??= page.BeginPatch(fresh);
            patched.Texels[index] = value;
        }

        void Corner(int x, int z) =>
            Patch(z * Side + x, Boundary(startX + x * step, startZ + z * step, key.Level, pages));

        void Edge(int x, int z, int dx, int dz)
        {
            // All levels are aligned to powers of two. A same-level or coarser
            // tile cannot start or end inside this open edge, only at a corner.
            int wx = startX + x * step, wz = startZ + z * step;
            var owner = Owner(wx + dx * step, wz + dz * step, key.Level, pages);
            int first = z * Side + x, stride = dz * Side + dx;
            if (owner.Key.Level == key.Level)
            {
                if (owner.Key == key && !page.Stitched) return;
                int offset = ((key.Z - owner.Key.Z) * Side + key.X - owner.Key.X) * Cells;
                for (int i = 1; i < Cells; ++i)
                {
                    int index = first + stride * i;
                    Patch(index, owner.BoundarySample(index + offset));
                }
                return;
            }
            for (int i = 1; i < Cells; ++i)
                Patch(first + stride * i, SampleBoundary(owner, wx + dx * step * i, wz + dz * step * i, pages));
        }
    }

    private static Vector4 Boundary(int wx, int wz, int level, Dictionary<Address, Page> pages) =>
        SampleBoundary(Owner(wx, wz, level, pages), wx, wz, pages);

    private static Page Owner(int wx, int wz, int level, Dictionary<Address, Page> pages)
    {
        // A coarser edge owns intermediate fine vertices. At the same level prefer authored data,
        // breaking ties by address. Resolve its endpoints before interpolating at T junctions.
        for (int l = Levels - 1; l >= level; l--)
        {
            int scale = 1 << l;
            int size = Cells * scale;
            int u = wx >> (5 + l), v = wz >> (5 + l);
            bool edgeX = wx % size == 0, edgeZ = wz % size == 0;
            if (!edgeX && !edgeZ) continue;
            Page? owner = null;
            for (int z = edgeZ ? v - 1 : v; z <= v; z++)
            for (int x = edgeX ? u - 1 : u; x <= u; x++)
                if (pages.TryGetValue(new(x, z, l), out var candidate) &&
                    (owner == null || (!owner.Authored && candidate.Authored))) owner = candidate;
            if (owner != null) return owner;
        }
        throw new InvalidOperationException("Surface boundary has no owning tile.");
    }

    private static Vector4 SampleBoundary(Page owner, int wx, int wz, Dictionary<Address, Page> pages)
    {
        int level = owner.Key.Level, scale = 1 << level;
        int dx = wx - owner.Key.X * Cells * scale, dz = wz - owner.Key.Z * Cells * scale;
        if (dx % scale == 0 && dz % scale == 0)
            return owner.BoundarySample((dz / scale) * Side + dx / scale);
        int ax = wx - dx % scale, az = wz - dz % scale;
        int bx = ax + (dx % scale == 0 ? 0 : scale), bz = az + (dz % scale == 0 ? 0 : scale);
        float t = (dx % scale + dz % scale) / (float)scale;
        return Vector4.Lerp(Boundary(ax, az, level, pages), Boundary(bx, bz, level, pages), t);
    }
}
