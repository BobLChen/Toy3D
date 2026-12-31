using System.Buffers;
using System.Numerics;
using Toy3D.Assets;
using Toy3D.Rendering;

namespace WestLake;

internal sealed class LakeMesh
{
    public const int Side = 96, Across = (Lake.Width + Side - 1) / Side;
    public const int Count = Across * ((Lake.Depth + Side - 1) / Side);
    private const int Layer = Side * Side, Size = Layer * Lake.Height;
    private const int Top = (int)Tile.Cloud + 1;
    private readonly record struct Face(Vector3 Position, Vector3 U, Vector3 V, int Axis, bool Positive);
    public readonly List<Cell> Lamps = [];
    public readonly record struct Part(ProceduralSurface Dry, ProceduralSurface Snow, ProceduralSurface Wet);
    public readonly Part[] Parts;
    public readonly int Triangles;

    public static int Chunk(int x, int z) => x / Side + z / Side * Across;
    public static float Height(Tile tile) => tile switch
    {
        Tile.Lotus => .055f,
        Tile.Reed or Tile.Flower => .52f,
        _ => 1,
    };

    public LakeMesh(Lake lake, int chunk)
    {
        int x0 = (chunk % Across) * Side, z0 = (chunk / Across) * Side;
        int width = Math.Min(Side, Lake.Width - x0), depth = Math.Min(Side, Lake.Depth - z0);
        var masks = ArrayPool<byte>.Shared.Rent(6 * Size);
        var active = new List<int>();
        var groups = new List<Face>?[Top * 2];
        try
        {
            masks.AsSpan(0, 6 * Size).Clear();
            // Test neighbours against the world, including the neighbouring chunk. Water has its own pass.
            for (int y = 0; y < Lake.Height; ++y)
            for (int z = 0; z < depth; ++z)
            {
                int row = Lake.Index(x0, y, z0 + z);
                for (int x = 0; x < width; ++x)
                {
                    var tile = (Tile)lake.Blocks[row + x];
                    if (tile <= Tile.Water) continue;
                    int ax = x0 + x, az = z0 + z;
                    if (tile == Tile.Lantern) Lamps.Add(new(ax, y, az));
                    int index = x + z * Side + y * Layer;
                    if (ax > 0) Queue(0, lake.Get(ax - 1, y, az));
                    if (ax + 1 < Lake.Width) Queue(1, lake.Get(ax + 1, y, az));
                    if (y > 0) Queue(2, lake.Get(ax, y - 1, az));
                    Queue(3, lake.Get(ax, y + 1, az));
                    if (az > 0) Queue(4, lake.Get(ax, y, az - 1));
                    if (az + 1 < Lake.Depth) Queue(5, lake.Get(ax, y, az + 1));

                    void Queue(int face, Tile neighbour)
                    {
                        if (Lake.Solid(neighbour) || tile == neighbour && face is not (2 or 3)) return;
                        int address = index + face * Size;
                        masks[address] = (byte)tile;
                        active.Add(address);
                    }
                }
            }

            // Visit exposed faces in row-major order. Merge rectangles only within a material and normal.
            foreach (int address in active)
            {
                Tile tile = (Tile)masks[address];
                if (tile == Tile.Air) continue;
                int face = address / Size, index = address % Size, axis = face / 2;
                bool positive = (face & 1) != 0;
                int x = index % Side, z = index / Side % Side, y = index / Layer;
                int du = axis == 0 ? Side : 1, dv = axis == 1 ? Side : Layer;
                int maxU = axis == 0 ? depth - z : width - x;
                int maxV = axis == 1 ? depth - z : Lake.Solid(tile) ? Lake.Height - y : 1;
                int w = 1, h = 1;
                while (w < maxU && masks[address + w * du] == (byte)tile) ++w;
                while (h < maxV)
                {
                    int offset = address + h * dv, i = 0;
                    while (i < w && masks[offset + i * du] == (byte)tile) ++i;
                    if (i < w) break;
                    ++h;
                }
                for (int j = 0; j < h; ++j)
                for (int i = 0; i < w; ++i)
                    masks[address + j * dv + i * du] = 0;
                var origin = new Vector3(x0 + x, y, z0 + z);
                if (positive) origin += axis == 0 ? Vector3.UnitX : axis == 1 ? Vector3.UnitY * Height(tile) : Vector3.UnitZ;
                var u = axis == 0 ? Vector3.UnitZ : Vector3.UnitX;
                var v = axis == 1 ? Vector3.UnitZ : Vector3.UnitY * Height(tile);
                bool dust = face == 3 && tile is not (Tile.Lantern or Tile.Gold or Tile.Lotus or Tile.Window);
                if (tile == Tile.Grass && axis != 1) tile = Tile.Earth;
                (groups[(int)tile + (dust ? Top : 0)] ??= []).Add(new(origin, w * u, h * v, axis, positive));
            }
        }
        finally { ArrayPool<byte>.Shared.Return(masks); }

        int faces = groups.Sum(g => g?.Count ?? 0);
        Triangles = 2 * faces;
        if (faces == 0) { Parts = []; return; }
        var vertices = new Vertex[4 * faces];
        var indices = new uint[6 * faces];
        var keys = new List<int>();
        var parts = new List<MeshPart>();
        int vertex = 0, cursor = 0;
        for (int key = 0; key < groups.Length; ++key)
        {
            if (groups[key] is not { } group) continue;
            int begin = cursor;
            foreach (var f in group)
            {
                var n = f.Axis == 0 ? Vector3.UnitX : f.Axis == 1 ? Vector3.UnitY : Vector3.UnitZ;
                if (!f.Positive) n = -n;
                float widthU = f.U.Length(), heightV = f.V.Length();
                uint start = (uint)vertex;
                vertices[vertex++] = new(f.Position, n, default);
                vertices[vertex++] = new(f.Position + f.U, n, new(widthU, 0));
                vertices[vertex++] = new(f.Position + f.V, n, new(0, heightV));
                vertices[vertex++] = new(f.Position + f.U + f.V, n, new(widthU, heightV));
                bool reverse = Vector3.Dot(Vector3.Cross(f.U, f.V), n) < 0;
                uint a = start + (reverse ? 2u : 1u), b = start + (reverse ? 1u : 2u);
                indices[cursor++] = start; indices[cursor++] = a; indices[cursor++] = b;
                indices[cursor++] = b; indices[cursor++] = a; indices[cursor++] = start + 3;
            }
            keys.Add(key);
            parts.Add(new(begin, cursor - begin, Vector4.One));
        }
        var mesh = new MeshData(vertices, indices, parts.ToArray());
        Parts = new Part[parts.Count];
        for (int i = 0; i < Parts.Length; ++i)
        {
            var dry = LakeMaterials.Make(mesh, i, (Tile)(keys[i] % Top));
            var wet = dry;
            if (keys[i] >= Top)
            {
                // A film of rain darkens porous upward faces and reduces their roughness.
                var surface = dry.Instance.Surface;
                var tint = dry.Instance.Tint;
                wet = dry with { Instance = dry.Instance with
                {
                    Surface = new(Math.Min(.34f, surface.X * .54f), surface.Y),
                    Tint = new(tint.X * .68f, tint.Y * .72f, tint.Z * .76f, tint.W),
                } };
            }
            Parts[i] = new(dry, keys[i] >= Top ? LakeMaterials.Make(mesh, i, Tile.Snow) : dry, wet);
        }
    }
}
