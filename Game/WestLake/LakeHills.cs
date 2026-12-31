using System.Numerics;
using Toy3D.Assets;
using Toy3D.Rendering;

namespace WestLake;

// A scenic backdrop beyond the playable map. These ridges are not surveyed terrain
// and never participate in block editing, collision, navigation or the save file.
internal static class LakeHills
{
    private const int Segments = 768, Bands = 8, Layers = 3;
    public const int Triangles = 2 * Segments * Bands * Layers;

    public static ProceduralSurface[] Build()
    {
        var surfaces = new ProceduralSurface[Layers];
        for (int layer = 0; layer < Layers; ++layer)
        {
            var vertices = new Vertex[Segments * (Bands + 1)];
            var indices = new uint[6 * Segments * Bands];
            int cursor = 0;
            for (int i = 0; i < Segments; ++i)
            {
                float a = MathF.Tau * i / Segments;
                var direction = new Vector3(MathF.Cos(a), 0, MathF.Sin(a));
                // Leave a saddle between the ranges where the sun sets over the causeway.
                float saddle = Math.Clamp((1 - MathF.Cos(a + 2.27f)) * 6, 0, 1);
                float phase = layer * 17;
                float ridge = .8f + .19f * MathF.Sin(7 * a + phase) + .11f * MathF.Sin(21 * a - phase) +
                    .049f * MathF.Cos(53 * a - phase) + .023f * MathF.Cos(127 * a + phase) + .014f * MathF.Sin(241 * a);
                float crest = (36 + layer * 43) * ridge * (.34f + .66f * saddle);
                // Use the broad slope for shading. Fine silhouette detail represents distant tree crowns.
                var normal = Vector3.Normalize(Vector3.UnitY - direction * (crest / 92));
                for (int j = 0; j <= Bands; ++j)
                {
                    float t = (float)j / Bands;
                    float r = 510 + 112 * layer + 92 * t + 6 * MathF.Sin(17 * a + phase + 2 * t);
                    float h = crest * t * (1.55f - .55f * t) + 6 * MathF.Sin(36 * a + phase - t) * t * (1 - t);
                    var point = new Vector3(Lake.Width / 2f, Lake.Sea - 2 + h, Lake.Depth / 2f) + direction * r;
                    int index = j * Segments + i;
                    vertices[index] = new(point, normal, new(i, j));
                    if (j == Bands) break;
                    uint first = (uint)index, next = (uint)(j * Segments + (i + 1) % Segments);
                    indices[cursor++] = first; indices[cursor++] = next; indices[cursor++] = first + Segments;
                    indices[cursor++] = first + Segments; indices[cursor++] = next; indices[cursor++] = next + Segments;
                }
            }
            var mesh = new MeshData(vertices, indices, [new MeshPart(0, indices.Length, Vector4.One)]);
            var hill = LakeMaterials.Make(mesh, 0, Tile.Pine);
            var tint = Vector4.Lerp(new(.018f, .078f, .069f, 1), new(.105f, .175f, .214f, 1), layer * .5f);
            surfaces[layer] = hill with { Instance = hill.Instance with { Tint = tint } };
        }
        return surfaces;
    }
}
