using System.Diagnostics;
using System.Numerics;
using Toy3D.Core;
using Toy3D.Core.Geometry;
using Toy3D.Scenes;
using static Tests;

internal static class BodyIKCases
{
    public static void Run()
    {
        Reach();
        Limits();
        Balance();
        Mirrors();
        Layering();
        Capacity();
        Groups();
        Branches();
    }

    private static GameObject Bone(SceneWorld scene, GameObject? root, Vector3 offset)
    {
        var node = scene.Create("Bone", root);
        node.Transform.Position = offset;
        return node;
    }

    private static IKGoal Aim(SceneWorld scene, GameObject node)
    {
        var point = scene.Add<IKGoal>(node);
        var marker = point.Target = scene.Create("Aim");
        marker.Transform.Local = point.MarkerPose();
        return point;
    }

    private static EngineHost Start(SceneWorld scene)
    {
        var host = new EngineHost();
        host.Add(new SceneSimulation(scene));
        host.Start();
        return host;
    }

    private static void Reach()
    {
        using var scene = new SceneWorld();
        var baseNode = Bone(scene, null, new(4, 2, -1));
        baseNode.Transform.Scale = new(1.2f);
        baseNode.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.6f);
        var pelvis = Bone(scene, baseNode, new(0, 1, 0));
        var spine = Bone(scene, pelvis, new(0, 0.35f, 0));
        var chest = Bone(scene, spine, new(0, 0.35f, 0));
        var head = Bone(scene, chest, new(0, 0.35f, 0));
        var rig = scene.Add<FullBodyIK>(pelvis);
        rig.Iterations = 32;
        rig.Damping = 0.02f;
        rig.Tolerance = 0.0005f;
        var goals = new List<IKGoal> { Aim(scene, head) };
        goals[0].RotationWeight = 1;
        foreach (int side in new[] { -1, 1 })
        {
            var hip = Bone(scene, pelvis, new(0.14f * side, 0, 0));
            var knee = Bone(scene, hip, new(0, -0.52f, 0));
            var foot = Bone(scene, knee, new(0, -0.45f, 0));
            var thigh = scene.Add<IKJoint>(knee);
            thigh.PreferredBend = new(-14, 0, 0);
            thigh.MaxAngle = 120;
            goals.Add(Aim(scene, foot));
            var shoulder = Bone(scene, chest, new(0.2f * side, 0, 0));
            var elbow = Bone(scene, shoulder, new(0.4f * side, 0, 0));
            var hand = Bone(scene, elbow, new(0.36f * side, 0, 0));
            scene.Add<IKJoint>(elbow).PreferredBend = new(0, 0, side * 15);
            var reach = Aim(scene, hand);
            reach.RotationWeight = 1;
            goals.Add(reach);
        }
        var rest = goals.Select(g => g.Target!.Transform.Local).ToArray();
        var input = scene.Nodes.Where(b => SceneWorld.IsDescendant(b, pelvis)).Select(b => (b, b.Transform.Local)).ToArray();
        using var copy = SceneWorld.Deserialize(scene.Serialize());
        Check(copy.Find<FullBodyIK>(rig.Id)!.Iterations == 32);
        foreach (var goal in goals) Check(copy.Find<IKGoal>(goal.Id)!.Target!.Id == goal.Target!.Id);
        using var host = Start(scene);
        host.Tick(0);
        Check(rig.ActiveGoals == 5 && rig.JointCount == 16 && rig.IterationsUsed == 0);
        float peak = 0, turn = 0;
        for (int frame = 0; frame < 128; frame++)
        {
            float phase = frame * 0.13f;
            for (int i = 1; i < goals.Count; ++i)
            {
                bool arm = i % 2 == 0;
                float side = i <= 2 ? -1 : 1;
                var offset = arm
                    ? new Vector3(-side * (0.23f + 0.08f * MathF.Sin(phase)), 0.15f * MathF.Cos(phase), 0.2f)
                    : new Vector3(0.04f, 0.18f, side * 0.12f * MathF.Sin(phase));
                var target = goals[i].Target!.Transform;
                target.Position = rest[i].Position + Vector3.Transform(offset, baseNode.Transform.Rotation);
                if (arm) target.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitX, phase * 0.1f) * rest[i].Rotation;
            }
            host.Tick(0);
            Check(rig.RootShift == Vector3.Zero && rig.IterationsUsed <= rig.Iterations);
            foreach (var (node, local) in input)
            {
                Check(node.Transform.Position == local.Position && node.Transform.Scale == local.Scale);
                Check(Math.Abs(node.Transform.Rotation.LengthSquared() - 1) < 1e-5f);
            }
            foreach (var goal in goals)
            {
                float distance = Vector3.Distance(goal.Node.World.Translation, goal.Target!.Transform.Position);
                Check(distance < 0.002f, $"Frame {frame}, error {distance} on goal {goals.IndexOf(goal)}, solved {rig.PositionError}");
                peak = Math.Max(peak, distance);
                if (goal.RotationWeight > 0)
                {
                    var q = Transform3.FromMatrix(goal.Node.World).Rotation;
                    float radians = 2 * MathF.Acos(Math.Min(1, Math.Abs(Quaternion.Dot(q, goal.Target.Transform.Rotation))));
                    Check(radians < 0.002f);
                    turn = Math.Max(turn, radians);
                }
            }
        }
        var stable = goals[1].Node.World;
        long before = GC.GetAllocatedBytesForCurrentThread(), start = Stopwatch.GetTimestamp();
        for (int i = 0; i < 128; i++) host.Tick(0);
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Console.WriteLine($"[Body IK] {rig.JointCount} joints, {rig.ActiveGoals} targets, {peak * 1000:F3} mm, " +
            $"{float.RadiansToDegrees(turn):F3} degrees peak, {Stopwatch.GetElapsedTime(start).TotalMicroseconds / 128:F1} us/tick, {bytes} B over 128 ticks");
        Check(bytes == 0 && stable == goals[1].Node.World);
        goals[1].Target!.Active = false;
        host.Tick(0);
        Check(rig.ActiveGoals == 4);
        scene.Delete(goals[2].Target!);
        host.Tick(0);
        Check(rig.ActiveGoals == 3 && goals[2].Target == null);
        rig.Enabled = false;
        host.Tick(0);
        Check(rig.ActiveGoals == 0 && input.All(pair => pair.b.Transform.Local == pair.Local));
        rig.Enabled = true;
        host.Tick(0);
        host.Dispose();
        Check(input.All(pair => pair.b.Transform.Local == pair.Local));
    }

    private static void Limits()
    {
        using var scene = new SceneWorld();
        var root = scene.Create("Root");
        var joint = scene.Add<IKJoint>(root);
        var rig = scene.Add<FullBodyIK>(root);
        var end = Bone(scene, root, Vector3.UnitX);
        var goal = Aim(scene, end);
        goal.Target!.Transform.Position = Vector3.UnitY;
        joint.MaxAngle = 30;
        using var host = Start(scene);
        host.Tick(0);
        Check(Math.Abs(end.World.Translation.Y - 0.5f) < 0.001f && rig.PositionError > 0.9f);
        joint.Mobility = 0;
        host.Tick(0);
        Check(end.World.Translation == Vector3.UnitX);
        joint.Mobility = 1;
        joint.MaxAngle = 180;
        host.Tick(0);
        Check(Vector3.Distance(end.World.Translation, Vector3.UnitY) < 0.001f);
        var edited = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.6f);
        root.Transform.Rotation = edited;
        rig.Weight = 0;
        host.Tick(0);
        Check(root.Transform.Rotation == edited);
        goal.Target = end;
        Reject<InvalidDataException>(scene.Validate);
        goal.Target = null;
        joint.PreferredBend = new(float.PositiveInfinity);
        Reject<InvalidDataException>(scene.Validate);
        joint.PreferredBend = Vector3.Zero;
        rig.Iterations = 49;
        Reject<InvalidDataException>(scene.Validate);
        rig.Iterations = 16;
        goal.Priority = float.NaN;
        Reject<InvalidDataException>(scene.Validate);
    }

    private static void Mirrors()
    {
        using var scene = new SceneWorld();
        var parent = scene.Create("FBX");
        parent.Transform.Rotation = Quaternion.CreateFromYawPitchRoll(0.4f, 0.3f, -0.2f);
        var root = Bone(scene, parent, Vector3.UnitY);
        var tip = Bone(scene, root, Vector3.UnitX);
        var body = scene.Add<FullBodyIK>(root);
        var goal = Aim(scene, tip);
        goal.RotationWeight = 1;
        var turn = Quaternion.CreateFromYawPitchRoll(0.3f, -0.25f, 0.85f);
        using var engine = Start(scene);
        static Vector3 Signs(int bits) => new((bits & 1) == 0 ? 1 : -1, (bits & 2) == 0 ? 1 : -1, (bits & 4) == 0 ? 1 : -1);
        for (int i = 0; i < 64; ++i)
        {
            parent.Transform.Scale = Signs(i) * 1.5f;
            root.Transform.Scale = Signs(i >> 3);
            tip.Transform.Scale = Signs(i ^ (i >> 3));
            root.Transform.Rotation = turn;
            tip.Transform.Rotation = Quaternion.Identity;
            goal.Target!.Transform.Local = goal.MarkerPose();
            root.Transform.Rotation = Quaternion.Identity;
            engine.Tick(0);
            var actual = goal.MarkerPose();
            Check(Vector3.Distance(actual.Position, goal.Target.Transform.Position) < 0.001f);
            Check(Math.Abs(Quaternion.Dot(actual.Rotation, goal.Target.Transform.Rotation)) > 0.99999f);
            body.Weight = 0;
            engine.Tick(0);
            body.Weight = 1;
        }
        root.Transform.Scale = new(1, 1, 2);
        Reject<InvalidDataException>(() => engine.Tick(0));
    }

    private static void Layering()
    {
        using var scene = new SceneWorld();
        var root = scene.Create("Shoulder");
        var elbow = Bone(scene, root, Vector3.UnitX);
        var hand = Bone(scene, elbow, Vector3.UnitX);
        var limb = scene.Add<TwoBoneIK>(hand);
        limb.Target = Bone(scene, null, new(1, 0, 1));
        var body = scene.Add<FullBodyIK>(root);
        Aim(scene, elbow).Target!.Transform.Position = Vector3.UnitY;
        using var engine = Start(scene);
        engine.Tick(0);
        Check(Vector3.Distance(hand.World.Translation, limb.Target.Transform.Position) < 0.001f);
        body.Enabled = false;
        engine.Tick(0.02);
        limb.Enabled = false;
        engine.Tick(0);
        Check(root.Transform.Rotation == Quaternion.Identity && elbow.Transform.Rotation == Quaternion.Identity);
    }

    private static void Capacity()
    {
        foreach (bool extraGoal in new[] { true, false })
        {
            using var scene = new SceneWorld();
            var root = scene.Create("Root");
            var body = scene.Add<FullBodyIK>(root);
            var tip = root;
            for (int i = 1; i <= 112; i++) tip = Bone(scene, tip, Vector3.UnitX);
            Aim(scene, tip);
            for (int i = 0; i < 15; i++) Aim(scene, Bone(scene, root, Vector3.UnitY));
            using var engine = Start(scene);
            engine.Tick(0);
            Check(body.ActiveGoals == 16 && body.JointCount == 128);
            if (extraGoal) Aim(scene, root);
            else
            {
                tip.Get<IKGoal>()!.Enabled = false;
                Aim(scene, Bone(scene, tip, Vector3.UnitX));
            }
            Reject<InvalidDataException>(() => engine.Tick(0));
            Check(body.ActiveGoals == 0 && body.JointCount == 0);
        }
    }

    private static void Groups()
    {
        using var scene = new SceneWorld();
        const int count = 128;
        var rigs = new FullBodyIK[count];
        var points = new IKGoal[count];
        for (int i = 0; i < count; i++)
        {
            var root = Bone(scene, null, new(i, 0, 0));
            rigs[i] = scene.Add<FullBodyIK>(root);
            for (int j = 0; j < 3; j++)
            {
                var tip = Bone(scene, root, new(0, j + 1, 0));
                scene.Add<IKJoint>(tip);
                points[i] = Aim(scene, tip);
            }
        }
        using var host = Start(scene);
        for (int i = 0; i < 24; i++) host.Tick(0);
        long before = GC.GetAllocatedBytesForCurrentThread();
        long start = Stopwatch.GetTimestamp();
        for (int i = 0; i < 128; i++) host.Tick(0);
        double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Console.WriteLine($"[IK groups] {count} rigs, {count * 3} goals, 128 frames in {ms:F2} ms, {bytes} B");
        Check(bytes == 0);
        foreach (var rig in rigs) Check(rig.ActiveGoals == 3 && rig.PositionError < 1e-6f);

        scene.Reparent(points[0].Node, rigs[1].Node, false);
        points[0].Target!.Transform.Local = points[0].MarkerPose();
        points[2].Target!.Active = false;
        points[3].Enabled = false;
        rigs[4].Weight = 0;
        scene.Reparent(rigs[5].Node, rigs[6].Node);
        rigs[5].Enabled = false;
        host.Tick(0);
        Check(rigs[0].ActiveGoals == 2 && rigs[1].ActiveGoals == 4);
        Check(rigs[2].ActiveGoals == 2 && rigs[3].ActiveGoals == 2);
        Check(rigs[4].ActiveGoals == 0 && rigs[5].ActiveGoals == 0 && rigs[6].ActiveGoals == 3);
        points[2].Target!.Active = true;
        points[3].Enabled = true;
        rigs[4].Weight = 1;
        rigs[5].Enabled = true;
        scene.Delete(points[0].Target!);
        host.Tick(0);
        Check(rigs[1].ActiveGoals == 3 && points[0].Target == null);
        for (int i = 2; i < 7; i++) Check(rigs[i].ActiveGoals == 3);
    }

    private static void Branches()
    {
        using var scene = new SceneWorld();
        var root = scene.Create("Base");
        var rig = scene.Add<FullBodyIK>(root);
        var tips = new List<IKGoal>();
        for (int i = 0; i < 16; i++)
        {
            var node = root;
            for (int j = 0; j < 7; j++)
                node = Bone(scene, node, j == 0 ? new(i * 0.1f, 0, 0) : Vector3.UnitY * 0.25f);
            var goal = Aim(scene, node);
            goal.Target!.Transform.Position += new Vector3((i - 7.5f) * 0.016f, -0.08f, (i % 3 - 1) * 0.1f);
            goal.Target.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, (i - 8) * 0.04f);
            goal.RotationWeight = 1;
            tips.Add(goal);
        }
        using var engine = Start(scene);
        foreach (bool shared in new[] { false, true })
        {
            rig.MaxRootShift = shared ? 0.2f : 0;
            engine.Tick(0);
            Check(rig.ActiveGoals == 16 && rig.JointCount == 113 && rig.IterationsUsed > 0);
            var expected = tips.Select(t => t.Node.World).ToArray();
            long before = GC.GetAllocatedBytesForCurrentThread();
            long start = Stopwatch.GetTimestamp();
            for (int i = 0; i < 32; i++) engine.Tick(0);
            double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds / 32;
            long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
            Console.WriteLine($"[IK branches] root shift {shared}, 113 joints, 16 goals, {rig.IterationsUsed} iterations, " +
                $"{rig.PositionError:G6} m, {rig.RotationError:G6} rad, {ms:F3} ms/frame, {bytes} B");
            Check(bytes == 0);
            for (int i = 0; i < tips.Count; i++)
            {
                Check(expected[i] == tips[i].Node.World);
                Check(Vector3.Distance(expected[i].Translation, tips[i].Target!.World.Translation) < 0.002f);
                var rotation = Transform3.FromMatrix(expected[i]).Rotation;
                Check(Math.Abs(Quaternion.Dot(rotation, tips[i].Target!.Transform.Rotation)) > 0.999999f);
            }
        }
    }

    private static void Balance()
    {
        using var scene = new SceneWorld();
        var parent = scene.Create("Character");
        parent.Transform.Scale = new(2);
        parent.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2);
        var root = Bone(scene, parent, Vector3.UnitY);
        var rig = scene.Add<FullBodyIK>(root);
        rig.MaxRootShift = 0.4f;
        var goal = Aim(scene, root);
        var start = root.World.Translation;
        goal.Target!.Transform.Position = start + Vector3.UnitZ;
        using var engine = Start(scene);
        engine.Tick(0);
        Check(Vector3.Distance(root.World.Translation, start + 0.4f * Vector3.UnitZ) < 0.001f);
        rig.MaxRootShift = 2;
        goal.PositionWeight = 0.25f;
        engine.Tick(0);
        Check(Vector3.Distance(root.World.Translation, start + 0.25f * Vector3.UnitZ) < 0.001f);
        var second = Aim(scene, Bone(scene, root, Vector3.Zero));
        second.Target!.Transform.Position = start - Vector3.UnitZ;
        second.Priority = 10;
        goal.PositionWeight = 1;
        engine.Tick(0);
        Check(rig.RootShift.Z < -0.7f && rig.RootShift.Z > -1);
        engine.Dispose();
        Check(root.Transform.Position == Vector3.UnitY);
    }
}
