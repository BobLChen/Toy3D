using Toy3D.Core.Objects;
using Toy3D.Core.Reflection;
using Toy3D.Scenes;
using static Tests;

internal static class MaterialReferenceCases
{
    [EngineType("MaterialSlots")]
    private sealed class Slots : ScriptComponent
    {
        public bool FailRemoval;
        protected override void OnDestroyed()
        {
            if (FailRemoval) throw new IOException("Expected removal failure.");
        }

        [EngineProperty] public Material? Direct { get; set; }
        [EngineProperty] public EngineObject?[] Overrides { get; set; } = [];
        [EngineProperty] public List<Material> Palette { get; set; } = [];
        [EngineProperty(Transient = true)] public Material? Preview { get; set; }
    }

    internal static void Run(SceneWorld scene, Guid cube, string directory)
    {
        scene.Schema.Types.Register<Slots>();
        var root = scene.Create("Palette");
        var slots = scene.Add<Slots>(root);
        slots.Enabled = false;
        var a = scene.CreateMaterial("First");
        var b = scene.CreateMaterial("Second");
        var c = scene.CreateMaterial("Preview");
        slots.Direct = a;
        slots.Overrides = [b, root, null, a];
        slots.Palette = [a, b, a];
        slots.Preview = c;

        string path = Path.Combine(directory, "Palette.prefab");
        scene.SavePrefab(root, path);
        using (var saved = SceneWorld.Load(path, scene.Schema))
        {
            var copy = saved.Nodes.Single().Get<Slots>()!;
            Check(saved.Materials.Count() == 2 && copy.Direct?.Name == a.Name && copy.Direct != a);
            Check(copy.Overrides[1] == copy.Node && copy.Overrides[2] == null && copy.Preview == null);
            Check(copy.Palette[0] == copy.Direct && copy.Palette[2] == copy.Overrides[3]);
            Check(copy.Palette[1] == copy.Overrides[0] && copy.Palette[1].Name == b.Name);
        }
        Reject<InvalidOperationException>(() => scene.DeleteMaterial(c));
        slots.Overrides = [];
        Reject<InvalidOperationException>(() => scene.DeleteMaterial(b));
        slots.Palette = [];
        Reject<InvalidOperationException>(() => scene.DeleteMaterial(a));
        slots.Overrides = [b];
        Reject<InvalidOperationException>(() => scene.DeleteMaterial(b));

        // A material from a streamed prefab can outlive its last renderer.
        var instance = scene.Instantiate(cube);
        var borrowed = instance.Get<MeshRenderer>()!.Material!;
        slots.Palette = [borrowed];
        scene.Delete(instance);
        Check(borrowed.IsAlive && slots.Palette[0] == borrowed);
        using var restored = SceneWorld.Deserialize(scene.Serialize(), scene.Schema);
        Check(restored.Find<Material>(borrowed.Id) != null);
        slots.Palette = [];
        slots.Preview = borrowed;
        using var transient = SceneWorld.Deserialize(scene.Serialize(), scene.Schema);
        Check(transient.Find<Material>(borrowed.Id) == null && borrowed.IsAlive);
        Check(transient.Find<Material>(c.Id) != null);
        slots.FailRemoval = true;
        Reject<IOException>(() => scene.Remove(slots));
        Check(!borrowed.IsAlive && !slots.IsAlive);
        scene.Delete(root);
        foreach (var material in new[] { a, b, c }) scene.DeleteMaterial(material);
    }
}
