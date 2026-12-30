using System.Numerics;

namespace Toy3D.Rendering;

internal sealed partial class CoastTerrain
{
    // Coordinates use half-metre units so that shared endpoints stay identical on either side of zero.
    // Fix only changed edges. The render thread can still reference every old page until the batch commits.
    private static Page Stitch(Page page, Dictionary<Address, Page> pages)
    {
        var key = page.Key;
        int step = 1 << key.Level;
        int startX = key.X * Cells * step, startZ = key.Z * Cells * step;
        Vector4[]? patched = null;
        for (int i = 0; i <= Cells; i++)
        {
            Edge(i, 0);
            Edge(i, Cells);
            if (i == 0 || i == Cells) continue;
            Edge(0, i);
            Edge(Cells, i);
        }
        return patched == null ? page : page.WithEdges(patched);

        void Edge(int x, int z)
        {
            int wx = startX + x * step, wz = startZ + z * step;
            int index = z * Side + x;
            Vector4 v = Boundary(wx, wz, key.Level, pages);
            if (v == page.Texels[index]) return;
            patched ??= (Vector4[])page.Texels.Clone();
            patched[index] = v;
        }
    }

    private static Vector4 Boundary(int wx, int wz, int level, Dictionary<Address, Page> pages)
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
            if (owner == null) continue;
            int dx = wx - owner.Key.X * size, dz = wz - owner.Key.Z * size;
            if (dx % scale == 0 && dz % scale == 0)
                return owner.Source[(dz / scale) * Side + dx / scale];
            int ax = wx - dx % scale, az = wz - dz % scale;
            int bx = ax + (edgeX ? 0 : scale), bz = az + (edgeZ ? 0 : scale);
            float t = (dx % scale + dz % scale) / (float)scale;
            return Vector4.Lerp(Boundary(ax, az, l, pages), Boundary(bx, bz, l, pages), t);
        }
        throw new InvalidOperationException("Surface boundary has no owning tile.");
    }
}
