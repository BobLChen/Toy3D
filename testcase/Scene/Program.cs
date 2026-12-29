using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Toy3D.Core;
using Toy3D.Core.Reflection;
using Toy3D.Scenes;
using static Tests;

using var temp = new TestDirectory();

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

[EngineType("Counter")]
public sealed class Counter : ScriptComponent
{
    public int Starts, Updates, Fixed, Stops;
    public override void Start() => Starts++;
    public override void FixedUpdate(in FrameTime time) => Fixed++;
    public override void Update(in FrameTime time) => Updates++;
    public override void Stop() => Stops++;
}
