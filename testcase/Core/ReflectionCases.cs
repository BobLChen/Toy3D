using System.Numerics;
using Toy3D.Core.Objects;
using Toy3D.Core.Reflection;
using static Verify;

internal static class ReflectionCases
{
    private abstract class Config : EngineObject
    {
        [EngineProperty(Name = "priority", Order = -2, Minimum = 0, Maximum = 10)]
        private int Priority { get; set; } = 4;
        public int ReadPriority() => Priority;
    }

    [EngineType("example.camera", 2)]
    private sealed class Camera : Config
    {
        [EngineProperty(Label = "Field of view", Group = "Lens", Order = -1, Minimum = 10, Maximum = 120, Step = 0.5)]
        public float Angle { get; private set; } = 45;
        [EngineProperty(ReadOnly = true, Transient = true)]
        public float Half => Angle * 0.5f;
        [EngineProperty(Hidden = true)] public string Secret = "hidden";
        [EngineProperty] public Vector3 Position = Vector3.Zero;
        [EngineProperty] public float? Weight { get; set; }
        [EngineProperty] public Camera? Target { get; set; }
        [EngineProperty] public List<Camera?> Links { get; set; } = [];
        public string Internal => Secret;
    }

    [EngineType("precise")]
    private sealed class Precise : EngineObject
    {
        [EngineProperty(Minimum = 0.01, Maximum = 10, Step = 0.05)] public decimal Scale { get; set; }
        [EngineProperty(Maximum = 0.1)] public float Opacity { get; set; }
        [EngineProperty(Maximum = 9007199254740992)] public long Count { get; set; }
    }

    [EngineType("example.camera")] private sealed class Alias : EngineObject;
    private sealed class NoId : EngineObject;
    [EngineType(" ")] private sealed class Blank : EngineObject;
    [EngineType("v", 0)] private sealed class ZeroVersion : EngineObject;
    [EngineType("bad")] private sealed class Static : EngineObject { [EngineProperty] public static int Bad { get; set; } }
    [EngineType("bad")] private sealed class Init : EngineObject { [EngineProperty] public int Bad { get; init; } }
    [EngineType("bad")] private sealed class Indexed : EngineObject { [EngineProperty] public int this[int i] { get => i; set { } } }
    [EngineType("bad")] private sealed class Unsupported : EngineObject { [EngineProperty] public object Bad = new(); }
    [EngineType("bad")] private sealed class Nested : EngineObject { [EngineProperty] public int[][] Bad = []; }
    [EngineType("bad")] private sealed class Immutable : EngineObject { [EngineProperty] public readonly int Bad = 1; }
    [EngineType("bad")] private sealed class Duplicated : Config { [EngineProperty(Name = "priority")] public int Bad = 1; }
    [EngineType("bad")] private sealed class Bounds : EngineObject { [EngineProperty(Minimum = 9, Maximum = 8)] public int Bad = 1; }
    [EngineType("bad")] private sealed class Label : EngineObject { [EngineProperty(Minimum = 1)] public string Bad = ""; }
    [EngineType("bad")] private sealed class Flags : EngineObject { [EngineProperty(Transient = true, Required = true)] public int Bad = 1; }
    [EngineType("bad")] private sealed class Step : EngineObject { [EngineProperty(Step = double.NaN)] public int Bad = 1; }

    public static void Run()
    {
        var types = new TypeRegistry();
        var camera = types.Register<Camera>();
        Check(camera == types.Register<Camera>() && types.Get<Camera>() == types.Get("example.camera"));
        Check(camera.Version == 2 && camera.Type == typeof(Camera));
        Check(camera.Properties.Select(p => p.Name).SequenceEqual(["priority", "Angle", "Half", "Links", "Position", "Secret", "Target", "Weight"]));
        Check(!camera.TryGet("Internal", out _) && !camera.TryGet("Name", out _));
        Check(camera.InspectorProperties.Count == 7 && camera.InspectorProperties.All(p => !p.Hidden));
        Check(camera["priority"].MemberName == "Priority");
        var lens = camera["Angle"];
        Check(lens is { Label: "Field of view", Group: "Lens", Minimum: 10, Maximum: 120, Step: 0.5 });
        Check(camera["Links"].ElementType == typeof(Camera) && camera["Weight"].AllowsNull && !camera["Secret"].AllowsNull);
        Check(new TypeRegistry().Count == 0);
        Throws<InvalidDataException>(() => types.Get("Example.Camera"));
        Throws<InvalidOperationException>(() => types.Get<Alias>());
        Throws<InvalidOperationException>(() => types.Register<Alias>());
        Throws<InvalidOperationException>(() => types.Register<NoId>());
        Throws<InvalidOperationException>(() => types.Register<Blank>());
        Throws<InvalidOperationException>(() => types.Register<ZeroVersion>());
        Throws<InvalidOperationException>(() => types.Register<Static>());
        Throws<InvalidOperationException>(() => types.Register<Init>());
        Throws<InvalidOperationException>(() => types.Register<Indexed>());
        Throws<InvalidOperationException>(() => types.Register<Unsupported>());
        Throws<InvalidOperationException>(() => types.Register<Nested>());
        Throws<InvalidOperationException>(() => types.Register<Immutable>());
        Throws<InvalidOperationException>(() => types.Register<Duplicated>());
        Throws<InvalidOperationException>(() => types.Register<Bounds>());
        Throws<InvalidOperationException>(() => types.Register<Label>());
        Throws<InvalidOperationException>(() => types.Register<Flags>());
        Throws<InvalidOperationException>(() => types.Register<Step>());
        Check(types.Count == 1);

        using var store = new ObjectStore();
        using var other = new ObjectStore();
        var schema = types.Register<Precise>();
        var exact = store.Create<Precise>();
        Check(schema["Scale"].DecimalRange == (0.01m, 10m, 0.05m));
        schema["Scale"].SetValue(exact, 0.01m);
        schema["Opacity"].SetValue(exact, 0.1f);
        schema["Count"].SetValue(exact, 9007199254740992L);
        Throws<ArgumentOutOfRangeException>(() => schema["Scale"].SetValue(exact, 0.0099999999999999999999999999m));
        Throws<ArgumentOutOfRangeException>(() => schema["Scale"].SetValue(exact, 10.000000000000000000000000001m));
        Throws<ArgumentOutOfRangeException>(() => schema["Opacity"].SetValue(exact, MathF.BitIncrement(0.1f)));
        Throws<ArgumentOutOfRangeException>(() => schema["Count"].SetValue(exact, 9007199254740993L));
        var item = store.Create<Camera>();
        var target = store.Create<Camera>();
        camera["priority"].SetValue(item, 7);
        Check(item.ReadPriority() == 7);
        lens.SetValue(item, 10f);
        Check((float)camera["Half"].GetValue(item)! == 5);
        lens.SetValue(item, 120f);
        Throws<InvalidOperationException>(() => camera["Half"].SetValue(item, 3f));
        Throws<ArgumentException>(() => lens.SetValue(item, 55d));
        Throws<ArgumentException>(() => lens.GetValue(store.Create<Alias>()));
        Throws<ArgumentNullException>(() => camera["Secret"].SetValue(item, null));
        foreach (float bad in new[] { 9.9f, 120.01f, float.NaN, float.NegativeInfinity })
            Throws<ArgumentOutOfRangeException>(() => lens.SetValue(item, bad));
        Check(item.Angle == 120);
        camera["Weight"].SetValue(item, 0.25f);
        Check(item.Weight == 0.25f);
        camera["Weight"].SetValue(item, null);
        Check(item.Weight == null);
        camera["Position"].SetValue(item, Vector3.UnitZ);
        Check(item.Position == Vector3.UnitZ);
        Throws<ArgumentOutOfRangeException>(() => camera["Position"].SetValue(item, new Vector3(float.NaN)));
        camera["Target"].SetValue(item, target);
        camera["Links"].SetValue(item, new List<Camera?> { target, null, item });
        Check(item.Target == target && item.Links is [_, null, _]);
        Throws<ArgumentException>(() => camera["Target"].SetValue(item, other.Create<Camera>()));
        store.Destroy(target);
        Throws<ArgumentException>(() => camera["Target"].SetValue(item, target));
        Throws<ArgumentException>(() => camera["Links"].SetValue(item, item.Links));
        Throws<ArgumentException>(() => lens.GetValue(target));
    }
}
