using static WestLake.Tile;

namespace WestLake;

// Local Arnis coordinates increase east and south. The annotated bridge way includes
// both approaches. A shorter stone arch spans the open channel between them.
internal sealed class Landmarks(Anvil map)
{
    private readonly Random _random = new(28538289);
    private const int WaterY = Lake.Sea;
    private const double East = 0.596, South = 0.803;

    private static (int X, int Z) Position(double along, double across) =>
        ((int)Math.Round(416 + East * along + South * across), (int)Math.Round(283 - South * along + East * across));

    private void Box(int x, int y, int z, int rx, int height, int rz, Tile tile)
    {
        for (int i = x - rx; i <= x + rx; i++)
        for (int j = z - rz; j <= z + rz; j++)
        for (int h = y; h < y + height; h++) map.Set(i, h, j, tile);
    }

    public void Build()
    {
        Causeway();
        // Peach and willow avenue. Use two independent rows so their crowns never form a solid tunnel.
        for (int s = -64; s > -510; s -= 12)
        for (int sign = -1; sign <= 1; sign += 2)
        {
            var (x, z) = Position(s + sign * 2, sign * 11.5);
            if (map.Lake.Get(x, 16, z) != Grass) continue;
            Tree(x, 17, z, (s / 12 + sign) % 2 != 0);
        }
        foreach (int s in new[] { -47, -29, 29, 47 })
        for (int sign = -1; sign <= 1; sign += 2)
        {
            var (x, z) = Position(s, sign * (s is 29 or -29 ? 5 : 6));
            Lamp(x, 17, z);
        }
        // Red columns, double eaves and the commemorative stele near the north landing.
        // The automatic roof over the old footprint also crosses the north and west edges.
        Box(443, 13, 214, 16, 4, 9, Granite);
        Box(443, 17, 214, 16, 19, 9, Air);
        Box(437, 13, 202, 6, 4, 2, Tile.Path);
        Box(437, 17, 202, 6, 19, 2, Air);
        for (int i = 0; i < 4; ++i)
        {
            Box(437, 13, 199 - i, 4, 4 - i, 0, Tile.Path);
            Box(437, 17 - i, 199 - i, 4, 19, 0, Air);
        }
        Pavilion(435, 214, 6, 4, false);
        Pavilion(450, 215, 3, 3, true);
        Box(450, 17, 215, 1, 1, 1, Slate);
        Box(450, 18, 215, 0, 3, 0, Granite);
        Box(450, 21, 215, 1, 1, 0, Ivory);
        for (int x = 426; x <= 455; x++)
        {
            map.Set(x, 16, 224, Tile.Path);
            if ((x % 4) == 0) map.Set(x, 17, 224, DarkWood);
        }
        for (int z = 221; z <= 234; z++)
        for (int x = 447; x <= 459; x++)
        {
            Box(x, 13, z, 0, 4, 0, x < 450 ? Grass : Tile.Path);
            Box(x, 17, z, 0, 17, 0, Air);
        }
        Tree(445, 17, 221, true);
        Tree(431, 17, 221, false);
        Tree(455, 17, 207, false);
        Tree(448, 17, 228, true);
        for (int i = 0; i < 4300; i++)
        {
            int x = _random.Next(377, 442), z = _random.Next(186, 254);
            int dx = x - 411, dz = z - 218;
            if (dx * dx + dz * dz > 1180 || map.Lake.Get(x, 14, z) != Water || map.Lake.Get(x, 15, z) != Air) continue;
            if (Math.Sin(x * 0.37) + Math.Cos(z * 0.48) > -0.2) map.Set(x, 15, z, Lotus);
        }
        Pagoda();
        Boat(392, 270, true);
        Boat(443, 287, true);
        Boat(380, 299, false);
        Boat(413, 334, true);
        Boat(478, 265, false);
    }

    private void Causeway()
    {
        for (int z = 212; z < Lake.Depth; z++)
        for (int x = 80; x < 481; x++)
        {
            double s = (x - 416) * East - (z - 283) * South;
            if (s > 72) continue;
            double across = Math.Abs((x - 416) * South + (z - 283) * East);
            double run = Math.Abs(s);
            double half = 5.5 + Math.Clamp((run - 23) * 0.21, 0, s > 0 ? 4 : 11);
            if (across >= half) continue;
            int top = 16 + (int)Math.Clamp(Math.Ceiling((24 - run) / 6), 0, 4);
            int bottom = run < 4.4 ? 15 + (int)Math.Sqrt(20 - s * s) : 9;
            for (int y = 9; y < bottom; ++y) map.Set(x, y, z, y <= WaterY ? Water : Air);
            for (int y = bottom; y < top; ++y)
            {
                var tile = y == bottom && run < 5 || across > half - 1.3 && Math.Abs(run - 5) < 0.8 ? Ivory :
                    y <= WaterY && across < half - 1.5 ? Earth : _random.Next(6) == 0 ? Granite : Slate;
                map.Set(x, y, z, tile);
            }
            var surface = across > half - 1.3 ? Granite :
                across > 8.5 && across < 13.5 && half > 14 ? Grass :
                across > 4.3 ? Tile.Path : run < 24 ? Granite : Road;
            map.Set(x, top, z, surface);
            for (int y = top + 1; y <= 37; y++) map.Set(x, y, z, Air);
            if (run <= 25 && across > half - 1.3)
            {
                map.Set(x, top + 1, z, Tile.Path);
                if (Math.Abs(s - Math.Round(s / 4.8) * 4.8) < 0.65)
                    map.Set(x, top + 2, z, Ivory);
            }
            if (surface == Grass && _random.Next(6) == 0)
                map.Set(x, top + 1, z, _random.Next(3) == 0 ? Flower : Reed);
        }
    }

    private void Lamp(int x, int y, int z)
    {
        Box(x, y, z, 0, 3, 0, DarkWood);
        map.Set(x, y + 3, z, Lantern);
        map.Set(x, y + 4, z, Roof);
    }

    private void Tree(int x, int y, int z, bool willow)
    {
        int h = willow ? _random.Next(7, 11) : _random.Next(4, 7);
        Box(x, y, z, 0, h, 0, Trunk);
        for (int i = 0; i < 4; i++)
        {
            int dx = i % 2 == 0 ? 1 : -1, dz = i < 2 ? 1 : -1;
            int cx = x + dx * 2, cz = z + dz * 2, cy = y + h - _random.Next(2);
            map.Set(x + dx, cy - 2, z + dz, Trunk);
            int radius = willow ? 3 : 2;
            for (int a = -radius; a <= radius; a++)
            for (int b = -radius; b <= radius; b++)
            {
                int r = a * a + b * b;
                if (r > radius * radius + _random.Next(3)) continue;
                int bottom = cy - 1;
                if (willow && r >= 6 && _random.Next(3) != 0) bottom -= _random.Next(2, h - 1);
                for (int k = Math.Max(y + 2, bottom); k <= cy + 1 + _random.Next(2) - r / 5; k++)
                    if (map.Lake.Get(cx + a, k, cz + b) == Air)
                        map.Set(cx + a, k, cz + b, willow ? Willow : Peach);
            }
        }
    }

    private void Pavilion(int x, int z, int a, int b, bool high)
    {
        Box(x, 16, z, a + 1, 1, b + 1, Ivory);
        foreach (int side in new[] { -1, 1 })
        {
            for (int i = -a; i <= a; i += 3) Box(x + i, 17, z + b * side, 0, 6, 0, Red);
            Box(x, 22, z + b * side, a, 1, 0, DarkWood);
            Box(x + a * side, 22, z, 0, 1, b, Red);
            Box(x + a * side, 17, z, 0, 1, b, Red);
            for (int i = -a; i <= a; i++)
                if (Math.Abs(i) > 1) map.Set(x + i, 17, z + b * side, Red);
            foreach (int corner in new[] { -1, 1 })
            {
                map.Set(x + a * side, 21, z + (b + 1) * corner, Lantern);
                map.Set(x + a * side, 20, z + (b + 1) * corner, Red);
            }
        }
        RoofAt(23, a + 2, b + 2);
        if (high)
        {
            Box(x, 26, z, 2, 2, 2, Red);
            RoofAt(28, 4, 4);
            Box(x, 32, z, 0, 2, 0, Gold);
        }
        void RoofAt(int y, int w, int d)
        {
            for (int i = -w; i <= w; i++)
            for (int j = -d; j <= d; j++)
            {
                int edge = Math.Min(w - Math.Abs(i), d - Math.Abs(j));
                int tip = Math.Max(0, 2 - (w - Math.Abs(i)) - (d - Math.Abs(j)));
                int rise = edge * edge / (d + 2) + tip;
                int bottom = tip == 2 ? 1 : 0;
                Box(x + i, y + bottom, z + j, 0, rise + 1 - bottom, 0, Roof);
                if (edge == d || tip == 2) map.Set(x + i, y + rise + 1, z + j, tip == 2 ? Gold : Slate);
            }
        }
    }

    private void Pagoda()
    {
        const int x = 65, z = 12;
        Box(x, 74, z, 10, 54, 9, Air);
        Box(x, 72, z, 10, 3, 9, Tile.Path);
        for (int level = 0; level < 7; level++)
        {
            int y = 75 + level * 6;
            int width = 5 - level / 3;
            for (int i = -7; i <= 7; i++)
            for (int j = -7; j <= 7; j++)
            {
                float radius = Math.Max(Math.Max(Math.Abs(i), Math.Abs(j)), (Math.Abs(i) + Math.Abs(j)) * 0.707f);
                if (radius <= width + 0.35f)
                {
                    Box(x + i, y, z + j, 0, 5, 0, Clay);
                    if (i == 0 || j == 0) Box(x + i, y + 1, z + j, 0, 3, 0, DarkWood);
                }
                if (radius <= width + 2) map.Set(x + i, y + 4, z + j, Roof);
                if (radius <= width + 1) map.Set(x + i, y + 5, z + j, Slate);
            }
        }
        Box(x, 117, z, 1, 2, 1, Roof);
        Box(x, 119, z, 0, 4, 0, Gold);
    }

    private void Boat(int x, int z, bool canopy)
    {
        for (int i = -5; i <= 5; i++)
        {
            int r = Math.Abs(i) > 3 ? 0 : 1;
            Box(x + i, 14, z, 0, 1, r, Wood);
            if (Math.Abs(i) >= 4) map.Set(x + i, 15, z, DarkWood);
            else foreach (int side in new[] { -1, 1 }) map.Set(x + i, 15, z + side, DarkWood);
            if (Math.Abs(i) == 3) map.Set(x + i, 15, z, Wood);
            if (!canopy || Math.Abs(i) > 2) continue;
            for (int j = -1; j <= 1; j++)
            {
                if (Math.Abs(i) == 2 && j != 0) Box(x + i, 16, z + j, 0, 2, 0, Red);
                map.Set(x + i, j == 0 ? 19 : 18, z + j, j == 0 ? Slate : Roof);
                if (i == 0 && j != 0) map.Set(x, 17, z + j, Lantern);
            }
        }
    }
}
