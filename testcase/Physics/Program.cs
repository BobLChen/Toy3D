using System.Numerics;
using Toy3D.Assets;
using Toy3D.Core;
using Toy3D.Core.Reflection;
using Toy3D.Scenes;
using Toy3D.Gameplay;
using static Tests;

const double Step = 1.0 / 60;

static EngineHost Play(SceneWorld world, double step = Step)
{
    var engine = new EngineHost(step);
    engine.Add(new SceneSimulation(world));
    try { engine.Start(); }
    catch { engine.Dispose(); throw; }
    return engine;
}

static GameObject Shape(SceneWorld world, Vector3 position, ColliderShape shape = ColliderShape.Box, bool movable = true)
{
    var node = world.Create(shape.ToString());
    node.Transform.Position = position;
    var collider = world.Add<Collider>(node);
    collider.Shape = shape;
    collider.Restitution = 0;
    if (movable) world.Add<RigidBody>(node);
    return node;
}

static Collider Floor(SceneWorld world)
{
    var floor = Shape(world, new(0, -0.5f, 0), movable: false).Get<Collider>()!;
    floor.Size = new(50, 1, 50);
    return floor;
}

if (args is [] or ["--removals"]) Measure("Collider removal, contacts and joint retirement", RemovalCases.Run);
if (args is ["--removals"]) return;
if (args is [] or ["--static-sync"]) Measure("Static PhysX updates and invalidation", StaticColliderCases.Run);
if (args is ["--static-sync"]) return;
if (args is [] or ["--dynamic-sync"]) Measure("Dynamic bodies under moving parent hierarchies", DynamicColliderCases.Run);
if (args is ["--dynamic-sync"]) return;
if (args is [] or ["--input"]) Measure("Control routing, impulses and input edges", InputCases.Run);
if (args is ["--input"]) return;
if (args is [] or ["--sparks"]) Measure("Particle collisions, filtering and rebound", SparkCases.Run);
if (args is ["--sparks"]) return;
if (args is [] or ["--queries"]) Measure("Sparse and filtered PhysX queries", QueryCases.Run);
if (args is [] or ["--motor"] or ["--queries"]) Measure("Motor sweeps and floor probes", MotorQueryCases.Run);
if (args is ["--queries"] or ["--motor"]) return;
if (args is [] or ["--fabric"] or ["--sweeps"]) Measure("Cloth particle sweeps and collision filtering", FabricSweepCases.Run);
if (args is ["--sweeps"]) return;
if (args is [] or ["--tearing"] or ["--fabric"]) Measure("Cloth topology, strain limits and independent pieces", FabricTearCases.Run);
if (args is ["--tearing"]) return;
if (args is [] or ["--crowd"] or ["--navigation"])
    Measure("Crowd avoidance, full-pair reference and large groups", CrowdCases.Run);
if (args is ["--crowd"]) return;
if (args is [] or ["--bake"] or ["--navigation"])
    Measure("Incremental navigation geometry, tiles and route invalidation", NavigationBakeCases.Run);
if (args is ["--bake"]) return;
if (args is [] or ["--grid"] or ["--navigation"])
    Measure("Sparse grid searches and Dijkstra reference", GridSearchCases.Run);
if (args is ["--grid"]) return;
if (args is [] or ["--routes"] or ["--navigation"])
    Measure("Multi-surface navigation and route invalidation", RouteCases.Run);
if (args is ["--routes"]) return;
if (args is [] or ["--links"] or ["--navigation"])
    Measure("Navigation links, cost, reach and motor traversal", NavigationLinkCases.Run);
if (args is ["--links"]) return;
if (args is [] or ["--navigation"])
    Measure("Recast surfaces and Detour path corridors", PolygonNavigationCases.Run);
if (args is ["--navigation"]) return;
if (args is [] or ["--fracture"]) Measure("Multi-level fracture, impulses and nested recovery", FractureCases.Run);
if (args is ["--fracture"]) return;
Measure("Cloth folded layers, spatial queries and stability", FabricContactCases.Run);
if (args is ["--fabric"]) return;

Measure("PhysX free fall, contacts, resting and raycasts", () =>
{
    using var world = new SceneWorld();
    var floor = Floor(world);
    floor.Layer = 2;
    var sphere = Shape(world, new(0, 3, 0), ColliderShape.Sphere);
    var body = sphere.Get<RigidBody>()!;
    var collider = sphere.Get<Collider>()!;
    int enter = 0, exit = 0, ground = 0;
    collider.Entered += collision =>
    {
        Check(collision.Other == floor && !collision.IsTrigger);
        Check(collision.Normal.Y > 0.99f && Math.Abs(collision.Point.Y) < 0.1f);
        enter++;
    };
    floor.Entered += c => { Check(c.Normal.Y < -0.99f); ground++; };
    floor.Exited += c => { Check(c.Other == collider); exit++; };
    using var engine = Play(world);
    Check(world.Physics is { Loaded: true, ActorCount: 2, Steps: 0 });
    Check(world.Physics.Raycast(new(0, 5, 0), new(0, -2, 0), 20, out var hit));
    Check(hit.Collider == collider && Math.Abs(hit.Distance - 1.5f) < 0.001f && hit.Normal.Y > 0.999f);
    Check(world.Physics.Raycast(new(0, 5, 0), -Vector3.UnitY, 20, out hit, 1 << 2) && hit.Collider == floor);
    Check(!world.Physics.Raycast(new(0, 5, 0), -Vector3.UnitY, 1, out _));
    Check(!world.Physics.Raycast(new(0, 5, 0), -Vector3.UnitY, 10, out _, 0));
    Reject<ArgumentOutOfRangeException>(() => world.Physics.Raycast(default, default, 1, out _));
    engine.Tick(Step);
    Check(Math.Abs(body.LinearVelocity.Y + 9.81f / 60) < 0.0001f);
    Check(sphere.Transform.Position.Y < 3);
    for (int i = 1; i < 180; i++) engine.Tick(Step);
    Check(Math.Abs(sphere.Transform.Position.Y - 0.5f) < 0.005f && body.IsSleeping);
    Check(ground == 1 && enter == 1 && exit == 0);
    body.AddImpulse(new(0, 5, 0));
    engine.Tick(Step * 3);
    Check(!body.IsSleeping && exit == 1 && sphere.Transform.Position.Y > 0.7f);
    engine.Dispose();
    Check(world.Physics is { Loaded: false, ActorCount: 0 });
});

Measure("Kinematic targets, forces, mass and angular motion", () =>
{
    using var world = new SceneWorld();
    world.Settings.Gravity = Vector3.Zero;
    var ball = Shape(world, Vector3.Zero, ColliderShape.Sphere);
    var b = ball.Get<RigidBody>()!;
    b.Mass = 2;
    var box = Shape(world, new(-3, 0, 0));
    var k = box.Get<RigidBody>()!;
    k.IsKinematic = true;
    using var host = Play(world);
    b.AddForce(new(12, 0, 0));
    b.AddImpulse(new(0, 4, 0));
    b.AddTorque(Vector3.UnitY);
    b.AddAngularImpulse(Vector3.UnitZ);
    host.Tick(Step);
    Check(Vector3.Distance(b.LinearVelocity, new(0.1f, 2, 0)) < 0.0001f);
    Check(b.AngularVelocity.Y > 0 && b.AngularVelocity.Z > 0 && ball.Transform.Rotation != Quaternion.Identity);
    host.Tick(Step);
    Check(Math.Abs(b.LinearVelocity.X - 0.1f) < 0.0001f);
    b.LinearVelocity = Vector3.Zero;
    Reject<InvalidOperationException>(() => k.AddForce(Vector3.One));
    for (int i = 0; i < 20; i++)
    {
        box.Transform.Position += new Vector3(0.13f, 0, 0);
        host.Tick(Step);
    }
    Check(b.LinearVelocity.X > 1 && ball.Transform.Position.X > 0.4f);
    Check(Math.Abs(box.Transform.Position.X + 0.4f) < 0.001f);
    // Isolate the gravity delta from the previous contact's tangential impulse.
    ball.Transform.Position = new(0, 4, 0);
    var previous = b.LinearVelocity;
    world.Settings.Gravity = new(0, -20, 0);
    host.Tick(Step);
    Check(Vector3.Distance(b.LinearVelocity, previous + new Vector3(0, -20f / 60, 0)) < 0.0001f,
        $"Gravity velocity {previous} -> {b.LinearVelocity}");
    b.UseGravity = false;
    b.LinearVelocity = Vector3.Zero;
    host.Tick(Step);
    Check(Math.Abs(b.LinearVelocity.Y) < 0.01f);
});

Measure("Triggers, layer filtering and removal in a callback", () =>
{
    using var world = new SceneWorld();
    world.Settings.Gravity = Vector3.Zero;
    var sensor = Shape(world, default, movable: false).Get<Collider>()!;
    sensor.IsTrigger = true;
    sensor.Layer = 1;
    sensor.CollisionMask = 1 << 2;
    var pass = Shape(world, new(-2, 0, 0));
    pass.Get<Collider>()!.Layer = 2;
    pass.Get<RigidBody>()!.LinearVelocity = new(4, 0, 0);
    var skip = Shape(world, new(-2, 0, 0));
    skip.Get<Collider>()!.CollisionMask = 1 << 1;
    skip.Get<RigidBody>()!.LinearVelocity = new(4, 0, 0);
    int enter = 0, exit = 0;
    sensor.Entered += c => { Check(c.IsTrigger && c.Other.Node == pass); enter++; };
    sensor.Exited += c => { Check(c.IsTrigger && c.Other.Node == pass); exit++; };
    using var host = Play(world);
    for (int i = 0; i < 60; i++) host.Tick(Step);
    Check(enter == 1 && exit == 1 && pass.Transform.Position.X > 1.95f);
    Check(Math.Abs(skip.Transform.Position.X - pass.Transform.Position.X) < 0.001f);
    pass.Transform.Position = default;
    sensor.Entered += c => world.Delete(c.Other.Node);
    host.Tick(Step);
    Check(!pass.IsAlive && enter == 2);
    host.Tick(Step);
    Check(exit == 2 && world.Physics.ActorCount == 2);
});

Measure("Lifecycle, CCD, gravity wake and collision geometry", () =>
{
    using var world = new SceneWorld();
    using var engine = Play(world);
    Check(world.Physics is { ActorCount: 0, Loaded: false });
    var floor = Floor(world);
    floor.Size = new(8, 0.05f, 8);
    floor.Node.Transform.Position = new(0, -0.025f, 0);
    var fast = Shape(world, new(0, 2, 0), ColliderShape.Sphere);
    fast.Transform.Scale = new(0.2f);
    var body = fast.Get<RigidBody>()!;
    body.Continuous = true;
    body.LinearVelocity = new(0, -300, 0);
    engine.Tick(Step);
    Check(world.Physics.ActorCount == 2 && fast.Transform.Position.Y >= 0.09f);
    for (int i = 0; i < 150; i++) engine.Tick(Step);
    Check(body.IsSleeping);
    world.Settings.Gravity = new(0, 4, 0);
    engine.Tick(2 * Step);
    Check(!body.IsSleeping && body.LinearVelocity.Y > 0);
    world.Settings.Gravity = new(0, -9.81f, 0);
    fast.Active = false;
    engine.Tick(Step);
    Check(world.Physics.ActorCount == 1);
    fast.Active = true;
    world.Remove(body);
    fast.Transform.Position = new(2, 1, 0);
    engine.Tick(Step);
    Check(world.Physics.ActorCount == 2 && fast.Transform.Position.Y == 1);
    var shape = fast.Get<Collider>()!;
    shape.Enabled = false;
    engine.Tick(Step);
    Check(world.Physics.ActorCount == 1);
    shape.Enabled = true;
    fast.Transform.Scale = new(1, 2, 1);
    shape.Shape = ColliderShape.Capsule;
    shape.Height = 1.5f;
    shape.Radius = 0.3f;
    shape.Center = new(0, 0.1f, 0);
    world.Add<RigidBody>(fast);
    fast.Transform.Position = new(0, 4, 0);
    for (int i = 0; i < 120; i++) engine.Tick(Step);
    Check(Math.Abs(fast.Transform.Position.Y - 1.3f) < 0.01f);
    Check(world.Physics.Raycast(new(0, 6, 0), -Vector3.UnitY, 10, out var top) && Math.Abs(top.Point.Y - 3) < 0.01f);
    world.Remove(shape);
    world.Delete(floor.Node);
    engine.Tick(Step);
    Check(world.Physics is { ActorCount: 0, Loaded: false });
    var fresh = Shape(world, Vector3.One);
    engine.Tick(Step);
    Check(world.Physics.ActorCount == 1 && fresh.Transform.Position.Y < 1);
});

Measure("Fixed scripts, hierarchy and independent scenes", () =>
{
    var schema = new SceneSchema();
    schema.Types.Register<Kick>();
    using var world = new SceneWorld(schema);
    world.Settings.Gravity = default;
    var child = Shape(world, new(0, 1, 0));
    var parent = Shape(world, new(4, 1, -2));
    parent.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitX, 0.7f);
    parent.Transform.Scale = new(2);
    parent.Get<RigidBody>()!.LinearVelocity = Vector3.UnitX * 4;
    parent.Get<Collider>()!.CollisionMask = 0;
    world.Reparent(child, parent, false);
    var script = world.Add<Kick>(child);
    var initial = child.World.Translation;
    using var main = Play(world, 0.01);
    using var second = new SceneWorld();
    var other = Shape(second, Vector3.Zero);
    using var parallel = Play(second);
    main.Tick(0.005);
    Check(world.Physics.Steps == 0 && script.Tick == 0);
    main.Tick(0.005);
    Check(script.Tick == 1 && script.Moved && world.Physics.Steps == 1);
    for (int i = 1; i < 100; i++) main.Tick(0.01);
    Check(Vector3.Distance(child.World.Translation, initial + Vector3.UnitZ * 2) < 0.0001f);
    Check(Math.Abs(parent.Transform.Position.X - 8) < 0.0001f);
    Check(child.Transform.Scale == Vector3.One && other.Transform.Position == Vector3.Zero);
    parallel.Tick(Step);
    Check(other.Transform.Position.Y < 0);
    parallel.Dispose();
    child.Transform.Position = new(3, 0, 0);
    main.Tick(0.01);
    Check(child.World.Translation.X > 13.99f);
    parent.Active = false;
    main.Tick(0.01);
    Check(world.Physics.ActorCount == 0);
    parent.Active = true;
    world.Reparent(child, null);
    main.Tick(0.01);
    Check(world.Physics.ActorCount == 2);
});

Measure("Scene, prefab, play, pause, step and restore", () =>
{
    using var temp = new TestDirectory();
    using var doc = new SceneDocument(new SceneWorld());
    var source = Shape(doc.World, new(0, 4, 0), ColliderShape.Sphere);
    source.Get<RigidBody>()!.Mass = 2.5f;
    doc.Edit(w => w.Settings.Gravity = new(0, -12, 0));
    doc.Undo();
    Check(doc.World.Settings.Gravity.Y == -9.81f);
    doc.Redo();
    Check(doc.World.Settings.Gravity.Y == -12);
    var node = doc.World.Find<GameObject>(source.Id)!;
    var path = Path.Combine(temp.Root, "body.prefab");
    doc.World.SavePrefab(node, path);
    var instance = doc.World.Instantiate(path);
    instance.Transform.Position += Vector3.UnitX * 2;
    var copy = doc.World.Duplicate(instance);
    copy.Transform.Position += Vector3.UnitX * 2;
    Check(instance.Get<Collider>()?.Shape == ColliderShape.Sphere && copy.Get<RigidBody>()?.Mass == 2.5f);
    var before = doc.World.Serialize();
    for (int run = 0; run < 5; run++)
    {
        doc.Play();
        var sim = doc.World;
        Check(sim.Physics.ActorCount == 3 && !doc.EditWorld.Physics.Loaded);
        doc.Paused = true;
        doc.Tick(1);
        Check(sim.Physics.Steps == 0);
        doc.Step();
        Check(sim.Physics.Steps == 1 && sim.Find<GameObject>(node.Id)!.Transform.Position.Y < 4);
        Check(node.Transform.Position.Y == 4);
        doc.Stop();
        Check(!sim.Physics.Loaded && doc.World.Serialize().SequenceEqual(before));
    }
});

Measure("Validation and failed startup rollback", () =>
{
    using var scene = new SceneWorld();
    var node = Shape(scene, default);
    var collider = node.Get<Collider>()!;
    var body = node.Get<RigidBody>()!;
    Reject<ArgumentOutOfRangeException>(() => body.AddImpulse(new(float.NaN, 0, 0)));
    collider.Size = new(-1, 1, 1);
    Reject<InvalidDataException>(() => scene.Serialize());
    collider.Size = Vector3.One;
    body.Mass = 0;
    Reject<InvalidDataException>(() => Play(scene));
    body.Mass = 1;
    var root = scene.Create("Scaled parent");
    root.Transform.Scale = new(2, 1, 1);
    var child = Shape(scene, Vector3.One);
    scene.Reparent(child, root, false);
    Reject<InvalidDataException>(() => Play(scene));
    Check(!scene.Physics.Loaded && scene.Physics.ActorCount == 0);
    scene.Delete(root);
    using var engine = Play(scene);
    Reject<InvalidOperationException>(() => Play(scene));
    engine.Tick(Step);
    Check(scene.Physics.ActorCount == 1 && node.Transform.Position.Y < 0);
});

Measure("128 falling bodies over 600 steps", () =>
{
    using var world = new SceneWorld();
    Floor(world);
    var blocks = new List<GameObject>();
    for (int i = 0; i < 128; i++)
        blocks.Add(Shape(world, new((i % 16 - 8) * 1.5f, 2 + i % 5, (i / 16 - 4) * 1.5f),
            (ColliderShape)(i % 3)));
    using var host = Play(world);
    for (int i = 0; i < 600; i++) host.Tick(Step);
    Check(world.Physics.ActorCount == 129 && world.Physics.Steps == 600);
    foreach (var b in blocks)
    {
        var y = b.Get<Collider>()!.Shape == ColliderShape.Capsule ? 1 : 0.5f;
        Check(Math.Abs(b.Transform.Position.Y - y) < 0.01f);
        Check(b.Get<RigidBody>()!.IsSleeping);
    }
});

Measure("All-hit ray, sweeps, overlaps and filters", () =>
{
    using var world = new SceneWorld();
    var colliders = Enumerable.Range(0, 100).Select(i =>
    {
        var item = Shape(world, new(0, 0, -i * 3), movable: false).Get<Collider>()!;
        item.Layer = i % 2;
        item.IsTrigger = i % 4 == 0;
        return item;
    }).ToArray();
    using var engine = Play(world);
    var physics = world.Physics;
    Vector3 origin = new(0, 0, 5);
    foreach (var shape in new[] { QueryShape.Sphere(0.4f), QueryShape.Capsule(0.4f, 2), QueryShape.Box(new(0.8f)) })
    {
        var sweep = physics.Sweep(shape, origin, -Vector3.UnitZ * 310);
        Check(sweep.Length == 100 && Math.Abs(sweep[0].Distance - 4.1) < 0.01);
        for (int i = 0; i < 100; i++) Check(sweep[i].Collider == colliders[i]);
        Check(physics.Overlap(shape, default).Length == 1);
        Check(physics.Overlap(shape, default, triggers: false).Length == 0);
        Check(physics.Sweep(shape, origin, -Vector3.UnitZ * 310, 1, false, colliders[2]).Length == 24);
    }
    Check(physics.Overlap(QueryShape.Box(new(1, 1, 600)), default).Length == 100);
    Check(physics.RaycastAll(origin, -Vector3.UnitZ, 310, 2).Length == 50);
    Check(physics.RaycastAll(origin, -Vector3.UnitZ, 310, triggers: false)[0].Collider == colliders[1]);
    Reject<ArgumentException>(() => physics.Overlap(default, default));
    Reject<ArgumentOutOfRangeException>(() => QueryShape.Capsule(1, 1));
    Reject<ArgumentOutOfRangeException>(() => physics.Sweep(QueryShape.Sphere(1), origin, default));
    Reject<ArgumentOutOfRangeException>(() => physics.RaycastAll(origin, -Vector3.UnitZ, 0));
});

Measure("Constraints, drives, breakage, reattachment and release", () =>
{
    foreach (var kind in Enum.GetValues<JointKind>())
    {
        using var world = new SceneWorld();
        var ball = Shape(world, default);
        var link = world.Add<Joint>(ball);
        link.Kind = kind;
        link.Limits = true;
        link.MotorDegreesPerSecond = 60;
        link.MotorTorque = 100;
        link.Stiffness = 500;
        link.Damping = 50;
        using var engine = Play(world);
        for (int i = 0; i < 180; i++) engine.Tick(Step);
        Check(world.Physics.JointCount == 1);
        Check(Math.Abs(ball.Transform.Position.Y) < (kind == JointKind.Distance ? 1.1 : 0.01));
        if (kind == JointKind.Hinge) Check(Math.Abs(ball.Transform.Rotation.X) > 0.001f);
        link.Enabled = false;
        engine.Tick(Step);
        Check(world.Physics.JointCount == 0 && ball.Transform.Position.Y < 0);
        var anchor = Shape(world, new(0, 3, 0), movable: false);
        link.Enabled = true;
        link.Connected = anchor;
        link.ConnectedAnchor = new(0, -3, 0);
        engine.Tick(Step);
        Check(world.Physics.JointCount == 1);
        anchor.Get<Collider>()!.Size *= 2;
        engine.Tick(Step);
        Check(world.Physics.JointCount == 1);
        world.Delete(anchor);
        engine.Tick(Step);
        Check(world.Physics.JointCount == 0 && !link.Enabled && link.Connected == null);
    }
    using var scene = new SceneWorld();
    var joint = scene.Add<Joint>(Shape(scene, default));
    joint.BreakForce = 0.1f;
    int broke = 0;
    joint.Broke += () => broke++;
    using var host = Play(scene);
    for (int i = 0; i < 10; i++) host.Tick(Step);
    Check(joint.Broken && broke == 1 && scene.Physics.JointCount == 0);
    joint.BreakForce = 0;
    joint.Repair();
    host.Tick(Step);
    Check(!joint.Broken && scene.Physics.JointCount == 1);
});

Measure("Action transitions and capsule movement", () =>
{
    using var world = new SceneWorld();
    Floor(world);
    var wall = Shape(world, new(2, 2, 0), movable: false);
    wall.Get<Collider>()!.Size = new(0.1f, 4, 20);
    var player = world.Create("Player");
    player.Transform.Position = new(0, 0.9f, 0);
    var motor = world.Add<CharacterMotor>(player);
    using var host = Play(world);
    var input = world.Input;
    input.Set("Pad.LeftX", 0.1f);
    Check(input.Movement == default);
    input.Set("Key.D", 1);
    input.Set("Key.W", 1);
    Check(Math.Abs(input.Movement.Length() - 1) < 0.001);
    for (int i = 0; i < 60; i++) host.Tick(Step);
    Check(motor.Grounded && player.Transform.Position.X is > 1.55f and < 1.63f && player.Transform.Position.Z < -2.6f);
    input.Reset();
    input.Set("Key.Space", 1);
    input.Set("Key.Space", 0);
    Check(input.Pressed("Jump") && input.Released("Jump") && !input.Held("Jump"));
    host.Tick(Step / 4);
    host.Tick(Step);
    Check(!motor.Grounded && player.Transform.Position.Y > 0.95f);
    for (int i = 0; i < 100; i++) host.Tick(Step);
    Check(motor.Grounded && Math.Abs(player.Transform.Position.Y - 0.9) < 0.02);
    input.Set("Pad2.LeftX", 1);
    input.Set("Pad3.LeftY", -1);
    input.Set("Pad4.A", 1);
    Check(input.MovementFor(2) == Vector2.UnitX && input.MovementFor(3) == Vector2.UnitY);
    Check(input.Pressed("Jump", 4) && !input.Pressed("Jump") && input.Movement == default);
    input.Set("Key.A", 1);
    input.DisconnectPad(2);
    Check(input.MovementFor(2) == default && input.MovementFor(3) == Vector2.UnitY && input.Movement == -Vector2.UnitX);
    input.DisconnectPad(4);
    Check(input.Released("Jump", 4) && !input.Held("Jump", 4));
    Reject<ArgumentOutOfRangeException>(() => input.MovementFor(5));
    Reject<InvalidDataException>(() => input.Configure([new("Use", "Key.E", Player: 0)]));
    input.Reset();
    input.Rebind(0, new("Dash", "Key.Q"));
    input.Set("Key.Q", 1);
    Check(input.Pressed("Dash"));
    input.Delta("Mouse.X", 10);
    Check(Math.Abs(input.Axis("LookX") - 0.5f) < 0.001);
    host.Tick(Step);
    Check(input.Axis("LookX") == 0 && input.Held("Dash") && !input.Pressed("Dash"));
    Reject<InvalidDataException>(() => input.Configure([new("Test", "Key.W", float.NaN)]));
    using var folder = new TestDirectory();
    var project = Toy3D.Assets.ProjectPaths.Create(folder.Root, "Controls");
    input.Save(project);
    var restored = new InputActions();
    restored.Load(project);
    Check(input.Bindings.SequenceEqual(restored.Bindings));
});

foreach (var mode in Enum.GetValues<NavigationMode>())
Measure($"Navigation, occlusion, pursuit and obstacle changes ({mode})", () =>
{
    using var scene = new SceneWorld();
    Floor(scene);
    var wall = Shape(scene, new(0, 1, 0), movable: false);
    var obstacle = wall.Get<Collider>()!;
    obstacle.Layer = 1;
    obstacle.Size = new(1, 2, 4);
    var grid = scene.Add<NavigationGrid>(scene.Create("Navigation"));
    grid.Mode = mode;
    grid.Columns = grid.Rows = 25;
    var agent = scene.Create("Scout");
    agent.Transform.Position = new(-4, 0.9f, 0);
    var motor = scene.Add<CharacterMotor>(agent);
    motor.PlayerInput = false;
    var nav = scene.Add<NavigationAgent>(agent);
    var target = scene.Create("Target");
    target.Transform.Position = nav.Destination = new(4, 0.9f, 0);
    nav.Target = target;
    using var host = Play(scene);
    host.Tick(Step);
    Check(nav.State == AgentState.Patrol && nav.Path.Count > 0 && nav.Path.Any(p => Math.Abs(p.Z) > 2));
    Check(grid.Walkable is > 400 and < 625);
    var path = new List<Vector3>();
    Check(!grid.FindPath(new(-30, 0, 0), default, path));
    Check(!grid.FindPath(agent.World.Translation, Vector3.Zero, path));
    obstacle.Size = new(1, 2, 15);
    host.Tick(Step);
    grid.Bake();
    host.Tick(Step);
    Check(nav.State == AgentState.Blocked && nav.Path.Count == 0);
    obstacle.Size = new(1, 2, 4);
    host.Tick(Step);
    grid.Bake();
    bool chase = false;
    for (int i = 0; i < 360; i++) { host.Tick(Step); chase |= nav.State == AgentState.Chase; }
    Check(chase && nav.State == AgentState.Arrived, $"State {nav.State} @ {agent.World.Translation}");
    Check(Vector3.Distance(agent.Transform.Position, target.Transform.Position) <= nav.StopDistance + 0.02f);
    target.Transform.Position = new(-4, 1, 0);
    host.Tick(Step);
    Check(nav.State == AgentState.Arrived);
    scene.Delete(target);
    Check(nav.Target == null);
});

foreach (var mode in Enum.GetValues<NavigationMode>())
Measure($"Stacked navigation, underpasses, stairs and clearance ({mode})", () =>
{
    using var scene = new SceneWorld();
    Floor(scene);
    Collider Deck(float x, float y, float width)
    {
        var c = Shape(scene, new(x, y - 0.05f, 0), movable: false).Get<Collider>()!;
        c.Size = new(width, 0.1f, 1.5f);
        return c;
    }
    var bridge = Deck(0, 3, 4.8f);
    var grid = scene.Add<NavigationGrid>(scene.Create("Grid"));
    grid.Mode = mode;
    grid.Levels = 3;
    grid.Columns = 31;
    grid.Rows = 11;
    grid.CellSize = 0.5f;
    grid.Radius = 0.15f;
    grid.MaxStep = 0.31f;
    var path = new List<Vector3>();
    using var host = Play(scene);
    Check(grid.Walkable > 31 * 11);
    Check(grid.FindPath(new(-2, 3.9f, 0), new(2, 3.9f, 0), path) && path.All(p => Math.Abs(p.Y - 3) < 0.001f));
    Check(grid.FindPath(new(0, 0.9f, -2), new(0, 0.9f, 2), path) && path.All(p => Math.Abs(p.Y) < 0.001f));
    Check(!grid.FindPath(new(0, 0.9f, 0), new(0, 3.9f, 0), path));
    for (int i = 1; i <= 9; i++) Deck(7.5f - i * 0.5f, i * 0.3f, 0.49f);
    Deck(2.5f, 3, 0.49f);
    host.Tick(Step);
    grid.Bake();
    Check(grid.FindPath(new(0, 0.9f, 0), new(0, 3.9f, 0), path));
    if (mode == NavigationMode.Grid)
    {
        Check(path.Count > 25 && path.Any(p => p.X == 7 && Math.Abs(p.Y - 0.3f) < 0.001f),
            $"Stair traversal: {path.Count} samples up to X={path.Max(p => p.X)}");
        for (int i = 1; i < path.Count; i++) Check(Math.Abs(path[i - 1].Y - path[i].Y) <= grid.MaxStep);
    }
    else Check(path.Count >= 3 && path.Any(p => p.X >= 6.5f) && path[^1].Y > 2.99f);
    bridge.Node.Transform.Position -= new Vector3(0, 1.5f, 0);
    host.Tick(Step);
    grid.Bake();
    Check(!grid.FindPath(new(0, 0.9f, 0), new(0, 0.9f, 2), path));
});

Measure("Reciprocal passing with independent paths", () =>
{
    using var scene = new SceneWorld();
    Floor(scene);
    var grid = scene.Add<NavigationGrid>(scene.Create("Grid"));
    grid.Columns = grid.Rows = 25;
    NavigationAgent Walker(float x)
    {
        var node = scene.Create("Walker");
        node.Transform.Position = new(x, 0.9f, 0);
        var walker = scene.Add<CharacterMotor>(node);
        walker.PlayerInput = false;
        walker.Speed = 2.5f;
        var agent = scene.Add<NavigationAgent>(node);
        agent.Destination = new(-x, 0.9f, 0);
        return agent;
    }
    var left = Walker(-4);
    var right = Walker(4);
    using var host = Play(scene);
    float nearest = float.MaxValue;
    for (int i = 0; i < 270; i++)
    {
        host.Tick(Step);
        nearest = Math.Min(nearest, Vector3.Distance(left.Node.World.Translation, right.Node.World.Translation));
    }
    Check(nearest >= 0.7f, $"Nearest approach {nearest}");
    Check(left.State == AgentState.Arrived && right.State == AgentState.Arrived);
    Check(left.Node.World.Translation.X > 3 && right.Node.World.Translation.X < -3);
});

Measure("Squad blackboard, signals, expiry, isolation and capacity", () =>
{
    using var scene = new SceneWorld();
    Floor(scene);
    scene.Add<NavigationGrid>(scene.Create("Grid"));
    NavigationAgent Guard(string name, float x)
    {
        var node = scene.Create(name);
        node.Transform.Position = new(x, 0.9f, 0);
        var motor = scene.Add<CharacterMotor>(node);
        motor.PlayerInput = false;
        motor.Speed = 0;
        return scene.Add<NavigationAgent>(node);
    }
    var scout = Guard("Scout", -1);
    var ally = Guard("Support", 2);
    var player = scout.Target = scene.Create("Intruder");
    player.Transform.Position = new(0, 0.9f, -4);
    // Create after both readers. Expiry must be processed at the start of the step.
    var board = scene.Add<Blackboard>(scene.Create("Squad"));
    scout.BlackboardNode = ally.BlackboardNode = board.Node;
    scout.SetTree(new(AgentTask.Sequence, 0), new(AgentTask.ReportTarget, 1, 3 * Step, "alert.position"),
        new(AgentTask.WriteNumber, 1, 7, "level"));
    ally.SetTree(new(AgentTask.Selector, 0), new(AgentTask.WhileKey, 1, Key: "alert.position"),
        new(AgentTask.NumberAtLeast, 2, 5, "level"), new(AgentTask.MoveToReport, 2, Key: "alert.position"),
        new(AgentTask.Idle, 1));
    using var host = Play(scene);
    host.Tick(Step);
    Check(scout.CanSeeTarget && !ally.CanSeeTarget && ally.State == AgentState.Search && ally.Path.Count != 0);
    Check(board.TryPosition("alert.position", out var p) && p == player.Transform.Position);
    Check(board.TryNumber("level", out var level) && level == 7 && !board.TryNumber("Level", out _));
    Check(!board.TrySet("level", Vector3.One) && !board.TryPosition("level", out _));
    Check(!board.TrySet("alert.position", 1) && !board.TryNumber("alert.position", out _));
    using (var copy = SceneWorld.Deserialize(scene.Serialize()))
    {
        var reader = copy.Find<NavigationAgent>(ally.Id)!;
        Check(reader.GetTree().SequenceEqual(ally.GetTree()) && reader.Board?.Id == board.Id);
        Check(reader.Board!.Facts.IsEmpty && board.Facts.Length == 2);
    }
    player.Transform.Position += Vector3.UnitX;
    host.Tick(Step);
    Check(board.TryPosition("alert.position", out p) && p == player.Transform.Position);
    player.Active = false;
    for (int i = 0; i < 2; i++)
    {
        host.Tick(Step);
        Check(ally.State == AgentState.Search && ally.Trace[3] == BehaviorStatus.Running);
    }
    host.Tick(Step);
    Check(ally.State == AgentState.Idle && !board.Contains("alert.position") && ally.Trace[3] == null);
    Check(board.Contains("level"));
    ally.SetTree(new(AgentTask.Sequence, 0), new(AgentTask.HasKey, 1, Key: "level"),
        new(AgentTask.ClearKey, 1, Key: "level"));
    host.Tick(Step);
    Check(board.Facts.IsEmpty && ally.Trace[0] == BehaviorStatus.Success);
    host.Tick(Step);
    Check(ally.Trace[0] == BehaviorStatus.Failure);
    Reject<ArgumentException>(() => board.Contains(""));
    Reject<ArgumentException>(() => board.TrySet("bad\nkey", 1));
    Reject<ArgumentOutOfRangeException>(() => board.TrySet("key", double.NaN));
    Reject<ArgumentOutOfRangeException>(() => board.TrySet("key", new Vector3(float.MaxValue)));
    Reject<ArgumentOutOfRangeException>(() => board.TrySet("key", 0, -1));
    Reject<InvalidDataException>(() => scout.SetTree(new(AgentTask.Sequence, 0), new(AgentTask.ReportTarget, 1)));
    Reject<InvalidDataException>(() => scout.SetTree(new(AgentTask.Sequence, 0),
        new(AgentTask.MoveToReport, 1, Key: new string('x', 49))));
    for (int trial = 0; trial < 16; trial++)
    {
        for (int i = 0; i < Blackboard.Capacity; i++) Check(board.TrySet($"unit.{i}", i, Step));
        Check(!board.TrySet("overflow", 42) && board.TrySet("unit.0", 99, Step));
        host.Tick(Step);
        Check(board.Facts.IsEmpty);
    }
    player.Active = true;
    host.Tick(Step);
    Check(ally.Trace[2] == BehaviorStatus.Success && board.Facts.Length == 1 && board.Contains("alert.position"));
    board.Enabled = false;
    host.Tick(Step);
    Check(board.Facts.IsEmpty && scout.Board == null && scout.Trace[0] == BehaviorStatus.Failure);
    board.Enabled = true;
    host.Tick(Step);
    Check(board.Facts.Length == 1 && !board.Contains("level"));
    scene.Remove(board);
    Check(scout.BlackboardNode == null && ally.BlackboardNode == null);
    board = scene.Add<Blackboard>(board.Node);
    scout.BlackboardNode = board.Node;
    scene.Delete(board.Node);
    host.Tick(Step);
    Check(scout.Board == null && scout.BlackboardNode == null && !board.IsAlive);
});

Measure("Authored behavior trees, perception, priority and debug trace", () =>
{
    using var scene = new SceneWorld();
    Floor(scene);
    scene.Add<NavigationGrid>(scene.Create("Grid"));
    var npc = scene.Create("Scout");
    npc.Transform.Position = new(0, 0.9f, 0);
    var motor = scene.Add<CharacterMotor>(npc);
    motor.PlayerInput = false;
    motor.Speed = 0;
    var agent = scene.Add<NavigationAgent>(npc);
    agent.SightDegrees = 180;
    agent.MemorySeconds = (float)(Step * 5);
    agent.Destination = new(4, 0.9f, 0);
    var intruder = agent.Target = scene.Create("Player");
    intruder.Transform.Position = new(0, 0.9f, 5);
    BehaviorStep[] tree =
    [
        new(AgentTask.Selector, 0),
        new(AgentTask.Sequence, 1),
        new(AgentTask.WithinRange, 2, 2),
        new(AgentTask.Flee, 2, 4),
        new(AgentTask.WhileVisible, 1),
        new(AgentTask.Wait, 2, Step * 3),
        new(AgentTask.Chase, 2),
        new(AgentTask.WhileRemembered, 1),
        new(AgentTask.Search, 2),
        new(AgentTask.MoveToDestination, 1),
    ];
    agent.SetTree(tree);
    var bytes = scene.Serialize();
    using var duplicate = SceneWorld.Deserialize(bytes);
    var second = duplicate.Find<NavigationAgent>(agent.Id)!;
    Check(second.GetTree().SequenceEqual(tree) && second.Target?.Id == intruder.Id);
    using var host = Play(scene);
    using var other = Play(duplicate);
    host.Tick(Step);
    Check(agent.State == AgentState.Patrol && agent.Trace[9] == BehaviorStatus.Running && agent.Trace[0] == BehaviorStatus.Running);
    intruder.Transform.Position = new(0, 0.9f, -5);
    host.Tick(Step);
    Check(agent.CanSeeTarget && agent.Trace[5] == BehaviorStatus.Running && agent.Trace[6] == null && agent.State == AgentState.Idle);
    intruder.Transform.Position = new(0, 0.9f, -1);
    host.Tick(Step);
    Check(agent.State == AgentState.Flee && agent.Trace[3] == BehaviorStatus.Success && agent.Trace[4] == null);
    intruder.Transform.Position = new(0, 0.9f, -5);
    host.Tick(Step);
    host.Tick(Step);
    Check(agent.State == AgentState.Idle && agent.Trace[5] == BehaviorStatus.Running);
    host.Tick(Step);
    Check(agent.State == AgentState.Chase && agent.Trace[6] == BehaviorStatus.Success);
    intruder.Active = false;
    host.Tick(Step);
    Check(agent.State == AgentState.Search && agent.Trace[7] == BehaviorStatus.Success);
    for (int i = 0; i < 8; i++) host.Tick(Step);
    Check(agent.State == AgentState.Patrol && agent.Trace[8] == null && agent.Trace[9] == BehaviorStatus.Running);
    other.Tick(Step);
    Check(!second.CanSeeTarget && second.State == AgentState.Patrol);
    agent.SetTree(new(AgentTask.Sequence, 0), new(AgentTask.MoveHome, 1), new(AgentTask.Idle, 1));
    host.Tick(Step);
    Check(agent.State == AgentState.Idle && agent.Trace[2] == BehaviorStatus.Success);
    agent.SetTree(BehaviorStep.Default());
    for (int i = 0; i < 300; i++)
    {
        intruder.Active = i % 4 < 2;
        host.Tick(Step);
        Check(agent.State == (intruder.Active ? AgentState.Chase : AgentState.Search));
        Check((agent.Trace[1] == BehaviorStatus.Success) == intruder.Active && agent.Trace[3] == null);
    }
    Reject<InvalidDataException>(() => agent.SetTree(new BehaviorStep(AgentTask.Wait, 0, 1)));
    Reject<InvalidDataException>(() => agent.SetTree(new(AgentTask.Sequence, 0), new(AgentTask.Wait, 2)));
    Reject<InvalidDataException>(() => agent.SetTree(new(AgentTask.Sequence, 0), new(AgentTask.Wait, 1, double.NaN)));
    Reject<InvalidDataException>(() => agent.SetTree(new(AgentTask.Sequence, 0), new(AgentTask.Flee, 1, 0)));
    Reject<InvalidDataException>(() => agent.SetTree(new(AgentTask.Sequence, 0), new(AgentTask.Selector, 1)));
    Reject<InvalidDataException>(() => agent.SetTree(new(AgentTask.Selector, 0), new((AgentTask)999, 1)));
    Reject<InvalidDataException>(() => agent.SetTree(Enumerable.Repeat(new BehaviorStep(AgentTask.Idle, 1), 129).ToArray()));
    Reject<InvalidDataException>(() => agent.SetTree(Enumerable.Range(0, 10)
        .Select(i => new BehaviorStep(i == 9 ? AgentTask.Idle : AgentTask.Sequence, i)).ToArray()));
    Check(agent.GetTree().SequenceEqual(BehaviorStep.Default()));
    agent.SetTree();
    host.Tick(Step);
    Check(agent.StepCount == 0 && agent.Trace.IsEmpty && agent.State == AgentState.Search);
});

Measure("Behavior priority, interruptible wait, hearing and visual memory", () =>
{
    using var scene = new SceneWorld();
    Floor(scene);
    scene.Add<NavigationGrid>(scene.Create("Navigation"));
    var npc = scene.Create("Guard");
    npc.Transform.Position = new(0, 0.9f, 0);
    var motor = scene.Add<CharacterMotor>(npc);
    motor.PlayerInput = false;
    motor.Speed = 0;
    var guard = scene.Add<NavigationAgent>(npc);
    guard.Destination = new(4, 0.9f, 0);
    guard.Target = scene.Create("Intruder");
    guard.Target.Transform.Position = new(0, 0.9f, 4);
    guard.SightDegrees = 90;
    guard.MemorySeconds = 0.5f;
    using var host = Play(scene);
    host.Tick(Step);
    Check(guard.State == AgentState.Patrol && !guard.CanSeeTarget);
    Check(!guard.Hear(guard.Target.World.Translation, 2) && guard.Hear(guard.Target.World.Translation, 5));
    host.Tick(Step);
    Check(guard.State == AgentState.Search && guard.LastStimulus.Z == 4);
    guard.Target.Transform.Position = new(0, 0.9f, -3);
    host.Tick(Step);
    Check(guard.State == AgentState.Chase && guard.CanSeeTarget && !guard.Hear(default, 10));
    guard.Target.Transform.Position = new(0, 0.9f, 4);
    host.Tick(Step);
    Check(guard.State == AgentState.Search && guard.LastStimulus.Z == -3);
    for (int i = 0; i < 32; i++) host.Tick(Step);
    Check(guard.State == AgentState.Patrol);
    bool danger = false;
    int tasks = 0;
    guard.Planner = Behavior<NavigationAgent>.Selector(
        Behavior<NavigationAgent>.Check(_ => danger),
        Behavior<NavigationAgent>.Sequence(
            Behavior<NavigationAgent>.Wait(Step * 3),
            Behavior<NavigationAgent>.Action((n, _) =>
            {
                tasks++;
                n.Navigate(new(3, 0.9f, 0));
                return BehaviorStatus.Success;
            })));
    host.Tick(Step);
    host.Tick(Step);
    danger = true;
    host.Tick(Step);
    danger = false;
    host.Tick(Step);
    host.Tick(Step);
    Check(tasks == 0 && guard.State == AgentState.Idle);
    host.Tick(Step);
    Check(tasks == 1 && guard.State == AgentState.Patrol);
    var timer = Behavior<int>.Wait(1);
    var gated = Behavior<int>.While(i => i > 0, timer);
    Check(gated.Tick(1, 0.6) == BehaviorStatus.Running && gated.Tick(0, 0.5) == BehaviorStatus.Failure);
    Check(gated.Tick(1, 0.6) == BehaviorStatus.Running && gated.Tick(1, 0.4) == BehaviorStatus.Success);
    Reject<ArgumentException>(() => Behavior<int>.Sequence(timer, timer));
    Reject<ArgumentOutOfRangeException>(() => timer.Tick(0, double.NaN));
});

Measure("Triangle and convex mesh cooking, shared revisions and removal", () =>
{
    var data = new Dictionary<Guid, byte[]>();
    Guid Mesh(Vector3[] points, uint[] indices)
    {
        Guid id = Guid.NewGuid();
        data[id] = new MeshData(points.Select(p => new Vertex(p, Vector3.UnitY, default)).ToArray(), indices).Encode();
        return id;
    }
    var floor = Mesh([new(-2,0,-2), new(-2,0,2), new(2,0,-2), new(2,0,2)], [0,1,2,1,3,2]);
    var raised = Mesh([new(-2,1,-2), new(-2,1,2), new(2,1,-2), new(2,1,2)], [0,1,2,1,3,2]);
    var hull = Mesh([new(-0.5f,-0.5f,-0.5f), new(0,0.5f,0), new(0.5f,-0.5f,-0.5f), new(0,-0.5f,0.5f)],
        [0,1,2,2,1,3,3,1,0,0,2,3]);
    var records = data.Select(pair => new AssetRecord(pair.Key, $"{pair.Key}.mesh", AssetKind.Model, new('0',64),
        new('1',64), pair.Value.Length, [], AssetStorage.Imported)).ToArray();
    var store = new MeshStore(data);
    using var assets = new AssetManager(new AssetCatalog(new(1, records)), store);
    using var world = new SceneWorld();
    var a = Shape(world, default, ColliderShape.TriangleMesh, false);
    var filter = world.Add<MeshFilter>(a);
    filter.Shape = Primitive.Imported;
    filter.Mesh = floor;
    a.Transform.Scale = new(2,1,1);
    var b = Shape(world, new(0,0,-5), ColliderShape.TriangleMesh, false);
    b.Get<Collider>()!.Mesh = floor;
    var actor = Shape(world, new(0,2,0), ColliderShape.ConvexHull);
    actor.Get<Collider>()!.Mesh = hull;
    actor.Get<Collider>()!.Layer = 1;
    var surface = world.Add<NavigationGrid>(world.Create("Mesh navigation"));
    surface.Mode = NavigationMode.Polygons;
    using var host = new EngineHost();
    host.Add(new SceneSimulation(world, assets));
    host.Start();
    Check(world.Physics.CollisionMeshCount == 2 && store.Opened == 2 && assets.ResidentBytes == 0);
    var dynamicHull = actor.Get<RigidBody>()!;
    Check(Vector3.Distance(dynamicHull.CenterOfMass, new(0, 1.75f, -0.125f)) < 0.005f);
    dynamicHull.AddImpulseAt(-Vector3.UnitY, dynamicHull.CenterOfMass);
    host.Tick(Step);
    Check(dynamicHull.AngularVelocity.Length() < 0.0001f);
    Check(world.Physics.Raycast(new(3,1,0), -Vector3.UnitY, 3, out var hit) && hit.Collider.Node == a);
    Check(!world.Physics.Raycast(new(4.1f,1,0), -Vector3.UnitY, 3, out _));
    for (int i = 0; i < 240; i++) host.Tick(Step);
    Check(actor.Transform.Position.Y is > 0.1f and < 0.6f);
    Check(world.Physics.Overlap(QueryShape.Sphere(0.5f), actor.World.Translation).ToArray().Any(h => h.Collider.Node == actor));
    surface.BakeChanges();
    Check(surface.LastSampled is > 0 and < 120);
    int occupied = surface.Walkable;
    surface.Bake();
    Check(surface.Walkable == occupied);
    world.Delete(b);
    host.Tick(Step);
    surface.BakeChanges();
    Check(surface.Walkable < occupied && surface.LastSampled < 300);
    Check(world.Physics.CollisionMeshCount == 2 && store.Opened == 2);
    world.Delete(actor);
    host.Tick(Step);
    Check(world.Physics.CollisionMeshCount == 1);
    filter.Mesh = raised;
    host.Tick(Step);
    Check(world.Physics.Raycast(new(0, 2, 0), -Vector3.UnitY, 3, out var moved) && Math.Abs(moved.Distance - 1) < 0.001f);
    a.Get<Collider>()!.Mesh = floor;
    host.Tick(Step);
    Check(world.Physics.Raycast(new(0, 2, 0), -Vector3.UnitY, 3, out moved) && Math.Abs(moved.Distance - 2) < 0.001f);
    Check(world.Physics.CollisionMeshCount == 1 && store.Opened == 4);
    world.Delete(a);
    host.Tick(Step);
    Check(world.Physics.CollisionMeshCount == 0 && !world.Physics.Loaded);
    surface.BakeChanges();
    Check(surface.Walkable == 0 && surface.PolygonCount == 0);
    using var invalid = new SceneWorld();
    Shape(invalid, default, ColliderShape.TriangleMesh).Get<Collider>()!.Mesh = floor;
    Reject<InvalidDataException>(() => Play(invalid));
    Check(!invalid.Physics.Loaded);
});

Measure("Vehicle suspension, steering, braking and airborne wheels", () =>
{
    using var scene = new SceneWorld();
    var floor = Floor(scene);
    floor.Size = new(200, 1, 200);
    var car = Shape(scene, new(0, 1.2f, 0));
    car.Get<Collider>()!.Size = new(1.8f, 0.55f, 3.6f);
    var rigid = car.Get<RigidBody>()!;
    rigid.Mass = 1200;
    var driver = scene.Add<Vehicle>(car);
    var front = scene.Create("Front left", car);
    scene.Add<VehicleWheel>(front);
    using var host = Play(scene);
    host.Tick(Step);
    Check(driver.GroundedWheels == 0);
    for (int i = 0; i < 180; i++) host.Tick(Step);
    Check(driver.GroundedWheels == 4);
    Check(Math.Abs(car.Transform.Position.Y - (driver.RestLength + driver.Radius - rigid.Mass * 9.81f / (4 * driver.Spring))) < 0.02f);
    Check(front.World.Translation.X < 0 && front.World.Translation.Z < 0);
    scene.Input.Set("Key.W", 1);
    for (int i = 0; i < 80; i++) host.Tick(Step);
    Check(driver.Speed > 5 && car.Transform.Position.Z < -3);
    scene.Input.Set("Key.D", 0.45f);
    for (int i = 0; i < 45; i++) host.Tick(Step);
    Check(car.Transform.Position.X > 0.3f && rigid.AngularVelocity.Y < -0.1f);
    scene.Input.Reset();
    scene.Input.Set("Key.Space", 1);
    for (int i = 0; i < 140; i++) host.Tick(Step);
    Check(Math.Abs(driver.Speed) < 0.1f && driver.GroundedWheels == 4);
    Reject<ArgumentOutOfRangeException>(() => rigid.AddForceAt(Vector3.UnitX, new(float.NaN)));
    rigid.AddImpulseAt(Vector3.UnitY * 1000, car.World.Translation + Vector3.UnitX);
    host.Tick(Step);
    Check(Math.Abs(rigid.AngularVelocity.Z) > 0.1f);
});

Measure("Deterministic bounded particles, collision layers and restart", () =>
{
    using var scene = new SceneWorld();
    Floor(scene).Layer = 3;
    var effects = scene.Create("Sparks");
    effects.Transform.Position = new(0, 0.1f, 0);
    var sparks = scene.Add<ParticleEmitter>(effects);
    sparks.Capacity = 11;
    sparks.Burst = 4;
    sparks.Rate = 0;
    sparks.Lifetime = 0.3f;
    sparks.LaunchVelocity = new(0, -4, 0);
    sparks.Spread = 0;
    sparks.Acceleration = new(0, -3, 0);
    sparks.CollisionLayers = 1 << 3;
    using var host = Play(scene);
    Check(sparks.Live.Length == 4);
    var first = sparks.Live[0];
    sparks.Emit(int.MaxValue);
    Check(sparks.Live.Length == 11 && sparks.Live[0].Angle == first.Angle);
    Reject<ArgumentOutOfRangeException>(() => sparks.Emit(-1));
    host.Tick(Step);
    Check(sparks.Live[0].Velocity.Y < -4 && sparks.Live[0].Position.Y > 0);
    host.Tick(Step);
    Check(sparks.Live[0].Velocity.Y > 1 && sparks.Live[0].Position.Y > 0);
    for (int i = 0; i < 20; i++) host.Tick(Step);
    Check(sparks.Live.Length == 0);
    effects.Active = false;
    host.Tick(0);
    sparks.Emit(1);
    Check(sparks.Live.Length == 0);
    sparks.CollisionLayers = 1;
    effects.Active = true;
    host.Tick(0);
    Check(sparks.Live.Length == 4 && sparks.Live[0].Angle == first.Angle && sparks.Live[0].Lifetime == first.Lifetime);
    sparks.Rate = 30;
    host.Tick(Step);
    host.Tick(Step);
    Check(sparks.Live.Length == 5 && sparks.Live[0].Position.Y < 0);
    host.Dispose();
    Check(sparks.Live.Length == 0);
    sparks.Capacity = 65537;
    Reject<InvalidDataException>(() => Play(scene));
});

Measure("Auto-discovered gameplay scripts, collision camera and late update", () =>
{
    using var scene = new SceneWorld();
    var target = Shape(scene, default, movable: false);
    var wall = Shape(scene, new(0, 0, 2), movable: false);
    wall.Get<Collider>()!.Size = new(3, 3, 0.2f);
    var camera = scene.Create("View");
    scene.Settings.MainCamera = scene.Add<Camera>(camera);
    var entry = scene.Schema.Scripts.Single(x => x.Type == typeof(OrbitCamera));
    Check(!entry.AttachedTo(camera));
    var rig = (OrbitCamera)entry.Attach(camera);
    rig.Elevation = 0;
    rig.Offset = default;
    rig.Target = target;
    Check(entry.AttachedTo(camera));
    Reject<InvalidOperationException>(() => entry.Attach(camera));
    using var copy = SceneWorld.Deserialize(scene.Serialize());
    Check(copy.Settings.MainCamera!.Node.Get<OrbitCamera>()!.Target == copy.Find<GameObject>(target.Id));
    using var host = Play(scene);
    host.Tick(Step);
    Check(rig.ActualDistance is > 1.69f and < 1.71f && camera.World.Translation.Z == rig.ActualDistance);
    scene.Delete(wall);
    host.Tick(Step);
    Check(rig.ActualDistance is > 1.71f and < 5 && rig.Target == target);
    rig.FollowSeconds = 0;
    target.Transform.Position = new(3, 4, 5);
    scene.Input.Set("Pad.RightX", 1);
    host.Tick(Step);
    Check(rig.Azimuth < 0 && Math.Abs(Vector3.Distance(camera.World.Translation, target.World.Translation) - 5) < 0.001);
    scene.Delete(target);
    Check(rig.Target == null);
    host.Tick(Step);
    _ = scene.Serialize();
});

Measure("Contact impulses, breakable cells, expiry and repair", () =>
{
    using var scene = new SceneWorld();
    var ground = Floor(scene);
    var block = Shape(scene, new(0, 2, 0));
    var body = block.Get<RigidBody>()!;
    body.Mass = 2;
    var collider = block.Get<Collider>()!;
    var material = scene.CreateMaterial("Porcelain");
    scene.Add<MeshFilter>(block);
    var renderer = scene.Add<MeshRenderer>(block);
    renderer.Material = material;
    var fracture = scene.Add<Breakable>(block);
    fracture.Columns = 3;
    fracture.Rows = fracture.Layers = 2;
    fracture.DebrisSeconds = 0.5f;
    var up = Vector3.Zero;
    var down = Vector3.Zero;
    collider.Entered += c => up = c.Impulse;
    ground.Entered += c => { if (c.Other == collider) down = c.Impulse; };
    using var host = Play(scene);
    for (int i = 0; i < 100 && !fracture.Broken; i++) host.Tick(Step);
    Console.WriteLine($"[Impact] impulse {up} N·s, reaction {down} N·s");
    Check(up.Y is > 9 and < 13 && up + down == default);
    Check(fracture.Broken && !collider.Enabled && !renderer.Enabled && fracture.Debris is { IsAlive: true });
    var fragments = scene.Nodes.Where(n => n.Parent == fracture.Debris).ToArray();
    Check(fragments.Length == 12 && fragments.All(n => n.Get<MeshRenderer>()!.Material == material));
    Check(Math.Abs(fragments.Sum(n => n.Get<RigidBody>()!.Mass) - 2) < 0.0001);
    fracture.Fracture();
    host.Tick(Step);
    Check(scene.Physics.ActorCount == 13);
    using (var load = SceneWorld.Deserialize(scene.Serialize()))
    using (var replay = Play(load))
    {
        var restored = load.Find<Breakable>(fracture.Id)!;
        Check(restored.Broken && restored.Debris?.Id == fracture.Debris?.Id && load.Physics.ActorCount == 13);
        restored.Repair();
        replay.Tick(Step);
        Check(load.Nodes.Count == 2 && !restored.Broken && restored.Node.Get<MeshRenderer>()!.Enabled);
    }
    for (int i = 0; i < 32; i++) host.Tick(Step);
    Check(fracture.Broken && fracture.Debris == null && scene.Physics.ActorCount == 1 && scene.Nodes.Count == 2);
    fracture.Threshold = 1000;
    fracture.Repair();
    block.Transform.Position = new(0, 2, 0);
    for (int i = 0; i < 90; i++) host.Tick(Step);
    Check(!fracture.Broken && renderer.Enabled && collider.Enabled && scene.Physics.ActorCount == 2);
    fracture.Fracture(new(0, 10, 0));
    Check(scene.Nodes.Where(n => n.Parent == fracture.Debris).All(n => n.Get<RigidBody>()!.LinearVelocity.Y > 3));
    scene.Delete(block);
    host.Tick(Step);
    Check(scene.Nodes.Count == 1 && scene.Physics.ActorCount == 1);
    var invalid = scene.Add<Breakable>(ground.Node);
    invalid.Rows = invalid.Columns = invalid.Layers = 8;
    Reject<InvalidDataException>(() => host.Tick(Step));
});

Measure("Cloth suspension, wind, pinning, collisions and reset", () =>
{
    using var scene = new SceneWorld();
    var floor = Floor(scene);
    floor.Layer = 3;
    var fabric = scene.CreateMesh(Primitive.Quad);
    var filter = fabric.Get<MeshFilter>()!;
    fabric.Transform.Position = new(0, 2, 0);
    fabric.Transform.Scale = new(3, 2, 1);
    var cloth = scene.Add<Cloth>(fabric);
    cloth.Columns = 12;
    cloth.Rows = 8;
    cloth.Wind = new(0, 0, 8);
    using (var host = Play(scene))
    {
        Check(filter.Deformed is { Vertices.Length: 117, Indices.Length: 576 });
        var top = cloth.Positions[0];
        for (int i = 0; i < 120; i++) host.Tick(Step);
        Check(cloth.Positions[0] == top && top == new Vector3(-1.5f, 3, 0));
        Check(cloth.Positions[^1].Z > 0.4f && cloth.Positions[^1].Y > 1);
        Check(filter.Deformed!.Vertices.All(v => Math.Abs(v.Normal.LengthSquared() - 1) < 0.001f));
        for (int i = 1; i < cloth.Positions.Length; i++)
            if (i % 13 != 0) Check(Vector3.Distance(cloth.Positions[i], cloth.Positions[i - 1]) < 0.28f);
        fabric.Transform.Position += Vector3.UnitX;
        host.Tick(Step);
        Check(cloth.Positions[0] == top + Vector3.UnitX);
        cloth.Pins = ClothPins.Free;
        cloth.Wind = default;
        cloth.CollisionLayers = 1 << 3;
        for (int i = 0; i < 150; i++) host.Tick(Step);
        float lowest = cloth.Positions.ToArray().Min(p => p.Y);
        Check(lowest is >= 0.019f and < 0.03f);
        cloth.CollisionLayers = 1;
        for (int i = 0; i < 40; i++) host.Tick(Step);
        Check(cloth.Positions.ToArray().Min(p => p.Y) < -0.1f);
        cloth.Enabled = false;
        host.Tick(Step);
        Check(filter.Deformed == null && cloth.Positions.IsEmpty);
        cloth.Columns = 4;
        cloth.Rows = 4;
        cloth.Pins = ClothPins.Left;
        cloth.Enabled = true;
        host.Tick(Step);
        Check(cloth.Positions.Length == 25 && cloth.Positions[0] == top + Vector3.UnitX);
        cloth.Pins = ClothPins.Corners;
        cloth.Reset();
        Check(cloth.Positions[24].Y == 1);
    }
    Check(filter.Deformed == null);
    cloth.Columns = 49;
    Reject<InvalidDataException>(() => Play(scene));
});

internal sealed class MeshStore(Dictionary<Guid, byte[]> data) : IAssetStore
{
    public int Opened;
    public Stream OpenRead(AssetRecord record) { Opened++; return new MemoryStream(data[record.Id], writable: false); }
}

[EngineType("Kick")]
public sealed class Kick : ScriptComponent
{
    public int Tick;
    public bool Moved;
    private Vector3 _start;
    public override void FixedUpdate(in FrameTime time)
    {
        if (++Tick != 1) return;
        _start = Node.World.Translation;
        Node.Get<RigidBody>()!.AddImpulse(Vector3.UnitZ * 2);
    }

    public override void Update(in FrameTime time)
    {
        if (Tick == 1) Moved = Node.World.Translation.Z > _start.Z;
    }
}
