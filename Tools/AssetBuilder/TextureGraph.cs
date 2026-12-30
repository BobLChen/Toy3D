using System.Globalization;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Toy3D.Assets.Build;

public enum MapOperation { Color, Image, Stripes, Checker, Gradient, Rings, Noise, Invert, Multiply, Add, Blend }

public sealed record MapNode(int Id, MapOperation Operation, float X, float Y, int A = 0, int B = 0, int Mask = 0,
    string Color = "#B6A8FF", float Scale = 6, float Angle = 0, float Amount = 0.5f, int Seed = 0, string Image = "")
{
    [JsonIgnore] public int Ports => Operation switch
    {
        MapOperation.Invert => 1, MapOperation.Multiply or MapOperation.Add => 2, MapOperation.Blend => 3, _ => 0,
    };

    public int Input(int port) => port switch { 0 => A, 1 => B, 2 => Mask, _ => throw new ArgumentOutOfRangeException(nameof(port)) };
    public MapNode Connect(int port, int source) => port switch
    {
        0 when Ports > 0 => this with { A = source },
        1 when Ports > 1 => this with { B = source },
        2 when Ports > 2 => this with { Mask = source },
        _ => throw new ArgumentOutOfRangeException(nameof(port)),
    };
}

/// <summary>Build-time material map. Only a regular texture and its mip chain are needed at runtime.</summary>
public sealed record TextureGraph(int Version, int Size, int Output, MapNode[] Nodes)
{
    public const int Limit = 64;
    public static bool IsSource(string path) => path.EndsWith(".texgraph", StringComparison.OrdinalIgnoreCase);
    public static TextureGraph Stripes() => new(1, 512, 6,
    [
        new(1, MapOperation.Color, 28, 33, Color: "#20354D"),
        new(2, MapOperation.Color, 28, 164, Color: "#FFB751"),
        new(3, MapOperation.Stripes, 28, 295, Scale: 8.485281f, Angle: -45, Amount: 0.32f),
        new(4, MapOperation.Blend, 248, 104, 1, 2, 3),
        new(5, MapOperation.Noise, 248, 305, Scale: 104, Amount: 0.68f, Seed: 42),
        new(6, MapOperation.Multiply, 468, 177, 4, 5),
    ]);

    public static TextureGraph Load(string file) => Read(ProjectPaths.ReadBytes(file, 128 * 1024));

    public static TextureGraph Read(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length > 128 * 1024) throw new InvalidDataException("Texture graph exceeds 128 KB.");
        try
        {
            var graph = JsonSerializer.Deserialize<TextureGraph>(bytes, ProjectPaths.Json) ??
                throw new InvalidDataException("Missing texture graph.");
            graph.Validate();
            return graph;
        }
        catch (JsonException error) { throw new InvalidDataException("Invalid texture graph JSON.", error); }
    }

    public void Validate() => _ = Order();

    private List<MapNode> Order()
    {
        if (Version != 1 || Size is < 32 or > 1024 || !BitOperations.IsPow2(Size) ||
            Nodes is not { Length: > 0 and <= Limit }) throw new InvalidDataException("Invalid graph version, size or node count.");
        var index = new MapNode?[Limit + 1];
        foreach (var n in Nodes)
        {
            if (n == null || n.Id is < 1 or > Limit || index[n.Id] != null || !Enum.IsDefined(n.Operation) ||
                !(n.Scale is >= 0.01f and <= 512 && n.Angle is >= -360 and <= 360 && n.Amount is >= 0 and <= 1 &&
                  n.X is >= -8192 and <= 8192 && n.Y is >= -8192 and <= 8192) || n.Image == null || n.Image.Length > 256 ||
                n.Color is not { Length: 7 } || n.Color[0] != '#' ||
                !uint.TryParse(n.Color.AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out _))
                throw new InvalidDataException("Check node IDs, positions, #RRGGBB colors and numeric ranges.");
            if (n.Operation == MapOperation.Image && n.Image.Length > 0 &&
                Path.GetExtension(ProjectPaths.Normalize(n.Image)).ToLowerInvariant() is not
                    (".png" or ".jpg" or ".jpeg" or ".tga" or ".bmp" or ".webp"))
                throw new InvalidDataException("Choose a bitmap beside the graph or in a subfolder.");
            for (int slot = n.Ports; slot < 3; ++slot)
                if (n.Input(slot) != 0) throw new InvalidDataException("Unexpected input on node.");
            index[n.Id] = n;
        }
        var state = new byte[Limit + 1];
        var order = new List<MapNode>(Nodes.Length);
        Visit(Output, true);
        foreach (var node in Nodes) Visit(node.Id, false); // Check disconnected branches without evaluating them.
        return order;

        void Visit(int id, bool live)
        {
            if (id is < 1 or > Limit || index[id] is not { } node) throw new InvalidDataException("Unknown node reference.");
            if (state[id] == 1) throw new InvalidDataException("This link would create a cycle.");
            if (state[id] == 2) return;
            state[id] = 1;
            for (int port = 0; port < node.Ports; ++port)
                if (node.Input(port) != 0) Visit(node.Input(port), live);
            state[id] = 2;
            if (live) order.Add(node);
        }
    }

    private static string Resolve(string file, string name) =>
        ProjectPaths.Resolve(Path.GetDirectoryName(Path.GetFullPath(file))!, name);

    public IEnumerable<string> Inputs(string file) => Order().Where(n => n.Operation == MapOperation.Image && n.Image != "")
        .Select(n => Resolve(file, n.Image)).Distinct(StringComparer.OrdinalIgnoreCase);

    private readonly record struct Op(MapNode Node, float Cos, float Sin, Vector4 Color, TextureData? Image);

    public byte[] Render(string file, int size, bool srgb = true, CancellationToken token = default)
    {
        if (size is < 1 or > 1024) throw new ArgumentOutOfRangeException(nameof(size));
        var lookup = new float[256];
        for (int i = 0; i < lookup.Length; i++)
        {
            float x = i / 255f;
            lookup[i] = !srgb ? x : x <= 0.04045f ? x / 12.92f : MathF.Pow((x + 0.055f) / 1.055f, 2.4f);
        }
        var images = new Dictionary<string, TextureData>(StringComparer.OrdinalIgnoreCase);
        long resident = 0;
        var program = Order().Select(n =>
        {
            token.ThrowIfCancellationRequested();
            TextureData? image = null;
            if (n.Operation == MapOperation.Image && n.Image != "")
            {
                string path = Resolve(file, n.Image);
                if (!images.TryGetValue(path, out image))
                {
                    image = TextureImporter.Load(path, new(Guid.Empty, false, false, TextureUsage.Color, TextureFormat.Rgba8));
                    resident += image.Pixels.Length;
                    if (resident > 128 * 1024 * 1024) throw new InvalidDataException("Decoded input images exceed 128 MB.");
                    images.Add(path, image);
                }
            }
            var (sin, cos) = MathF.SinCos(float.DegreesToRadians(n.Angle));
            uint rgb = uint.Parse(n.Color.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            return new Op(n, cos * n.Scale, sin * n.Scale,
                new(lookup[rgb >> 16], lookup[(rgb >> 8) & 255], lookup[rgb & 255], 1), image);
        }).ToArray();
        var pixels = new byte[size * size * 4];
        // Each worker keeps a single value per socket. Intermediate 2D images are never allocated.
        Parallel.For(0, size, new ParallelOptions { CancellationToken = token, MaxDegreeOfParallelism = 8 }, y =>
        {
            Span<Vector4> values = stackalloc Vector4[Limit + 1];
            values[0] = new(0, 0, 0, 1);
            float v = (y + 0.5f) / size;
            for (int x = 0; x < size; ++x)
            {
                float u = (x + 0.5f) / size;
                foreach (ref readonly var op in program.AsSpan())
                {
                    var n = op.Node;
                    float s = u * op.Cos - v * op.Sin, t = u * op.Sin + v * op.Cos;
                    var a = values[n.A];
                    var b = n.B == 0 ? Vector4.One : values[n.B];
                    values[n.Id] = n.Operation switch
                    {
                        MapOperation.Color => op.Color,
                        MapOperation.Image => Sample(op.Image, s, t),
                        MapOperation.Stripes => Gray(Fract(s) < n.Amount ? 1 : 0),
                        MapOperation.Checker => Gray(((int)MathF.Floor(s) ^ (int)MathF.Floor(t)) & 1),
                        MapOperation.Gradient => Gray(Fract(s)),
                        MapOperation.Rings => Gray(Fract(n.Scale * Vector2.Distance(new(u, v), new(0.5f))) < n.Amount ? 1 : 0),
                        MapOperation.Noise => Gray(float.Lerp(1, Noise(u, v, (int)MathF.Round(n.Scale), n.Seed), n.Amount)),
                        MapOperation.Invert => new(1 - a.X, 1 - a.Y, 1 - a.Z, a.W),
                        MapOperation.Multiply => a * b,
                        MapOperation.Add => Vector4.Min(a + b, Vector4.One),
                        MapOperation.Blend => Vector4.Lerp(a, b, n.Mask == 0 ? n.Amount : values[n.Mask].X),
                        _ => throw new InvalidOperationException(),
                    };
                }
                var pixel = values[Output];
                int p = (y * size + x) * 4;
                pixels[p] = Pack(pixel.X);
                pixels[p + 1] = Pack(pixel.Y);
                pixels[p + 2] = Pack(pixel.Z);
                pixels[p + 3] = Byte(pixel.W);
            }
        });
        return pixels;

        Vector4 Sample(TextureData? image, float u, float v)
        {
            if (image == null) return Vector4.One;
            int x = Math.Min(image.Width - 1, (int)(Fract(u) * image.Width));
            int y = Math.Min(image.Height - 1, (int)(Fract(v) * image.Height));
            int p = (y * image.Width + x) * 4;
            var data = image.Pixels;
            return new(lookup[data[p]], lookup[data[p + 1]], lookup[data[p + 2]], data[p + 3] / 255f);
        }
        static float Fract(float f) => f - MathF.Floor(f);
        static Vector4 Gray(float x) => new(x, x, x, 1);
        static byte Byte(float x) => (byte)Math.Clamp((int)MathF.Round(x * 255), 0, 255);
        byte Pack(float x) => Byte(!srgb ? x : x <= 0.0031308f ? 12.92f * x : 1.055f * MathF.Pow(x, 1 / 2.4f) - 0.055f);
    }

    private static float Noise(float u, float v, int frequency, int seed)
    {
        int period = Math.Max(1, frequency);
        float sx = u * period, sy = v * period;
        int x = (int)sx, y = (int)sy;
        float dx = sx - x, dy = sy - y;
        dx *= dx * (3 - 2 * dx);
        dy *= dy * (3 - 2 * dy);
        return float.Lerp(float.Lerp(Hash(x, y), Hash(x + 1, y), dx),
            float.Lerp(Hash(x, y + 1), Hash(x + 1, y + 1), dx), dy);

        float Hash(int a, int b)
        {
            uint n = unchecked((uint)(a % period) * 0x1f1f1f1fu ^ (uint)(b % period) * 0x9e3779b9u ^ (uint)seed);
            n ^= n >> 16;
            n = unchecked(n * 0x7feb352du);
            n ^= n >> 15;
            return (n & 0xFFFFFF) / 16777215f;
        }
    }
}
