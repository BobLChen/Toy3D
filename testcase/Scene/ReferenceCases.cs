using System.Reflection;
using Toy3D.Core.Objects;
using Toy3D.Core.Reflection;
using Toy3D.Scenes;
using static Tests;

internal static class ReferenceCases
{
    public static void Run()
    {
        var schema = new SceneSchema();
        schema.Types.Register<ReferenceProbe>();
        using var scene = new SceneWorld(schema);
        var owner = scene.Create("Owner");
        var root = scene.Create("Target");
        var child = scene.Create("Child", root);
        var camera = scene.Add<Camera>(child);
        var timeline = scene.Add<Timeline>(owner);
        timeline.SetCut(0, camera);
        scene.Settings.MainCamera = camera;
        var probe = scene.Add<ReferenceProbe>(owner);
        probe.Enabled = false;
        var slots = probe.Slots = [root, null, child, owner, root];
        var links = probe.Links = [owner.Transform, camera, child.Transform, null, camera];
        probe.Any = camera;
        probe.Last = root;
        probe.Anchor = child;
        var original = scene.Serialize();

        // A required link must block the entire selection before camera cuts or other links change.
        Reject<InvalidOperationException>(() => scene.DeleteMany([child, root]));
        Check(scene.Serialize().SequenceEqual(original) && timeline.CutCount == 1 && camera.IsAlive);
        probe.Anchor = owner;
        probe.Pinned = [camera];
        Reject<InvalidOperationException>(() => scene.Remove(camera));
        Check(scene.Settings.MainCamera == camera && timeline.CutCount == 1 && probe.Any == camera);
        probe.Pinned = [];
        probe.Fixed = camera;
        Reject<InvalidOperationException>(() => scene.Remove(camera));
        Check(probe.Fixed == camera && camera.IsAlive);
        probe.Fixed = null;

        scene.Remove(camera);
        Check(scene.Settings.MainCamera == null && timeline.CutCount == 0 && probe.Any == null);
        Check(probe.Links is [Transform, null, Transform, null, null] && links[1] == camera && links[4] == camera);
        Check(probe.Slots == slots && child.IsAlive);
        var baseline = scene.Serialize();
        probe.Clearing = () =>
        {
            Reject<InvalidOperationException>(() => scene.Delete(owner));
            throw new IOException("Rejected by script");
        };
        Reject<TargetInvocationException>(() => scene.Delete(root));
        Check(root.IsAlive && child.IsAlive && probe.Slots == slots && scene.Serialize().SequenceEqual(baseline));
        probe.Clearing = null;
        scene.Delete(root);
        Check(probe.Slots is [null, null, null, GameObject, null] && probe.Slots[3] == owner);
        Check(slots[0] == root && slots[2] == child && probe.Last == null);
        Check(probe.Links is [Transform, null, null, null, null]);
        using var restored = SceneWorld.Deserialize(scene.Serialize(), schema);
        var copy = restored.Find<ReferenceProbe>(probe.Id)!;
        Check(copy.Slots[3] == copy.Node && copy.Links[0] == copy.Node.Transform);
        var target = restored.Create("Other");
        copy.Anchor = target;
        restored.DeleteMany([target, copy.Node]);
        Check(restored.Nodes.Count == 0);
    }
}

[EngineType("ReferenceProbe")]
public sealed class ReferenceProbe : ScriptComponent
{
    [EngineProperty] public GameObject Anchor { get; set; } = null!;
    [EngineProperty] public EngineObject? Any { get; set; }
    [EngineProperty] public GameObject?[] Slots { get; set; } = [];
    [EngineProperty] public List<Component?> Links { get; set; } = [];
    [EngineProperty] public Camera[] Pinned { get; set; } = [];
    [EngineProperty(ReadOnly = true)] public Camera? Fixed { get; set; }
    internal Action? Clearing;
    [EngineProperty(Order = 10)]
    public GameObject? Last
    {
        get;
        set { field = value; if (value == null) Clearing?.Invoke(); }
    }
}
