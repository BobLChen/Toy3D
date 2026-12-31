using System.Numerics;
using static ClayClash.Part;

namespace ClayClash;

// The order is also the layout of the pose in StageView and joints.glsl.
internal enum Part
{
    Head, Chest, Pelvis,
    LeftShoulder, LeftElbow, LeftHand, RightShoulder, RightElbow, RightHand,
    LeftHip, LeftKnee, LeftFoot, RightHip, RightKnee, RightFoot, Count
}

internal struct GelPoint
{
    internal Vector3 Position, Velocity, Target, Previous, Anchor;
    internal bool Planted;
    internal float Peel;
}

// A muscle aims for a pose. Contact forces, momentum and neighbouring
// particles decide how close it actually gets, including during a throw.
internal sealed class GelBody
{
    internal const int Size = (int)Count;
    private readonly GelPoint[] _points = new GelPoint[Size];
    internal ref GelPoint this[Part id] => ref _points[(int)id];
    internal Vector2 Drag { get; private set; }
    internal bool Landed { get; private set; }
    internal bool Supported => this[LeftFoot].Planted || this[RightFoot].Planted;
    private Vector3 _origin;
    private Quaternion _turn;
    private static readonly Vector3 Pivot = new(0, 1.12f, 0);
    private const float Dt = Arena.Step;

    private readonly record struct Joint(Part Parent, float Radius, float Spring, float Drag, float Floor);
    private static readonly Joint[] Joints =
    [
        new(Chest, .465f, 166, 13, .36f), new(Pelvis, .303f, 345, 22, .23f), new(Pelvis, .25f, 520, 29, .18f),
        new(Chest, .16f, 292, 19, .14f), new(LeftShoulder, .14f, 201, 14, .126f), new(LeftElbow, .206f, 148, 12, .15f),
        new(Chest, .16f, 292, 19, .14f), new(RightShoulder, .14f, 201, 14, .126f), new(RightElbow, .206f, 148, 12, .15f),
        new(Pelvis, .16f, 465, 26, .15f), new(LeftHip, .16f, 285, 18, .14f), new(LeftKnee, .185f, 438, 21, .108f),
        new(Pelvis, .16f, 465, 26, .15f), new(RightHip, .16f, 285, 18, .14f), new(RightKnee, .185f, 438, 21, .108f)
    ];

    internal static float Radius(Part id) => Joints[(int)id].Radius;
    internal static bool Neighbours(Part a, Part b)
    {
        Part pa = Joints[(int)a].Parent, pb = Joints[(int)b].Parent;
        return pa == b || pb == a || pa == pb || Joints[(int)pa].Parent == b || Joints[(int)pb].Parent == a;
    }

    private Vector3 World(Vector3 p) => _origin + Pivot + Vector3.Transform(p - Pivot, _turn);

    private void Aim(Fighter f, Fighter other, float time, bool cheer)
    {
        _origin = new(f.Position.X, f.Height, f.Position.Y);
        _turn = Quaternion.CreateFromYawPitchRoll(MathF.Atan2(f.Look.X, f.Look.Y), Math.Min(0, f.Grip) * 1.21f, 0);
        float x = Vector2.Dot(f.Lean, new(f.Look.Y, -f.Look.X)), z = Vector2.Dot(f.Lean, f.Look);
        float low = 1 - f.Rise, slump = Math.Clamp((.56f - f.Stretch) * 4, 0, 1);
        float swing = f.Stride;
        var pelvis = new Vector3(.23f * x + .128f * swing, .205f + .535f * f.Rise + .18f * (f.Stretch - .76f), .23f * z - .215f * low);
        var chest = new Vector3(.69f * x - .11f * swing, f.Shoulders, .69f * z + .161f * low);
        var head = new Vector3(x - .11f * f.HeadTilt - .18f * swing, f.Shoulders + .359f + .265f * f.Rise + .116f * (f.Stretch - .76f),
            z + .09f + .204f * low + .337f * slump);
        this[Pelvis].Target = World(pelvis);
        this[Chest].Target = World(chest);
        this[Head].Target = World(head);

        float distance = Vector2.Distance(f.Position, other.Position);
        float brace = f.Action == Move.Idle && other.Height < .35f ? Math.Clamp((1.98f - distance) * 1.65f, 0, 1) : 0;
        float reach = Math.Min(Math.Max(.1f, distance - .95f) / .82f, f.Punch * (1.02f + f.Power * 1.07f));
        for (int side = -1; side <= 1; side += 2)
        {
            bool active = f.Right == (side == 1);
            float punch = active ? reach : 0, pull = active ? f.Wind : 0;
            float jab = Math.Min(1, punch * 2.6f), hoist = Math.Max(0, f.Grip);
            float t = time * 4.4f + side * 1.63f + f.Index;
            float lead = side * (1 - 2 * f.Index), front = Math.Max(0, lead);
            float step = side * swing, lift = Math.Max(0, step);
            var shoulder = chest + new Vector3(.345f * side, .012f - .055f * front + .107f * step, -.082f * step);
            var hand = shoulder + new Vector3(side * (.363f + .30f * low + .046f * MathF.Sin(t) + .16f * Math.Abs(step)),
                -.387f + .243f * front + .083f * MathF.Cos(t) - .22f * low + .25f * step, .369f + .147f * front - .36f * side * f.Sway);
            hand = Vector3.Lerp(hand, chest + new Vector3(.425f * side, -.106f, .718f), brace);
            hand = Vector3.Lerp(hand, chest + new Vector3(.34f * side, .384f, .55f), f.Guard);
            hand = Vector3.Lerp(hand, chest + new Vector3(.342f * side, -.149f + 1.31f * hoist, .906f - .19f * hoist), f.Reach);
            hand = Vector3.Lerp(hand, shoulder + new Vector3(.396f * side, -.217f, -.385f), pull);
            hand = Vector3.Lerp(hand, chest + new Vector3(.205f * side, -.083f, .538f + .82f * punch), jab);
            if (cheer) hand = chest + new Vector3(.768f * side, .781f + .139f * MathF.Sin(t), .146f);
            hand.Y = Math.Max(.15f, hand.Y);
            var elbow = Vector3.Lerp(shoulder, hand, .49f) + new Vector3(side * (.132f + .155f * f.Guard - .104f * jab),
                -.235f * (1 - jab) - f.Guard * .154f, -.217f * (1 - jab));
            elbow.Y = Math.Max(.126f, elbow.Y);
            this[side < 0 ? LeftShoulder : RightShoulder].Target = World(shoulder);
            this[side < 0 ? LeftElbow : RightElbow].Target = World(elbow);
            this[side < 0 ? LeftHand : RightHand].Target = World(hand);

            var hip = pelvis + new Vector3(.167f * side, -.022f, 0);
            var foot = new Vector3(side * (.381f + .209f * low), .108f + .307f * lift,
                .127f * lead + .027f - .532f * low + .26f * Math.Max(0, -f.Grip) * lead);
            var knee = Vector3.Lerp(hip, foot, .48f) + new Vector3(side * (.076f + .19f * low), .003f, .11f + .12f * low + .187f * lift);
            knee.Y = Math.Max(.14f, knee.Y);
            Vector3 forward = new Vector3(f.Velocity.X, 0, f.Velocity.Y) * (.129f * lift);
            this[side < 0 ? LeftHip : RightHip].Target = World(hip);
            this[side < 0 ? LeftKnee : RightKnee].Target = World(knee) + forward * .46f;
            this[side < 0 ? LeftFoot : RightFoot].Target = World(foot) + forward;
        }
    }

    internal void Reset(Fighter f, Fighter other, float time)
    {
        Aim(f, other, time, false);
        Drag = default;
        Landed = false;
        foreach (ref var p in _points.AsSpan())
            p = new() { Position = p.Target, Previous = p.Target, Target = p.Target };
    }

    internal void Predict(Fighter f, Fighter other, float time, bool cheer)
    {
        Aim(f, other, time, cheer);
        var drift = new Vector3(f.Velocity.X, f.Lift, f.Velocity.Y) * .64f;
        Drag = default;
        for (Part id = 0; id < Count; id++)
        {
            ref var p = ref this[id];
            var j = Joints[(int)id];
            bool foot = id is LeftFoot or RightFoot;
            bool quick = id is LeftHand or RightHand &&
                f.Action is Move.Strike or Move.Reach or Move.Throw or Move.WindUp;
            float k = quick ? 1070 : j.Spring, drag = quick ? 47 : j.Drag;
            p.Previous = p.Position;
            p.Velocity += ((p.Target - p.Position) * k + (drift - p.Velocity) * drag) * Dt;
            // Drive the descending leg into the mat to catch the body's
            // weight. Only a planted sole can take over for the other foot.
            if (foot && !p.Planted && !f.Fallen && p.Target.Y <= j.Floor + .03f) p.Velocity.Y -= 28 * Dt;
            p.Position += p.Velocity * Dt;
            if (!p.Planted) continue;

            // A sole stays at its world-space footprint through the weight
            // transfer. Other patches can stick to the mat after a hard fall.
            float strain = Vector3.Distance(p.Anchor, p.Target);
            bool support = foot && this[id == LeftFoot ? RightFoot : LeftFoot].Planted;
            float limit = !foot ? .48f : support ? 1.05f : 1.23f;
            float lift = .25f;
            if (foot) lift = f.Height > 0 ? (id == LeftFoot ? .49f : .79f) : (support ? .14f : .32f);
            if (f.Fallen || strain > limit || p.Target.Y > j.Floor + lift)
            {
                p.Planted = false;
                p.Peel = 1;
                p.Position.Y += .023f;
            }
            else
            {
                var d = p.Anchor - p.Target;
                Drag += new Vector2(d.X, d.Z) * (foot ? .5f : .17f);
            }
        }
    }

    // Keep the joint chain continuous under load. The soft range follows
    // the animated rest length so crouching and a full jab are both allowed.
    internal void Shape(bool fallen)
    {
        for (Part id = 0; id < Count; id++)
        {
            if (id == Pelvis) continue;
            var j = Joints[(int)id];
            ref var p = ref this[id];
            ref var parent = ref this[j.Parent];
            Vector3 d = p.Position - parent.Position;
            float len = d.Length();
            if (len < .0001f) continue;
            float rest = Vector3.Distance(p.Target, parent.Target);
            float excess = len - rest;
            float limit = id is LeftHip or RightHip ? .11f : id is LeftShoulder or RightShoulder ? .25f : .76f;
            bool limb = id is LeftElbow or RightElbow or LeftHand or RightHand or LeftKnee or RightKnee or LeftFoot or RightFoot;
            float correction = Math.Clamp((limb ? .018f : .037f) * excess, len - rest - limit, len - rest * .54f);
            Vector3 shift = d * (correction / len);
            p.Position -= shift * .64f;
            parent.Position += shift * .36f;
        }
        if (fallen) return;
        for (Part id = 0; id < Count; id++)
        {
            ref var p = ref this[id];
            if (p.Planted) p.Position = p.Anchor;
            else p.Position.Y = Math.Max(p.Position.Y, Joints[(int)id].Floor);
        }
    }

    internal void Finish(Fighter f, float radius)
    {
        Landed = false;
        for (Part id = 0; id < Count; id++)
        {
            ref var p = ref this[id];
            float floor = Joints[(int)id].Floor;
            bool foot = id is LeftFoot or RightFoot;
            if (!p.Planted && !f.Fallen && p.Position.Y <= floor + (foot ? .032f : .012f) && p.Target.Y <= floor + .04f &&
                p.Peel <= .28f && new Vector2(p.Position.X, p.Position.Z).LengthSquared() < radius * radius)
            {
                p.Planted = true;
                p.Peel = 0;
                p.Position = p.Anchor = p.Position with { Y = floor };
                if (foot && f.Action == Move.Idle && f.Velocity.LengthSquared() > 3)
                {
                    Landed = true;
                    var side = new Vector2(f.Look.Y, -f.Look.X) * (id == LeftFoot ? -1 : 1);
                    f.Impulse(side * 1.63f + f.Velocity * .32f, 1.43f);
                }
            }
            if (p.Peel > 0) p.Peel = Math.Max(0, p.Peel - Dt * 6);
            p.Velocity = (p.Position - p.Previous) / Dt;
            if (p.Velocity.LengthSquared() > 625) p.Velocity = Vector3.Normalize(p.Velocity) * 25;
        }
    }
}
