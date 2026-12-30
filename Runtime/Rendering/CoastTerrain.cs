using System.Numerics;

namespace Toy3D.Rendering;

/// <summary>Nested heightfield rings. A virtual address names a level and tile, independent of its atlas slot.</summary>
internal sealed class CoastTerrain
{
    public const int Cells = 32, Side = Cells + 1, PageSize = Side * Side, Levels = 7;
    public const int TileSize = 16, Capacity = 64 + (Levels - 1) * 48;
    public const int MaxObjects = 65536;
    public const int AtlasSize = PageSize * Capacity, VirtualPages = Levels * 64;
    public const int TableOffset = 2 * AtlasSize, DirtyOffset = TableOffset + VirtualPages;
    public Vector4[] Table { get; } = new Vector4[VirtualPages];
    public Vector4[] Dirty { get; } = new Vector4[Capacity];
    public readonly record struct Address(int X, int Z, int Level)
    {
        public int Size => TileSize << Level;
        public int VirtualId => Level * 64 + (Z & 7) * 8 + (X & 7);
        public Vector2 Corner => new(X * Size, Z * Size);
    }

    public enum Kind { Ground, Boulder, Pine, Impostor, Grass, Building }
    public readonly record struct Item(Vector4 Bounds, Vector4 Shape, Vector4 Color);
    private sealed class Page(Address key, int slot)
    {
        public readonly Address Key = key;
        public readonly int Slot = slot;
        public readonly Vector4[] Texels = new Vector4[PageSize];
        public readonly List<Item> Props = [];
        public float Low = float.MaxValue, High = float.MinValue;
    }

    private readonly Dictionary<Address, Page> _pages = [];
    private readonly Stack<int> _free = new(Enumerable.Range(0, Capacity).Reverse());
    private readonly HashSet<Address> _active = [];
    private readonly Dictionary<(int X, int Y, int Z), HashSet<Address>> _visibility = [];
    private readonly List<(int Slot, Vector4[] Values)> _changes = [];
    private (int X, int Y, int Z, int Seed, bool Foliage, bool Grass, bool Pvs)? _cell;
    private int _seed;
    public Vector3 Origin { get; private set; }
    public IReadOnlyList<(int Slot, Vector4[] Values)> Changes => _changes;
    public List<Item> Items { get; } = [];
    public int Resident => _pages.Count;
    public int HiddenCells { get; private set; }
    public int VisibilityBuilds { get; private set; }
    public int Evicted { get; private set; }
    public const float BeaconY = 5.4f;
    public static readonly Vector3 Beacon = new(-10, BeaconY, -18);

    public static uint Hash(int x, int z, int seed)
    {
        uint h = (uint)x * 0x8DA6B343u ^ (uint)z * 0xD8163841u ^ (uint)seed * 0xCB1AB31Fu;
        h = (h ^ (h >> 16)) * 0x7feb352du;
        h = (h ^ (h >> 15)) * 0x846ca68bu;
        return h ^ (h >> 16);
    }

    private static float Fade(float a, float b, float x)
    {
        float t = Math.Clamp((x - a) / (b - a), 0, 1);
        return t * t * (3 - 2 * t);
    }

    private float Noise(float x, float z)
    {
        int u = (int)MathF.Floor(x), v = (int)MathF.Floor(z);
        float sx = Fade(0, 1, x - u), sz = Fade(0, 1, z - v);
        float a = float.Lerp(Hash(u, v, _seed), Hash(u + 1, v, _seed), sx);
        float b = float.Lerp(Hash(u, v + 1, _seed), Hash(u + 1, v + 1, _seed), sx);
        return float.Lerp(a, b, sz) * (2f / uint.MaxValue) - 1;
    }

    public float Height(float x, float z)
    {
        float detail = Noise(x * 0.14f, z * 0.14f) + 0.37f * Noise(x * 0.54f, z * 0.54f)
            + 0.11f * Noise(x * 1.8f, z * 1.8f);
        float distance = MathF.Sqrt(x * x + z * z);
        float coast = -10 - x + 0.26f * z + 5 * Noise(z * 0.042f, 0.45f);
        float baseHeight = -4 + 10 * Fade(-7, 9, coast) + MathF.Max(coast - 12, 0) * 0.24f;
        float head = Vector2.Distance(new(x, z), new(Beacon.X, Beacon.Z));
        float platform = BeaconY - 11 * Fade(6.5f, 12, head + detail * 1.45f);
        float cliff = 4.2f - 0.62f * (16 - z) - x * 0.21f;
        float land = MathF.Max(MathF.Max(platform, baseHeight), cliff);
        land += detail * float.Lerp(0.06f, 1.1f, Fade(5, 10, head));
        // A chain of distant islands with ridged, erosion-like octaves.
        float ridge = 0, amplitude = 1, frequency = 0.004f;
        for (int i = 0; i < 7; i++)
        {
            ridge += amplitude * (1 - MathF.Abs(Noise(x * frequency + 12.3f, z * frequency - 3.7f)));
            amplitude *= 0.54f;
            frequency *= 2.07f;
        }
        float peaks = (ridge - 1.19f) * 78 + 31 * Noise(x * 0.0075f, z * 0.0075f);
        peaks *= float.Lerp(0.72f, 1.55f, Fade(170, 690, distance));
        if (x > 0 && z < 0) peaks -= 99 * Fade(0.08f, 0.38f, x / distance);
        return float.Lerp(land, peaks, Fade(52, 150, distance));
    }

    public bool Update(Vector3 eye, int seed, bool foliage, bool grass, bool pvs)
    {
        if (!float.IsFinite(eye.LengthSquared()) || eye.LengthSquared() > 1e14f)
            throw new ArgumentOutOfRangeException(nameof(eye));
        var cell = ((int)MathF.Floor(eye.X / 8), (int)MathF.Floor(eye.Y / 8), (int)MathF.Floor(eye.Z / 8), seed, foliage, grass, pvs);
        _changes.Clear();
        if (_cell == cell) return false;
        _cell = cell;
        bool reseed = _seed != seed;
        _seed = seed;
        Origin = new(MathF.Floor(eye.X / 128) * 128, 0, MathF.Floor(eye.Z / 128) * 128);
        _active.Clear();
        int lastX = 0, lastZ = 0;
        for (int level = 0; level < Levels; level++)
        {
            int size = TileSize << level;
            int cx = (int)MathF.Floor(eye.X / (2 * size)) * 2;
            int cz = (int)MathF.Floor(eye.Z / (2 * size)) * 2;
            for (int z = cz - 4; z < cz + 4; z++)
            for (int x = cx - 4; x < cx + 4; x++)
            {
                if (level > 0 && x >= lastX - 2 && x < lastX + 2 && z >= lastZ - 2 && z < lastZ + 2) continue;
                _active.Add(new(x, z, level));
            }
            lastX = cx / 2;
            lastZ = cz / 2;
        }
        foreach (var (key, page) in _pages)
        {
            if (!reseed && _active.Contains(key)) continue;
            _pages.Remove(key);
            _free.Push(page.Slot);
            Evicted++;
        }
        List<Page> missing = [];
        foreach (var key in _active)
        {
            if (_pages.ContainsKey(key)) continue;
            var page = new Page(key, _free.Pop());
            _pages.Add(key, page);
            missing.Add(page);
        }
        Parallel.ForEach(missing, Fill);
        Array.Fill(Table, new Vector4(-1));
        foreach (var (address, page) in _pages)
            Table[address.VirtualId] = new(page.Slot, address.X, address.Z, address.Level);
        foreach (var page in missing)
        {
            Dirty[_changes.Count] = Table[page.Key.VirtualId];
            _changes.Add((page.Slot, page.Texels));
        }

        Items.Clear();
        HiddenCells = 0;
        if (reseed) _visibility.Clear();
        var cluster = (cell.Item1, cell.Item2, cell.Item3);
        HashSet<Address>? hidden = null;
        if (pvs && !_visibility.TryGetValue(cluster, out hidden))
        {
            var observer = new Vector3(cell.Item1 * 8 + 4, cell.Item2 * 8 + 8, cell.Item3 * 8 + 4);
            hidden = [];
            foreach (var page in _pages.Values)
                if (page.Props.Count > 0 && !PotentiallyVisible(observer, page)) hidden.Add(page.Key);
            if (_visibility.Count >= 64) _visibility.Remove(_visibility.Keys.First());
            _visibility.Add(cluster, hidden);
            VisibilityBuilds++;
        }
        foreach (var key in _active)
        {
            var page = _pages[key];
            float size = key.Size;
            var center = new Vector3(key.Corner.X + size * 0.5f, (page.Low + page.High) * 0.5f, key.Corner.Y + size * 0.5f);
            float radius = MathF.Sqrt(size * size * 0.5f + MathF.Pow((page.High - page.Low) * 0.5f, 2));
            Items.Add(new(new(center - Origin, radius + size * 0.12f),
                new(size, key.Level, key.VirtualId, (int)Kind.Ground), new(1, 1, 1, 1)));
            if (page.Props.Count == 0) continue;
            if (hidden?.Contains(key) == true) { HiddenCells++; continue; }
            foreach (var prop in page.Props)
            {
                var type = (Kind)prop.Shape.W;
                if (!foliage && type is Kind.Pine or Kind.Impostor || !grass && type == Kind.Grass) continue;
                if (Items.Count >= MaxObjects - 1) break;
                Items.Add(prop with { Bounds = prop.Bounds - new Vector4(Origin, 0) });
            }
        }
        if (Vector3.Distance(eye, Beacon) < 2000)
            Items.Add(new(new(Beacon + Vector3.UnitY * 6 - Origin, 18), new(1, 0, 0, (int)Kind.Building), Vector4.One));
        return true;
    }

    // Precompute the potentially visible vegetation cells for the current 8 m observer cluster.
    private bool PotentiallyVisible(Vector3 eye, Page page)
    {
        var p = page.Key.Corner;
        var center = p + new Vector2(page.Key.Size * 0.5f);
        if (Vector2.Distance(new(eye.X, eye.Z), center) < 40) return true;
        for (int x = 0; x <= 2; x++)
        for (int z = 0; z <= 2; z++)
        {
            var top = new Vector3(p.X + x * page.Key.Size * 0.5f, page.High + 14, p.Y + z * page.Key.Size * 0.5f);
            bool blocked = false;
            for (int k = 1; k < 16; k++)
            {
                Vector3 sample = Vector3.Lerp(eye, top, k / 16f);
                if (Height(sample.X, sample.Z) > sample.Y + 5) { blocked = true; break; }
            }
            if (!blocked) return true;
        }
        return false;
    }

    private void Fill(Page page)
    {
        var key = page.Key;
        var start = key.Corner;
        float step = key.Size / (float)Cells;
        // Each physical page bakes the procedural height, slope and surface blends used by the draw shaders.
        for (int z = 0; z < Side; z++)
        for (int x = 0; x < Side; x++)
        {
            float wx = start.X + step * x, wz = start.Y + step * z;
            float h = Height(wx, wz);
            page.Low = Math.Min(page.Low, h);
            page.High = Math.Max(page.High, h);
            float e = step * 0.4f;
            float dx = (Height(wx + e, wz) - Height(wx - e, wz)) / (2 * e);
            float dz = (Height(wx, wz + e) - Height(wx, wz - e)) / (2 * e);
            float grass = Fade(0.7f, 2.4f, h) * (1 - Fade(0.48f, 1.18f, MathF.Sqrt(dx * dx + dz * dz)));
            page.Texels[z * Side + x] = new(h, dx, dz, grass);
        }
        if (key.Level > 3 || page.High < -1.5f) return;
        int samples = key.Level == 0 ? 365 : key.Level == 1 ? 36 : 60;
        uint state = Hash(key.X, key.Z, _seed + key.Level);
        float Next()
        {
            state = state * 1664525u + 1013904223u;
            return (state >> 8) * (1f / 16777216);
        }
        for (int i = 0; i < samples; i++)
        {
            int x = (int)(Next() * Cells), z = (int)(Next() * Cells);
            var v = page.Texels[z * Side + x];
            float wx = start.X + (x + Next()) * step, wz = start.Y + (z + Next()) * step;
            float h = Height(wx, wz);
            if (Vector2.Distance(new(wx, wz), new(Beacon.X, Beacon.Z)) < 6) continue;
            float scale = Next(), yaw = Next() * 6.2831853f;
            if (i < 14 && h > -1.2f && (v.W < 0.5f || Next() < 0.2f))
            {
                float r = (0.34f + 1.36f * scale * scale) * (1 + key.Level);
                Add(Kind.Boulder, r, 0.17f * r, new(0.17f, 0.154f, 0.137f, Next()));
            }
            else if (i < 60 && v.W > 0.45f && h > 2.4f && h < 90 &&
                (wx < -14 || Math.Abs(wz) > 40 || wx > 13) && Noise(wx * 0.067f, wz * 0.067f) > -0.22f)
            {
                float tall = (3.5f + 6 * scale) * (1 + 0.25f * key.Level);
                Add(key.Level == 0 ? Kind.Pine : Kind.Impostor, tall, tall * 0.5f, new(0.049f, 0.118f, 0.057f, Next()));
            }
            else if (i >= 60 && key.Level == 0 && v.W > 0.37f && h > 1.2f)
            {
                Add(Kind.Grass, 0.18f + scale * 0.44f, 0.15f, new(0.235f, 0.315f, 0.052f, Next()));
            }

            void Add(Kind kind, float size, float center, Vector4 tint) =>
                page.Props.Add(new(new(wx, h + center, wz, size * 1.25f),
                    new(size, yaw, center, (int)kind), tint));
        }
    }
}
