using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Toy3D.Core;
using Toy3D.Core.Reflection;
using Toy3D.Scenes;
using static Tests;

using var temp = new TestDirectory();

if (args is [] or ["--history"]) Measure("Bounded edit history and restoration", () => HistoryCases.Run(args.Length != 0));
if (args is ["--history"]) return;
if (args is [] or ["--scripts"]) Measure("Script discovery, activation and callback mutations", ScriptCases.Run);
if (args is ["--scripts"]) return;
if (args is [] or ["--hierarchy"]) Measure("Hierarchy edits, ordering and detached subtrees", HierarchyCases.Run);
if (args is ["--hierarchy"]) return;
if (args is [] or ["--transforms"]) Measure("World matrix propagation and hierarchy edits", TransformCases.Run);
if (args is ["--transforms"]) return;
if (args is [] or ["--bindings"]) Measure("Timeline membership, order and rebinding", TimelineCases.Bindings);
if (args is ["--bindings"]) return;
if (args is [] or ["--retime"]) Measure("Timeline track edits and sparse channel relocation", RetimingCases.Run);
if (args is ["--retime"]) return;
if (args is [] or ["--curves"]) Measure("Bezier easing, retiming, channels and round trip", TimelineCases.Curves);
if (args is [] or ["--curves"]) Measure("Independent scalar keys, quaternion timing and sparse overrides", TimelineCases.Channels);
if (args is [] or ["--particles"]) Measure("Particle graphs, deterministic simulation, limits and storage", ParticleGraphCases.Run);
if (args is [] or ["--body"]) Measure("Multi-goal body IK, bounds and restoration", BodyIKCases.Run);
if (args is [] or ["--foot"]) Measure("Foot IK, platform locks, slopes and release", FootCases.Run);
if (args is [] or ["--snapshots"]) Measure("Multi-client snapshots and per-player acknowledgements", SnapshotCases.Run);
if (args is ["--snapshots"]) return;
if (args is [] or ["--secure"]) Measure("TLS invitations, certificate trust, slot admission and reconnect", SecureSessionCases.Run);
if (args is [] or ["--rooms"]) Measure("Private room relay, isolation, admission and recovery", RoomCases.Run);
if (args is [] or ["--match"]) Measure("Account registration, matching, simulation and recovery", MatchCases.Run);
if (args is [] or ["--rollback"]) Measure("Delayed input, whole-world rollback and authoritative snapshots", RollbackCases.Run);
if (args is ["--rollback" or "--match" or "--rooms" or "--particles" or "--body" or "--foot" or "--curves" or "--secure"]) return;

Measure("Camera cut scheduling, references and restoration", TimelineCases.Cuts);
Measure("Timeline editing, camera, light, looping and restore", TimelineCases.Run);

Measure("Hierarchy and components", () =>
{
    using var scene = new SceneWorld();
    using var other = new SceneWorld();
    var parent = scene.Create("A");
    var node = scene.Create("B", parent);
    var child = scene.Create("C", node);
    parent.Transform.Position = new(1, 2, 3);
    parent.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2);
    node.Transform.Position = new(1, 0, 0);
    child.Transform.Position = new(0, 2, 0);
    var start = child.World;
    Check(Vector3.Distance(start.Translation, new(1, 4, 2)) < 0.0001f);
    scene.Reparent(node, null);
    Check(Vector3.Distance(start.Translation, child.World.Translation) < 0.0001f);
    scene.Reparent(node, parent);
    Check(Vector3.Distance(node.Transform.Position, Vector3.UnitX) < 0.0001f);
    scene.SetWorld(child, Matrix4x4.CreateTranslation(3, 4, 5));
    Check(Vector3.Distance(child.World.Translation, new(3, 4, 5)) < 0.0001f);
    parent.Active = false;
    Check(!child.ActiveInHierarchy);
    Reject<InvalidOperationException>(() => scene.Reparent(parent, child));
    Reject<InvalidOperationException>(() => scene.Reparent(node, node));
    Reject<ArgumentException>(() => scene.Reparent(node, other.Create("Other")));
    Reject<ArgumentException>(() => other.Delete(child));
    Reject<InvalidOperationException>(() => scene.Add<Transform>(child));
    Reject<InvalidOperationException>(() => scene.Remove(parent.Transform));
    var camera = scene.Settings.MainCamera = scene.Add<Camera>(parent);
    scene.Remove(camera);
    Check(!camera.IsAlive && scene.Settings.MainCamera == null);
    var deepest = child;
    for (int i = 3; i < 128; i++) deepest = scene.Create(i.ToString(), deepest);
    Reject<InvalidOperationException>(() => scene.Create("Overflow", deepest));
    Reject<InvalidOperationException>(() => scene.Reparent(node, scene.Create("D", parent)));
    scene.Delete(parent);
    Check(!node.IsAlive && !child.Transform.IsAlive && !deepest.IsAlive && scene.Nodes.Count == 0);
});

Measure("Copy, save and prefab identity", () =>
{
    using var scene = SceneWorld.Demo();
    var root = scene.Create("Group");
    var mat = scene.CreateMaterial("Alloy");
    mat.Texture = Guid.NewGuid();
    mat.Keywords = ["UNLIT"];
    var a = scene.CreateMesh(Primitive.Cube, mat, root);
    var b = scene.CreateMesh(Primitive.Plane, mat, a);
    a.Get<MeshRenderer>()!.TintOverride = Vector4.UnitX;
    b.Get<MeshRenderer>()!.TextureOverride = Guid.Empty;
    var clone = scene.Duplicate(a);
    var leaf = scene.Nodes.Single(n => n.Parent == clone);
    Check(clone.Id != a.Id && clone.Parent == root && leaf.Id != b.Id);
    Check(leaf.Get<MeshRenderer>()!.Material == mat && clone.Get<MeshRenderer>()!.TintOverride == Vector4.UnitX);
    Reject<InvalidOperationException>(() => scene.DeleteMaterial(mat));
    var prefab = Path.Combine(temp.Root, "asset.prefab");
    scene.SavePrefab(a, prefab);
    var first = scene.Instantiate(prefab, root);
    var second = scene.Instantiate(prefab);
    var sub = scene.Nodes.Single(n => n.Parent == first);
    var cloned = first.Get<MeshRenderer>()!.Material!;
    Check(first.Parent == root && second.Parent == null && first.Id != second.Id);
    Check(cloned != mat && cloned == sub.Get<MeshRenderer>()!.Material);
    Check(cloned != second.Get<MeshRenderer>()!.Material);
    Check(cloned.Keywords.SequenceEqual(mat.Keywords) && cloned.Keywords != mat.Keywords);
    Check(cloned.Texture == mat.Texture && sub.Get<MeshRenderer>()!.TextureOverride == Guid.Empty);
    var file = Path.Combine(temp.Root, "scene.toy3d");
    scene.Save(file);
    Reject<InvalidDataException>(() => scene.Instantiate(file));
    using var restored = SceneWorld.Load(file);
    Check(restored.Serialize().SequenceEqual(scene.Serialize()));
    Check(restored.Settings.MainCamera!.Node == restored.Find<GameObject>(scene.Settings.MainCamera!.Node.Id));
    foreach (var node in restored.Nodes)
    {
        Check(node.Components.All(p => p.Node == node));
        Check(node.Transform == node.Get<Transform>());
    }
    var graph = JsonNode.Parse(scene.Serialize())!["objects"]!.AsArray();
    var record = graph.Single(n => n!["id"]!.GetValue<Guid>() == root.Id)!;
    record["data"]!["Parent"] = b.Id;
    Reject<InvalidDataException>(() => SceneWorld.Deserialize(JsonSerializer.SerializeToUtf8Bytes(graph.Root)));
    record["data"]!["Parent"] = null;
    graph.Remove(graph.Single(n => n!["id"]!.GetValue<Guid>() == root.Transform.Id));
    Reject<InvalidDataException>(() => SceneWorld.Deserialize(JsonSerializer.SerializeToUtf8Bytes(graph.Root)));
});

Measure("Transactions and isolated play", () =>
{
    using var doc = new SceneDocument(SceneWorld.Demo());
    Guid id = doc.World.Nodes.Single(n => n.Get<Spin>() != null).Id;
    doc.Select([id, id, Guid.NewGuid()]);
    Check(doc.Selection.Count == 1);
    var before = doc.World.Serialize();
    doc.BeginEdit();
    for (int i = 0; i < 100; i++) doc.Selected.Single().Transform.Position = new(i);
    doc.EndEdit();
    doc.Undo();
    Check(doc.World.Serialize().SequenceEqual(before) && !doc.CanUndo && doc.CanRedo);
    doc.Redo();
    Check(doc.Selected.Single().Transform.Position == new Vector3(99));
    Reject<ArgumentException>(() => doc.Edit(world => world.Find<GameObject>(id)!.Transform.Scale = Vector3.Zero));
    Check(doc.Selected.Single().Transform.Scale.X > 0);
    doc.Undo();
    doc.Edit(w => w.Delete(w.Find<GameObject>(id)!));
    Check(doc.Selection.Count == 0 && !doc.CanRedo);
    doc.Undo();
    Check(doc.Selected.Single().Id == id);
    doc.Play();
    Reject<InvalidOperationException>(() => doc.Edit(w => w.Create("No")));
    var cube = doc.Selected.Single();
    Check(cube != doc.EditWorld.Find<GameObject>(id));
    doc.Tick(0.1);
    var pose = cube.Transform.Rotation;
    Check(pose != Quaternion.Identity);
    doc.Paused = true;
    doc.Tick(1);
    Check(cube.Transform.Rotation == pose);
    doc.Step();
    Check(cube.Transform.Rotation != pose);
    doc.Select([]);
    doc.Stop();
    Check(!cube.IsAlive && doc.Selected.Single().Id == id && doc.World.Serialize().SequenceEqual(before));
});

Measure("Script lifecycle, activation and fixed steps", () =>
{
    var schema = new SceneSchema();
    schema.Types.Register<Counter>();
    using var scene = new SceneWorld(schema);
    var root = scene.Create("Parent");
    var node = scene.Create("Child", root);
    var counter = scene.Add<Counter>(node);
    using var host = new EngineHost();
    host.Add(new SceneSimulation(scene));
    host.Start();
    host.Tick(1.0 / 30);
    Check(counter is { Starts: 1, Updates: 1, Fixed: 2 });
    root.Active = false;
    host.Tick(1);
    Check(counter is { Stops: 1, Updates: 1, Fixed: 2 });
    root.Active = true;
    host.Tick(0);
    Check(counter is { Starts: 2, Updates: 2 });
    scene.Remove(counter);
    var added = scene.Add<Counter>(node);
    for (int i = 0; i < 10000; i++) host.Tick(1.0 / 60);
    Check(counter.Stops == 2 && added is { Starts: 1, Updates: 10000, Fixed: 10000 });
    host.Dispose();
    Check(added.Stops == 1);
});

Measure("Two-bone IK, bend plane, reach limits and lifecycle", () =>
{
    using var scene = new SceneWorld();
    var root = scene.Create("Shoulder");
    var middle = scene.Create("Elbow", root);
    var tip = scene.Create("Hand", middle);
    middle.Transform.Position = tip.Transform.Position = Vector3.UnitX;
    var target = scene.Create("Goal");
    var pole = scene.Create("Hint");
    target.Transform.Position = new(1, 0, 0);
    target.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.9f);
    pole.Transform.Position = Vector3.UnitY;
    var ik = scene.Add<TwoBoneIK>(tip);
    ik.Target = target;
    ik.Pole = pole;
    ik.RotationWeight = 1;
    using var restored = SceneWorld.Deserialize(scene.Serialize());
    Check(restored.Find<TwoBoneIK>(ik.Id)!.Pole!.Id == pole.Id);
    using var engine = new EngineHost();
    engine.Add(new SceneSimulation(scene));
    engine.Start();
    engine.Tick(0);
    Check(Vector3.Distance(tip.World.Translation, target.Transform.Position) < 1e-5f);
    Check(Math.Abs(middle.World.Translation.Y - MathF.Sqrt(0.75f)) < 1e-5f);
    Check(Math.Abs(Quaternion.Dot(Quaternion.CreateFromRotationMatrix(tip.World), target.Transform.Rotation)) > 0.9999f);
    pole.Transform.Position = -Vector3.UnitY;
    engine.Tick(0);
    Check(middle.World.Translation.Y < -0.8f);
    ik.Weight = 0.5f;
    engine.Tick(0);
    var partial = tip.World.Translation;
    for (int i = 0; i < 20; i++) engine.Tick(0.016);
    Check(partial == tip.World.Translation && partial.X is > 1 and < 2);
    ik.Weight = 1;
    target.Transform.Position = new(-5, 0, 0);
    engine.Tick(0);
    Check(Vector3.Distance(tip.World.Translation, -2 * Vector3.UnitX) < 1e-4f);
    target.Transform.Position = default;
    engine.Tick(0);
    Check(tip.World.Translation.Length() < 0.001f);
    scene.Delete(target);
    scene.Delete(pole);
    engine.Tick(0);
    Check(ik.Target == null && ik.Pole == null && tip.World.Translation == 2 * Vector3.UnitX);
});

Measure("Authoritative loopback multiplayer, slots and reconnect", () =>
{
    using var server = new SceneWorld();
    server.Settings.Gravity = default;
    var objects = new List<Guid>();
    for (int i = 1; i <= 2; i++)
    {
        var player = server.Create($"Player {i}");
        server.Add<CharacterMotor>(player).Layers = 0;
        server.Add<RigidBody>(player).IsKinematic = true;
        server.Add<Collider>(player);
        var emitter = server.Add<ParticleEmitter>(player);
        emitter.Rate = 0;
        emitter.Lifetime = 5;
        server.Add<NetworkTransform>(player).PlayerSlot = i;
        objects.Add(player.Id);
    }
    var pickup = server.Create("Signal");
    pickup.Transform.Position = new(4, 0, 0);
    server.Add<Collider>(pickup).IsTrigger = true;
    server.Add<Collectible>(pickup);
    server.Add<NetworkTransform>(pickup);
    var scene = server.Serialize();
    using var listener = Multiplayer.Host(server, new(System.Net.IPAddress.Loopback, 0));
    using var host = new EngineHost();
    host.Add(new SceneSimulation(server, network: listener));
    host.Start();
    using var first = SceneWorld.Deserialize(scene);
    using var second = SceneWorld.Deserialize(scene);
    using var a = Multiplayer.Connect(first, listener.Endpoint);
    using var b = Multiplayer.Connect(second, listener.Endpoint);
    using var client1 = new EngineHost();
    using var client2 = new EngineHost();
    client1.Add(new SceneSimulation(first, network: a));
    client2.Add(new SceneSimulation(second, network: b));
    client1.Start();
    client2.Start();
    first.Input.Set("Key.W", 1);
    second.Input.Set("Key.D", 1);
    const double dt = 1.0 / 60;
    for (int i = 0; i < 120; i++)
    {
        client1.Tick(dt);
        client2.Tick(dt);
        host.Tick(dt);
        if (i % 4 == 0) Thread.Sleep(1);
    }
    Check(listener.Connections == 2 && a.LocalSlot == 1 && b.LocalSlot == 2);
    Check(a.Snapshots > 10 && b.Snapshots > 10 && first.Physics.Steps == 0);
    var one = server.Find<GameObject>(objects[0])!;
    var two = server.Find<GameObject>(objects[1])!;
    Check(one.Transform.Position.Z < -7 && two.Transform.Position.X > 7);
    Check(one.Transform.Position.X == 0 && two.Transform.Position.Z == 0);
    Check(Vector3.Distance(first.Find<GameObject>(two.Id)!.Transform.Position, two.Transform.Position) < 1.1f);
    foreach (var view in new[] { server, first, second })
    {
        Check(!view.Find<GameObject>(pickup.Id)!.Active);
        Check(view.Find<GameObject>(two.Id)!.Get<ParticleEmitter>()!.Live.Length == 32);
        Check(view.Find<GameObject>(one.Id)!.Get<ParticleEmitter>()!.Live.Length == 0);
    }
    client1.Dispose();
    a.Dispose();
    for (int i = 0; i < 50 && listener.Connections == 2; i++) { Thread.Sleep(1); host.Tick(dt); }
    Check(listener.Connections == 1);
    var before = one.Transform.Position;
    for (int i = 0; i < 3; i++) host.Tick(dt);
    Check(one.Transform.Position == before);
    using var replacement = SceneWorld.Deserialize(scene);
    using var connection = Multiplayer.Connect(replacement, listener.Endpoint);
    using var rejoin = new EngineHost();
    rejoin.Add(new SceneSimulation(replacement, network: connection));
    rejoin.Start();
    for (int i = 0; i < 60 && connection.LocalSlot == 0; i++) { rejoin.Tick(dt); host.Tick(dt); Thread.Sleep(1); }
    Check(connection.LocalSlot == 1 && listener.Connections == 2);
    Check(!replacement.Find<GameObject>(pickup.Id)!.Active);
    Check(replacement.Find<GameObject>(two.Id)!.Get<ParticleEmitter>()!.Live.Length == 0);
});

Measure("Client capsule prediction, jump, collision, server correction and history cap", () =>
{
    using var server = new SceneWorld();
    var floor = server.Create("Ground");
    floor.Transform.Position = new(0, -0.5f, 0);
    server.Add<Collider>(floor).Size = new(100, 1, 100);
    var wall = server.Create("Barrier");
    wall.Transform.Position = new(1.4f, 2, 0);
    server.Add<Collider>(wall).Size = new(0.2f, 5, 8);
    var player = server.Create("Runner");
    player.Transform.Position = new(0, 0.9f, 0);
    server.Add<CharacterMotor>(player);
    server.Add<RigidBody>(player).IsKinematic = true;
    server.Add<Collider>(player);
    server.Add<NetworkTransform>(player).PlayerSlot = 1;
    using var client = SceneWorld.Deserialize(server.Serialize());
    var local = client.Find<GameObject>(player.Id)!;
    using var listener = Multiplayer.Host(server, new(System.Net.IPAddress.Loopback, 0));
    using var link = Multiplayer.Connect(client, listener.Endpoint);
    using var host = new EngineHost();
    using var view = new EngineHost();
    host.Add(new SceneSimulation(server, network: listener));
    view.Add(new SceneSimulation(client, network: link));
    host.Start();
    view.Start();
    const double dt = 1.0 / 60;
    void Pump(int n)
    {
        for (int i = 0; i < n; i++) { view.Tick(dt); host.Tick(dt); if (i % 3 == 0) Thread.Sleep(1); }
    }
    Pump(21);
    Check(link.LastAcknowledged > 0 && client.Physics.Steps == 0);
    // The server is deliberately stalled. No movement can come from a returned server transform.
    client.Input.Set("Key.D", 1);
    client.Input.Set("Key.Space", 1);
    view.Tick(dt);
    client.Input.Set("Key.Space", 0);
    Check(local.Transform.Position.X > 0.05f && local.Transform.Position.Y > 0.95f && player.Transform.Position.X == 0);
    for (int i = 0; i < 24; i++) view.Tick(dt);
    Check(local.Transform.Position.X is > 0.85f and < 0.96f && local.Transform.Position.Y > 1.5f);
    Check(link.PendingCommands >= 24 && player.Transform.Position.X == 0);
    client.Input.Set("Key.D", 0);
    // More than three receive budgets of 16 commands guarantee a partial acknowledgement.
    for (int i = 0; i < 42; i++) view.Tick(dt);
    player.Transform.Position = new(-5, 0.9f, 0);
    Pump(90);
    Check(Vector3.Distance(local.Transform.Position, player.Transform.Position) < 0.02f && player.Transform.Position.X < -4.5f);
    Console.WriteLine($"[Prediction] ack {link.LastAcknowledged}, replayed {link.ReplayedCommands}, pending {link.PendingCommands}");
    Check(link.ReplayedCommands > 0);
    Check(link.PendingCommands < 8 && client.Physics.Steps == 0);
    local.Get<NetworkTransform>()!.PredictMovement = false;
    client.Input.Set("Key.W", 1);
    for (int i = 0; i < 140; i++) view.Tick(dt);
    Check(link.PendingCommands == 120 && local.Transform.Position.Z == 0);
    client.Input.Set("Key.W", 0);
    local.Get<NetworkTransform>()!.PredictMovement = true;
    Pump(75);
    Check(link.PendingCommands < 8 && Vector3.Distance(local.Transform.Position, player.Transform.Position) < 0.05f);
});

[EngineType("Counter")]
public sealed class Counter : ScriptComponent
{
    public int Starts, Updates, Fixed, Stops;
    public override void Start() => Starts++;
    public override void FixedUpdate(in FrameTime time) => Fixed++;
    public override void Update(in FrameTime time) => Updates++;
    public override void Stop() => Stops++;
}
