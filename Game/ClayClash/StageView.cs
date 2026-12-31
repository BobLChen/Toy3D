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
        float distance = menu ? 7.55f : Math.Clamp(9.91f + separation * .57f, 10, 14.7f);
        float angle = menu ? .196f : .463f;
        // Follow the lift during a throw and back up when one fighter moves into the foreground.
        float lift = Math.Max(0, Math.Max(a.Height, b.Height));
        float depth = Math.Abs(a.Position.Y - b.Position.Y);
        if (!menu) distance += .61f * lift + .24f * depth;
        var focus = menu ? new Vector3(0, 1.1f, 0) :
            new Vector3(center.X * .68f, 1.27f + .59f * lift + .05f * depth, center.Y * .84f);
        focus += arena.Shake * new Vector3(MathF.Sin(t * 114), MathF.Cos(t * 131), .1f);
        var eye = focus + new Vector3(0, MathF.Sin(angle), MathF.Cos(angle)) * (distance * ratio);
        var camera = new CameraView(Matrix4x4.CreateWorld(eye, Vector3.Normalize(focus - eye), Vector3.UnitY),
            aspect, .1f, 90, menu ? .59f : .536f);

        // Two four-row poses use the standard instance transform and previous transform
        // attributes. No per-frame textures, shader recompiles or dynamic mesh uploads.
        var data = new InstanceData(Pose(a), new(a.Wind, b.Wind, a.Grip, b.Grip), new(t, arena.Radius))
        {
            Previous = Pose(b),
            Surface = new(menu ? 1 : 0, arena.Shake),
            Emission = eye,
            Dissolve = arena.Winner == null ? 0 : arena.Winner == a ? 1 : 2
        };
        frame.BuildProcedural(camera, _program.Value, _grain, data);
        return camera;

        Matrix4x4 Pose(Fighter f)
        {
            float spin = MathF.Atan2(f.Look.X, f.Look.Y);
            float punch = f.Punch * (1.02f + f.Power * 1.07f);
            float hop = f.Walk * .074f * MathF.Abs(MathF.Sin(f.Stride));
            float gait = f.Walk * MathF.Sin(f.Stride);
            float ready = menu ? .24f + .17f * MathF.Cos(t * 4 + f.Index * 2.1f) : f.Guard;
            return new(
                f.Position.X, f.Height + hop, f.Position.Y, spin,
                f.Lean.X, f.Lean.Y, f.Stretch, f.Ear,
                f.Right ? 0 : punch, f.Right ? punch : 0, ready, f.Reach,
                gait, f.Dodge, f.Right ? 1 : -1, f.Hurt);
        }
    }

    public void Dispose() => _program.Dispose();
}
