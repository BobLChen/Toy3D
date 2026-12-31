using System.Numerics;
using Toy3D.Assets;
using Toy3D.Core.Geometry;
using Toy3D.Rendering;
using Toy3D.Shaders;

namespace ClayClash;

internal sealed class StageView(AssetManager assets) : IDisposable
{
    private readonly AssetLease<ShaderVariant> _program = assets.BuiltInShader("clay");
    private readonly TextureData _grain = Grain();

    private static TextureData Grain()
    {
        var bytes = new byte[128 * 128 * 4];
        new Random(81).NextBytes(bytes);
        return new TextureData(128, 128, 1, false, bytes);
    }

    internal CameraView Draw(SceneFrame frame, Arena arena, float aspect)
    {
        bool menu = arena.Mode == Mode.Menu;
        var a = arena.A;
        var b = arena.B;
        float t = arena.Clock;
        Vector2 center = (a.Position + b.Position) * .5f;
        float separation = Vector2.Distance(a.Position, b.Position);
        float ratio = Math.Max(1, 1.55f / aspect);
        float distance = menu ? 7.69f : Math.Clamp(9.75f + separation * .55f, 10, 14.6f);
        float angle = menu ? .149f : .398f;
        // Follow the lift during a throw and back up when one fighter moves into the foreground.
        float lift = Math.Max(0, Math.Max(a.Height, b.Height));
        float depth = Math.Abs(a.Position.Y - b.Position.Y);
        if (!menu) distance += .61f * lift + .24f * depth;
        var focus = menu ? new Vector3(0, 1.075f, 0) :
            new Vector3(center.X * .68f, 1.29f + .61f * lift + .05f * depth, center.Y * .84f);
        focus += arena.Shake * new Vector3(MathF.Sin(t * 114), MathF.Cos(t * 131), .1f);
        var eye = focus + new Vector3(0, MathF.Sin(angle), MathF.Cos(angle)) * (distance * ratio);
        var camera = new CameraView(Matrix4x4.CreateWorld(eye, Vector3.Normalize(focus - eye), Vector3.UnitY),
            aspect, .1f, 90, menu ? .59f : .536f);

        uint mode = menu ? 3u : arena.Winner == null ? 0u : arena.Winner == a ? 1u : 2u;
        var data = new InstanceData(Pose(a), new(Angles(a), Angles(b), Shape(a), Shape(b)), new(t, arena.Radius))
        {
            Previous = Pose(b),
            Surface = Threads(arena.Contacts),
            Emission = eye,
            Dissolve = Pack(mode | Footprint(a.Body) << 2 | Footprint(b.Body) << 16)
        };
        frame.BuildProcedural(camera, _program.Value, _grain, data);
        return camera;
    }

    // Use the quad's instance attributes for both skeletons. Every 30-bit
    // payload maps to a finite, normal float and crosses the shader as flat
    // data. Joints are relative to the quantized origin, at ~5.5 mm per step.
    private static float Pack(uint bits) => BitConverter.UInt32BitsToSingle(0x20000000u + bits);
    private static uint Quantize(float value, uint max = 1023) => (uint)MathF.Round(Math.Clamp(value, 0, 1) * max);
    private static float Triple(float x, float y, float z) => Pack(Quantize(x) | Quantize(y) << 10 | Quantize(z) << 20);
    private static float Angles(Fighter f) => Triple(.5f + MathF.Atan2(f.Look.X, f.Look.Y) / MathF.Tau,
        Math.Max(0, -f.Grip), f.HeadTilt * .5f + .5f);
    private static float Shape(Fighter f) => Triple(f.Stretch - .3f, f.Hurt, f.Wind);

    private static Matrix4x4 Pose(Fighter f)
    {
        Vector3 pos = new(f.Position.X, f.Height, f.Position.Y);
        Vector3 origin = Vector3.Round(Vector3.Clamp(pos / 16 + new Vector3(.5f), Vector3.Zero, Vector3.One) * 1023);
        Span<float> data = stackalloc float[16];
        data[0] = Pack((uint)origin.X | (uint)origin.Y << 10 | (uint)origin.Z << 20);
        origin = origin * (16f / 1023) - new Vector3(8);
        for (Part id = 0; id < Part.Count; id++)
        {
            Vector3 p = (f.Body[id].Position - origin + new Vector3(2.8f, 1.68f, 2.8f)) / 5.6f;
            data[(int)id + 1] = Triple(p.X, p.Y, p.Z);
        }
        return System.Runtime.InteropServices.MemoryMarshal.Read<Matrix4x4>(
            System.Runtime.InteropServices.MemoryMarshal.AsBytes(data));
    }

    // Show the four most exposed strands. All constraints continue to
    // apply even when a strand is short enough to hide inside the skin.
    private static Vector2 Threads(GelContacts contacts)
    {
        Span<uint> links = stackalloc uint[4];
        Span<float> ranks = stackalloc float[4];
        links.Clear();
        ranks.Clear();
        foreach (var link in contacts.Active)
        {
            float gap = Vector3.Distance(contacts.Point(link.A).Position, contacts.Point(link.B).Position) - link.Rest;
            float rank = gap * MathF.Sqrt(link.Strength);
            if (rank <= ranks[^1]) continue;
            int i = 3;
            while (i > 0 && rank > ranks[i - 1])
            {
                ranks[i] = ranks[i - 1];
                links[i] = links[i - 1];
                i--;
            }
            ranks[i] = rank;
            links[i] = (uint)link.A | (uint)link.B << 5 | Quantize(link.Strength, 31) << 10;
        }
        return new(Pack(links[0] | links[1] << 15), Pack(links[2] | links[3] << 15));
    }

    private static uint Footprint(GelBody body)
    {
        uint bits = 0;
        float best = 0;
        for (Part id = 0; id < Part.Count; id++)
        {
            ref var p = ref body[id];
            if (p.Peel <= 0) continue;
            Vector3 d = p.Anchor - p.Position;
            float rank = d.LengthSquared() * p.Peel;
            if (rank <= best) continue;
            best = rank;
            float angle = .5f + MathF.Atan2(d.Z, d.X) / MathF.Tau;
            float distance = new Vector2(d.X, d.Z).Length();
            bits = (uint)id | Quantize(angle, 15) << 4 | Quantize(distance / 1.8f, 7) << 8 | Quantize(p.Peel, 7) << 11;
        }
        return bits;
    }

    public void Dispose() => _program.Dispose();
}
