using System.Numerics;
using static Toy3D.Rendering.CoastTerrain;

namespace Toy3D.Rendering;

/// <summary>Half-open world cells. A page owns its minimum corner, including at negative coordinates.</summary>
internal readonly record struct TerrainLayout(int X, int Z, bool Lod, bool Clipmap)
{
    public static TerrainLayout At(Vector3 eye, bool lod, bool clipmap)
    {
        if (!float.IsFinite(eye.LengthSquared()) || eye.LengthSquared() > 1e14f)
            throw new ArgumentOutOfRangeException(nameof(eye));
        return new((int)MathF.Floor(eye.X / (TileSize * 2)), (int)MathF.Floor(eye.Z / (TileSize * 2)), lod, clipmap);
    }

    public static Address Locate(Vector2 position, int level)
    {
        if ((uint)level >= Levels) throw new ArgumentOutOfRangeException(nameof(level));
        int width = TileSize << level;
        return new(checked((int)MathF.Floor(position.X / width)), checked((int)MathF.Floor(position.Y / width)), level);
    }

    public Address[] Pages()
    {
        List<Address> addresses = new(Capacity);
        int end = Lod ? Levels - 1 : 0;
        if (!Clipmap && Lod)
        {
            // Distance-adaptive quadtree. Only the four central cells along either axis can refine.
            // Consequently each level spans at most 8x8 virtual addresses, including over a sign change.
            int cx = (X >> end) * 2, cz = (Z >> end) * 2;
            var center = new Vector2(X * 32 + 16, Z * 32 + 16);
            for (int z = cz - 4; z < cz + 4; z++)
            for (int x = cx - 4; x < cx + 4; x++) Split(new(x, z, end));
            return [.. addresses];

            void Split(Address key)
            {
                var p = (center - key.Corner) / key.Size - new Vector2(0.5f);
                if (key.Level == 0 || p.LengthSquared() >= 3.9f)
                {
                    addresses.Add(key);
                    return;
                }
                for (int j = 0; j <= 1; j++)
                for (int i = 0; i <= 1; i++) Split(new(2 * key.X + i, 2 * key.Z + j, key.Level - 1));
            }
        }
        for (int level = 0; level <= end; level++)
        {
            int cx = (X >> level) * 2, cz = (Z >> level) * 2;
            int innerX = level > 0 ? X >> (level - 1) : 0;
            int innerZ = level > 0 ? Z >> (level - 1) : 0;
            for (int z = cz - 4; z < cz + 4; z++)
            for (int x = cx - 4; x < cx + 4; x++)
            {
                if (level > 0 && x >= innerX - 2 && x < innerX + 2 && z >= innerZ - 2 && z < innerZ + 2) continue;
                addresses.Add(new(x, z, level));
            }
        }
        return [.. addresses];
    }
}
