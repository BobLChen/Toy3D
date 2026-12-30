using System.Numerics;
using Toy3D.Core;
using Toy3D.Scenes;
using static Tests;

internal static class FootCases
{
    public static void Run()
    {
        const double dt = 1.0 / 60;
        using var world = new SceneWorld();
        var platform = world.Create("Deck");
        var ground = world.Add<Collider>(platform);
        ground.Size = new(8, 0.2f, 8);
        ground.Center = new(0, -0.1f, 0);
        ground.Layer = 3;
        var trigger = world.Add<Collider>(world.Create("Zone"));
        trigger.IsTrigger = true;
        trigger.Layer = 3;
        trigger.Size = new(4, 0.05f, 4);
        trigger.Node.Transform.Position = new(0, 0.1f, 0);
        var body = world.Create("Character");
        var self = world.Add<Collider>(body);
        self.Layer = 3;
        self.Size = new(0.5f, 0.05f, 0.5f);
        self.Center = new(0, 0.045f, 0);
        var hip = world.Create("Hip", body);
        var knee = world.Create("Knee", hip);
        var foot = world.Create("Foot", knee);
        hip.Transform.Position = new(0, 0.94f, 0);
        knee.Transform.Position = new(0, -0.43f, -0.265f);
        foot.Transform.Position = new(0, -0.43f, 0.265f);
        var pole = world.Create("Pole", body);
        pole.Transform.Position = new(0, 0.4f, -0.9f);
        var ik = world.Add<TwoBoneIK>(foot);
        ik.Pole = pole;
        ik.GroundFoot = true;
        ik.RotationWeight = 1;
        ik.GroundLayers = 1 << 3;
        using var clone = SceneWorld.Deserialize(world.Serialize());
        Check(clone.Find<TwoBoneIK>(ik.Id) is { GroundFoot: true, PlantedOn: null, GroundLayers: 8 });
        using var engine = new EngineHost();
        engine.Add(new SceneSimulation(world));
        engine.Start();
        engine.Tick(dt);
        Check(ik.PlantedOn == ground);
        Check(Vector3.Distance(foot.World.Translation, new(0, 0.06f, 0)) < 1e-5f);
        var original = foot.World.Translation;

        // Root motion should not drag a planted foot. The support moves underneath it.
        for (int i = 0; i < 240; i++)
        {
            float t = i * 0.05f;
            body.Transform.Position = new(0.08f * MathF.Sin(t), 0, 0.03f * MathF.Cos(t));
            platform.Transform.Position = new(0.06f * MathF.Cos(t), 0.04f * MathF.Sin(t), -0.03f * MathF.Sin(t));
            engine.Tick(dt);
            Check(ik.PlantedOn == ground);
            Check(Vector3.Distance(foot.World.Translation, original + platform.Transform.Position) < 0.0001f);
            Check(Math.Abs(Vector3.Distance(hip.World.Translation, knee.World.Translation) - knee.Transform.Position.Length()) < 1e-5f);
        }
        platform.Transform.Position = default;
        body.Transform.Position = new(0, 0.075f, 0);
        engine.Tick(dt);
        Check(ik.PlantedOn == ground);
        body.Transform.Position = new(0, 0.16f, 0);
        engine.Tick(dt);
        Check(ik.PlantedOn == null && Math.Abs(foot.World.Translation.Y - 0.24f) < 1e-5f);
        body.Transform.Position = new(0, 0.075f, 0);
        engine.Tick(dt);
        Check(ik.PlantedOn == null);
        body.Transform.Position = new(0.5f, 0, 0);
        engine.Tick(dt);
        Check(ik.PlantedOn == ground && Math.Abs(ik.ContactPoint.X - 0.5f) < 1e-5f);
        platform.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.24f);
        engine.Tick(dt);
        Check(Vector3.Distance(ik.ContactPoint, Vector3.Transform(new(0.5f, 0, 0), platform.World)) < 1e-4f);
        body.Transform.Position = default;
        platform.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.5f);
        engine.Tick(dt);
        var normal = Vector3.Transform(Vector3.UnitY, platform.Transform.Rotation);
        Check(ik.PlantedOn == ground && Vector3.Distance(ik.ContactNormal, normal) < 0.0001f);
        Check(Vector3.Distance(foot.World.Translation, normal * ik.SoleHeight) < 0.0001f);
        Check(Vector3.Distance(Vector3.TransformNormal(Vector3.UnitY, foot.World), normal) < 0.0001f);
        ik.SlopeLimit = 15;
        engine.Tick(dt);
        Check(ik.PlantedOn == null && Math.Abs(foot.World.Translation.Y - 0.08f) < 1e-5f);
        platform.Transform.Rotation = Quaternion.Identity;
        ik.GroundLayers = 1;
        engine.Tick(dt);
        Check(ik.PlantedOn == null);
        ik.GroundLayers = -1;
        engine.Tick(dt);
        Check(ik.PlantedOn == ground);
        ik.Weight = 0;
        engine.Tick(dt);
        Check(ik.PlantedOn == null && hip.Transform.Rotation == Quaternion.Identity);
        ik.Weight = 1;
        engine.Tick(dt);
        Check(ik.PlantedOn == ground);
        ik.Enabled = false;
        engine.Tick(dt);
        Check(ik.PlantedOn == null && foot.Transform.Rotation == Quaternion.Identity);
        ik.Enabled = true;
        engine.Tick(dt);
        Check(ik.PlantedOn == ground);
        // The capsule starts on the surface. Keep the foot in the normal acquisition band
        // on the first airborne frame so the motor, not the distance test, must release it.
        self.Enabled = false;
        var motor = world.Add<CharacterMotor>(body);
        motor.PlayerInput = false;
        motor.Layers = 1 << 3;
        motor.JumpHeight = 0.25f;
        body.Transform.Position = new(0, 0.91f, 0);
        hip.Transform.Position = new(0, 0.03f, 0);
        engine.Tick(dt);
        Check(motor.Grounded && ik.PlantedOn == ground);
        motor.JumpRequested = true;
        engine.Tick(dt);
        Check(!motor.Grounded && motor.Velocity.Y > 0 && ik.PlantedOn == null);
        int airborne = 1;
        while (!motor.Grounded && airborne < 90)
        {
            engine.Tick(dt);
            if (!motor.Grounded) Check(ik.PlantedOn == null);
            airborne++;
        }
        Check(airborne > 10 && motor.Grounded && ik.PlantedOn == ground);
        motor.Enabled = false;
        world.Delete(platform);
        engine.Tick(dt);
        Check(ik.PlantedOn == null);
        ik.SoleUp = default;
        Reject<InvalidDataException>(() => engine.Tick(dt));
    }
}
