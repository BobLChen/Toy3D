using System.Diagnostics;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Toy3D.Core.Objects;
using Toy3D.Core.Reflection;
using Toy3D.Core.Serialization;
using static Verify;

internal static class SerializationCases
{
    private enum Mode { Idle, Moving }

    [EngineType("values")]
    private sealed class Values : EngineObject
    {
        [EngineProperty] public bool Enabled = true;
        [EngineProperty] public byte U8 = byte.MaxValue;
        [EngineProperty] public sbyte I8 = sbyte.MinValue;
        [EngineProperty] public short I16 = short.MinValue;
        [EngineProperty] public ushort U16 = ushort.MaxValue;
        [EngineProperty] public int I32 = int.MinValue;
        [EngineProperty] public uint U32 = uint.MaxValue;
        [EngineProperty] public long I64 = long.MinValue;
        [EngineProperty] public ulong U64 = ulong.MaxValue;
        [EngineProperty] public double Scalar = double.Epsilon;
        [EngineProperty] public decimal Price = decimal.MaxValue;
        [EngineProperty] public float[] Samples = [0, -0.25f, float.MaxValue, float.Epsilon];
        [EngineProperty] public Vector2 UV = new(1, -1);
        [EngineProperty] public Vector3 Position = new(1, 2, 3);
        [EngineProperty] public Vector4 Tint = new(1, 0, 0, 0.25f);
        [EngineProperty] public Quaternion Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 1.3f);
        [EngineProperty] public Mode Mode = Mode.Moving;
        [EngineProperty] public Guid Asset = Guid.NewGuid();
        [EngineProperty] public int? Maybe = 42;
        [EngineProperty] public List<int?> Optional = [null, 33];
        [EngineProperty] public string? Caption = "default";
        [EngineProperty] public string[] Labels = ["木头", "\n\"🧊"];
        [EngineProperty] public int[] Empty = [];
        [EngineProperty] public uint[] Unsigned = [uint.MaxValue];
        [EngineProperty] public Mode[] Modes = [Mode.Moving, Mode.Idle];
        [EngineProperty] public List<Vector2> Coordinates = [Vector2.UnitX];
        [EngineProperty] public Vector4[] Colors = [Vector4.UnitY];
        [EngineProperty] public List<Guid> Assets = [Guid.NewGuid()];
        [EngineProperty(Hidden = true, ReadOnly = true)] public int Locked { get; set; } = 7;
        [EngineProperty(Transient = true)] public int RuntimeOnly = 3;
        public int Ignored = 4;
    }

    [EngineType("unit", 3)]
    private sealed class Unit : EngineObject
    {
        [EngineProperty(Required = true, Minimum = 0, Maximum = 100)] public int Health = 95;
        [EngineProperty] public string Title = "Unit";
        [EngineProperty] public Unit? Next;
        [EngineProperty] public EngineObject? Asset;
        [EngineProperty] public List<Unit?> Party = [];
        [EngineProperty] public Unit[] Children = [];
        public int? InitialNextHealth;
        protected override void OnCreated() => InitialNextHealth = Next?.Health;
    }

    [EngineType("curve")]
    private sealed class Curve : EngineObject
    {
        [EngineProperty] public double[] Times = [];
        [EngineProperty] public Vector3[] Positions = [];
        [EngineProperty] public Quaternion[] Rotations = [];
        [EngineProperty] public List<float> Weights = [];
    }

    private static TypeRegistry Types()
    {
        var registry = new TypeRegistry();
        registry.Register<Unit>();
        registry.Register<Values>();
        return registry;
    }

    public static void Run()
    {
        ScalarValues();
        TypedRestoration();
        PropertyAccess();
        SnapshotMembership();
        CollectibleProperties();
        RoundTrip();
        CopyGraph();
        Migrations();
        DamagedInput();
        Limits();
        SegmentedOutput();
        Files();
    }

    [EngineType("Accessor")]
    private sealed class Accessor : EngineObject
    {
        internal Action? Reading;
        [ThreadStatic] internal static Action? Constructing, Restoring, Activating;
        public Accessor() => Constructing?.Invoke();
        protected override void OnCreated() => Activating?.Invoke();
        [EngineProperty] public int Health
        {
            get { Reading?.Invoke(); return field; }
            set { Restoring?.Invoke(); field = value; }
        }
    }

    private static void SnapshotMembership()
    {
        var types = Types();
        types.Register<Accessor>();
        var codec = new ObjectSerializer(types);
        using var source = new ObjectStore();
        using var target = new ObjectStore();
        var item = source.Create<Accessor>();
        var other = source.Create<Unit>();
        var existing = target.Create<Unit>();
        item.Health = 42;
        var before = codec.Serialize(source);

        void RejectSourceEdits()
        {
            Throws<InvalidOperationException>(() => source.Destroy(other));
            Throws<InvalidOperationException>(() => source.Create<Unit>());
            Throws<InvalidOperationException>(source.Dispose);
            Throws<InvalidOperationException>(() => codec.CopyTo([existing], source));
        }
        item.Reading = () =>
        {
            item.Reading = null;
            Check(codec.ContentEquals(source, before));
            RejectSourceEdits();
        };
        Check(codec.Serialize(source).AsSpan().SequenceEqual(before));
        Check(item.Reading == null && source.Count == 2 && other.IsAlive);
        item.Reading = () => source.Destroy(other);
        Throws<System.Reflection.TargetInvocationException>(() => codec.Serialize(source));
        Check(other.IsAlive && source.Count == 2);
        item.Reading = null;

        int visits = 0;
        void RejectEdits()
        {
            RejectSourceEdits();
            Throws<InvalidOperationException>(() => target.Destroy(existing));
            Throws<InvalidOperationException>(() => target.Create<Unit>());
            Throws<InvalidOperationException>(target.Dispose);
            Throws<InvalidOperationException>(() => codec.Serialize(target));
            ++visits;
        }
        IEnumerable<EngineObject> Items()
        {
            Throws<InvalidOperationException>(() => target.Create<Unit>());
            yield return item;
        }
        try
        {
            item.Reading = Accessor.Constructing = Accessor.Restoring = Accessor.Activating = RejectEdits;
            var clone = (Accessor)codec.CopyTo(Items(), target)[item.Id];
            Check(visits == 4 && clone.Health == 42 && source.Count == 2 && target.Count == 2);
            Accessor.Restoring = () => target.Destroy(existing);
            Throws<System.Reflection.TargetInvocationException>(() => codec.CopyTo([item], target));
            Check(existing.IsAlive && target.Count == 2 && source.Count == 2);
        }
        finally { item.Reading = Accessor.Constructing = Accessor.Restoring = Accessor.Activating = null; }
        item.Reading = RejectSourceEdits;
        var local = codec.CopyTo([item], source)[item.Id];
        item.Reading = null;
        Check(source.Destroy(local) && target.Destroy(existing) && codec.ContentEquals(source, before));
    }

    [EngineType("Typed")]
    private sealed class Typed : EngineObject
    {
        [EngineProperty(Required = true, Minimum = 0, Maximum = 1)] public int Level { get; private set; }
        [EngineProperty] public sbyte S8 { get; set; }
        [EngineProperty] public byte U8 { get; set; }
        [EngineProperty] public short S16 { get; set; }
        [EngineProperty] public ushort U16 { get; set; }
        [EngineProperty] public uint U32 { get; set; }
        [EngineProperty] public long S64 { get; set; }
        [EngineProperty] public ulong U64 { get; set; }
        [EngineProperty] public Vector2 UV { get; set; }
        [EngineProperty(Name = "颜色")] public Vector4 Color { get; set; }
        [EngineProperty] public decimal Amount { get; set; }
        [EngineProperty] public double Seconds { get; set; }
    }

    private static void TypedRestoration()
    {
        var types = Types();
        types.Register<Typed>();
        var codec = new ObjectSerializer(types);
        using var store = new ObjectStore();
        var item = store.Create<Typed>();
        item.S8 = sbyte.MinValue;
        item.S16 = short.MinValue;
        item.S64 = long.MinValue;
        item.U8 = byte.MaxValue;
        item.U16 = ushort.MaxValue;
        item.U32 = uint.MaxValue;
        item.U64 = ulong.MaxValue;
        item.UV = new(1, -1);
        item.Color = Vector4.One;
        item.Amount = decimal.MaxValue;
        item.Seconds = double.Epsilon;
        var snapshot = codec.Serialize(store);
        using var copy = codec.Deserialize(snapshot);
        Check(codec.ContentEquals(copy, snapshot));
        var document = JsonNode.Parse(snapshot)!;
        var data = document["objects"]![0]!["data"]!.AsObject();
        byte[] Bytes() => JsonSerializer.SerializeToUtf8Bytes(document);
        data["Level"] = 1;
        using var changed = codec.Deserialize(Bytes());
        Check(changed.Find<Typed>(item.Id)!.Level == 1);
        data["Level"] = 2;
        Throws<InvalidDataException>(() => codec.Deserialize(Bytes()));
        data["Level"] = null;
        Throws<InvalidDataException>(() => codec.Deserialize(Bytes()));
        data.Remove("Level");
        Throws<InvalidDataException>(() => codec.Deserialize(Bytes()));
        data.Add("Level", 0);
        using var reordered = codec.Deserialize(Bytes());
        Check(codec.ContentEquals(reordered, snapshot));
        data["U8"] = -1;
        Throws<InvalidDataException>(() => codec.Deserialize(Bytes()));
        data["U8"] = 1;
        data["颜色"] = new JsonArray(1, 2);
        Throws<InvalidDataException>(() => codec.Deserialize(Bytes()));
    }

    private abstract class BasePose : EngineObject
    {
        [EngineProperty] public virtual Vector3 Position { get; set; }
        [EngineProperty] public bool Enabled { get; set; }
    }

    [EngineType("Pose")]
    private sealed class Pose : BasePose
    {
        public bool Fail;
        public override Vector3 Position
        {
            get => Fail ? throw new IOException("Read failed") : base.Position;
            set => base.Position = value;
        }
        [EngineProperty(Name = "朝向")] public Quaternion Rotation { get; set; }
        [EngineProperty] public int Index { get; set; }
        [EngineProperty(Minimum = -2, Maximum = 5)] public float Speed { get; set; }
        [EngineProperty(Minimum = 0, Maximum = 1)] public int Layer { get; set; }
        [EngineProperty] public Guid Target { get; set; }
    }

    private static void PropertyAccess()
    {
        var types = Types();
        types.Register<Pose>();
        var codec = new ObjectSerializer(types);
        using var store = new ObjectStore();
        Pose last = null!;
        for (int i = 0; i < 1024; i++)
        {
            last = store.Create<Pose>();
            last.Position = new(i, i * .125f, i - 1);
            last.Enabled = (i & 1) == 0;
            last.Rotation = Quaternion.Identity;
            last.Index = i;
            last.Target = last.Id;
            last.Speed = -1;
            last.Layer = i % 2;
        }
        var snapshot = codec.Serialize(store);
        Check(codec.ContentEquals(store, snapshot));
        long before = GC.GetAllocatedBytesForCurrentThread(), start = Stopwatch.GetTimestamp();
        for (int i = 0; i < 8; i++) Check(codec.ContentEquals(store, snapshot));
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Console.WriteLine($"[Property write] 8192 poses, {Stopwatch.GetElapsedTime(start).TotalMilliseconds:F2} ms, {bytes} B");
        Check(bytes < 128 * 1024);
        using var copy = codec.Deserialize(snapshot);
        Check(codec.ContentEquals(copy, snapshot));
        var item = copy.Find<Pose>(last.Id)!;
        Check(item.Rotation == Quaternion.Identity && item.Index == last.Index && item.Position == last.Position);
        Check(item.Layer == 1 && item.Speed == -1 && item.Target == item.Id && !item.Enabled);
        before = GC.GetAllocatedBytesForCurrentThread();
        start = Stopwatch.GetTimestamp();
        for (int i = 0; i < 8; i++)
        {
            using var graph = codec.Deserialize(snapshot);
            Check(graph.Count == 1024 && graph.Find<Pose>(last.Id)?.Position == item.Position);
        }
        bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Console.WriteLine($"[Property read] 8192 poses, {Stopwatch.GetElapsedTime(start).TotalMilliseconds:F2} ms, {bytes} B");
        Check(bytes < 4 * 1024 * 1024);
        last.Fail = true;
        Throws<System.Reflection.TargetInvocationException>(() => codec.Serialize(store));
        last.Fail = false;
        last.Position = new(float.NaN);
        Throws<ArgumentOutOfRangeException>(() => codec.Serialize(store));
        last.Position = item.Position;
        last.Layer = 2;
        Throws<ArgumentOutOfRangeException>(() => codec.Serialize(store));
        last.Layer = 1;
        last.Speed = -2.1f;
        Throws<ArgumentOutOfRangeException>(() => codec.Serialize(store));
    }

    private static void CollectibleProperties()
    {
        var reference = WriteInContext();
        for (int i = 0; i < 10 && reference.IsAlive; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
        Check(!reference.IsAlive);

        [MethodImpl(MethodImplOptions.NoInlining)]
        static WeakReference WriteInContext()
        {
            // Load only the script types in a collectible context. The registry and
            // serialization code live on in the host after the document is closed.
            var context = new AssemblyLoadContext("Property writer", isCollectible: true);
            try
            {
                var script = context.LoadFromAssemblyPath(typeof(SerializationCases).Assembly.Location);
                var type = script.GetType(typeof(Pose).FullName!, throwOnError: true)!;
                var types = new TypeRegistry();
                typeof(TypeRegistry).GetMethod(nameof(TypeRegistry.Register))!.MakeGenericMethod(type).Invoke(types, null);
                using var store = new ObjectStore();
                typeof(ObjectStore).GetMethod(nameof(ObjectStore.Create))!.MakeGenericMethod(type).Invoke(store, [null]);
                var codec = new ObjectSerializer(types);
                using var copy = codec.Deserialize(codec.Serialize(store));
                Check(copy.Objects.Single().GetType() == type);
                return new(context);
            }
            finally { context.Unload(); }
        }
    }

    private static void CopyGraph()
    {
        var types = Types();
        types.Register<Curve>();
        var codec = new ObjectSerializer(types);
        using var source = new ObjectStore();
        using var target = new ObjectStore();
        var curve = source.Create<Curve>("Motion");
        const int count = 32768;
        curve.Times = Enumerable.Range(0, count).Select(i => i * 0.125).ToArray();
        curve.Positions = Enumerable.Range(0, count).Select(i => new Vector3(i, -i, i / 8f)).ToArray();
        curve.Rotations = Enumerable.Repeat(Quaternion.Identity, count).ToArray();
        curve.Weights = Enumerable.Repeat(0.75f, count).ToList();
        target.Destroy(codec.CopyTo([curve], target)[curve.Id]);
        long before = GC.GetAllocatedBytesForCurrentThread(), start = Stopwatch.GetTimestamp();
        var clone = (Curve)codec.CopyTo([curve], target)[curve.Id];
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Console.WriteLine($"[Copy] {count} keys in {Stopwatch.GetElapsedTime(start).TotalMilliseconds:F2} ms, {bytes} B");
        Check(bytes <= count * 40 + 65536); // Four tightly sized buffers plus object and reflection overhead.
        Check(clone.Name == curve.Name && clone.Id != curve.Id);
        Check(curve.Times.AsSpan().SequenceEqual(clone.Times) && clone.Times != curve.Times);
        Check(curve.Positions.AsSpan().SequenceEqual(clone.Positions) && clone.Positions != curve.Positions);
        Check(curve.Rotations.AsSpan().SequenceEqual(clone.Rotations) && clone.Rotations != curve.Rotations);
        Check(curve.Weights.SequenceEqual(clone.Weights) && clone.Weights != curve.Weights);

        CheckCurveDocument(codec, source, curve);

        var a = source.Create<Unit>();
        var b = source.Create<Unit>();
        a.Children = [b, a];
        b.Party = [null, a, b];
        b.Next = a;
        b.Asset = curve;
        Throws<InvalidDataException>(() => new ObjectSerializer(types, maxElements: 4).CopyTo([a, b], target));
        Throws<InvalidDataException>(() => new ObjectSerializer(types, maxObjects: 2).CopyTo([a, b], target));
        Throws<InvalidDataException>(() => new ObjectSerializer(types, maxObjects: 2).CopyTo(TooMany(), target));
        IEnumerable<EngineObject> TooMany()
        {
            yield return a;
            yield return b;
            throw new InvalidOperationException("Read past the object limit.");
        }
        Throws<ArgumentException>(() => codec.CopyTo([a, a], target));
        Throws<ArgumentException>(() => codec.CopyTo([a, null!], target));
        Check(target.Count == 1);
        var batch = new ObjectSerializer(types, maxElements: 5).CopyTo([a, b], target);
        var x = (Unit)batch[a.Id];
        var y = (Unit)batch[b.Id];
        Check(x.Children.SequenceEqual([y, x]) && y.Party.SequenceEqual([null, x, y]));
        Check(y.Next == x && y.InitialNextHealth == a.Health && y.Asset == null);
        var local = (Unit)codec.CopyTo([b], source)[b.Id];
        Check(local.Asset == curve && local.Next == a && local.Party.SequenceEqual([null, a, local]));
        curve.Weights[^1] = float.NaN;
        Throws<ArgumentOutOfRangeException>(() => codec.CopyTo([b, curve], target));
        curve.Weights[^1] = 1;
        curve.Rotations[^1].W = float.PositiveInfinity;
        Throws<ArgumentOutOfRangeException>(() => codec.CopyTo([curve], target));
        a.Next = y;
        Throws<InvalidDataException>(() => codec.CopyTo([a, b], target));
        a.Next = null;
        a.Children[0] = null!;
        Throws<ArgumentException>(() => codec.CopyTo([a, b], target));
        Check(target.Count == 3 && clone.IsAlive && x.IsAlive && y.IsAlive);

        var values = source.Create<Values>();
        values.RuntimeOnly = 9;
        var copy = (Values)codec.CopyTo([values], target)[values.Id];
        Check(copy.RuntimeOnly == 3 && copy.Optional.SequenceEqual(values.Optional) && copy.Optional != values.Optional);
        values.Labels[1] = null!;
        Throws<ArgumentException>(() => codec.CopyTo([values], target));
        Check(target.Count == 4);
    }

    private static void CheckCurveDocument(ObjectSerializer codec, ObjectStore source, Curve curve)
    {
        byte[] json = codec.Serialize(source);
        long before = GC.GetAllocatedBytesForCurrentThread(), start = Stopwatch.GetTimestamp();
        bool same = codec.ContentEquals(source, json);
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Console.WriteLine($"[Curve] compare {json.Length} B in {Stopwatch.GetElapsedTime(start).TotalMilliseconds:F2} ms, {bytes} B");
        Check(same);
        using (codec.Deserialize(json)) { }
        before = GC.GetAllocatedBytesForCurrentThread();
        start = Stopwatch.GetTimestamp();
        using var restored = codec.Deserialize(json);
        bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Console.WriteLine($"[Curve] restore in {Stopwatch.GetElapsedTime(start).TotalMilliseconds:F2} ms, {bytes} B");
        var loaded = restored.Find<Curve>(curve.Id)!;
        Check(loaded.Times.SequenceEqual(curve.Times) && loaded.Positions.SequenceEqual(curve.Positions));
        Check(loaded.Rotations.SequenceEqual(curve.Rotations) && loaded.Weights.SequenceEqual(curve.Weights));
        Check(codec.ContentEquals(restored, json));
    }

    private static void ScalarValues()
    {
        var types = Types();
        var codec = new ObjectSerializer(types);
        using var store = new ObjectStore();
        var input = store.Create<Values>();
        // All different from the constructor defaults, so silently skipping a field cannot pass.
        input.Enabled = false;
        input.U8 = 17;
        input.I8 = 123;
        input.I16 = -256;
        input.U16 = 65533;
        input.I32 = int.MaxValue;
        input.U32 = 3999999999;
        input.I64 = long.MaxValue;
        input.U64 = 18446744073709551614;
        input.Scalar = double.MaxValue;
        input.Price = -0.0000000000000000000000000001m;
        input.Samples = [-float.MaxValue, 0.5f];
        input.UV = Vector2.UnitX;
        input.Position = new(100, 200, 300);
        input.Tint = new(0.25f, 0, 1, 2);
        input.Rotation = Quaternion.Identity;
        input.Mode = Mode.Idle;
        input.Maybe = null;
        input.Optional = [int.MinValue, null, int.MaxValue];
        input.Caption = "test\n转义";
        input.Labels = ["新名称", "é"];
        input.Empty = [3, 2, int.MinValue];
        input.Unsigned = [uint.MaxValue, 0];
        input.Modes = [Mode.Idle];
        input.Coordinates = [new(-0.5f, 0.25f)];
        input.Colors = [new(1, 2, 3, 4)];
        input.Locked = -1;
        var json = codec.Serialize(store);
        using var copy = codec.Deserialize(json);
        using var parsed = JsonDocument.Parse(json);
        var data = parsed.RootElement.GetProperty("objects")[0].GetProperty("data");
        Check(data.GetProperty("Modes")[0].GetString() == "Idle");
        Check(data.GetProperty("Unsigned")[0].GetUInt32() == uint.MaxValue);
        Check(data.GetProperty("Coordinates")[0].EnumerateArray().Select(x => x.GetSingle()).SequenceEqual([-0.5f, 0.25f]));
        Check(data.GetProperty("Colors")[0].EnumerateArray().Select(x => x.GetSingle()).SequenceEqual([1f, 2f, 3f, 4f]));
        Check(data.GetProperty("Assets")[0].GetGuid() == input.Assets[0]);
        var output = copy.Find<Values>(input.Id)!;
        foreach (var member in types.Get<Values>().Properties.Where(p => !p.Transient))
        {
            var before = member.GetValue(input);
            var after = member.GetValue(output);
            if (before is System.Collections.IList a && after is System.Collections.IList b)
                Check(!ReferenceEquals(a, b) && a.Cast<object?>().SequenceEqual(b.Cast<object?>()), member.Name);
            else
            {
                Check(Equals(before, after), member.Name);
                if (before is not (Enum or Vector2 or Vector3 or Vector4 or Quaternion))
                    Check(data.GetProperty(member.Name).GetRawText() == JsonSerializer.Serialize(before), member.Name);
            }
        }
        input.Mode = (Mode)55;
        Throws<ArgumentException>(() => codec.Serialize(store));
        input.Mode = Mode.Idle;
        input.Rotation = new(0, 0, 0, float.PositiveInfinity);
        Throws<ArgumentOutOfRangeException>(() => codec.Serialize(store));
        input.Rotation = Quaternion.Identity;
        input.Samples = [float.NaN];
        Throws<ArgumentOutOfRangeException>(() => codec.Serialize(store));
    }

    private static void RoundTrip()
    {
        var codec = new ObjectSerializer(Types());
        using var store = new ObjectStore();
        using var empty = codec.Deserialize(codec.Serialize(store));
        Check(empty.Count == 0);
        var a = store.Create<Unit>("角色 A");
        var b = store.Create<Unit>("角色 B");
        var shared = store.Create<Values>("材料");
        a.Next = b;
        b.Next = a;
        b.Health = 31;
        a.Asset = b.Asset = shared;
        a.Party = [a, null, b, b];
        a.Children = [b];
        shared.Locked = 10;
        shared.RuntimeOnly = shared.Ignored = 500;
        shared.Caption = null;
        var json = codec.Serialize(store);
        string text = Encoding.UTF8.GetString(json);
        Check(!text.Contains("Ignored") && !text.Contains("RuntimeOnly") && !text.Contains("System.") && !text.Contains("$type"));
        using var restored = codec.Deserialize(json);
        Check(restored.Count == 3 && restored.Objects.Select(item => item.Id).SequenceEqual(store.Objects.Select(item => item.Id)));
        var copy = restored.Find<Unit>(a.Id)!;
        var next = copy.Next ?? throw new InvalidDataException("Missing forward reference.");
        Check(copy != a && copy.Id == a.Id && copy.Name == "角色 A" && next.Next == copy);
        Check(copy.InitialNextHealth == 31 && next.InitialNextHealth == 95);
        Check(copy.Party.SequenceEqual([copy, null, copy.Next, copy.Next]) && copy.Children.Single() == copy.Next);
        var values = (Values)copy.Asset!;
        Check(next.Asset == values && shared != values && values.Id == shared.Id);
        Check(values.Asset == shared.Asset && values.Locked == 10 && values.RuntimeOnly == 3 && values.Ignored == 4);
        Check(values.Caption == null && values.Optional.SequenceEqual([null, 33]) && values.Maybe == 42 && values.Empty.Length == 0);
        Check(values.Labels.SequenceEqual(shared.Labels) && values.Samples.SequenceEqual(shared.Samples));
        Check(values.UV == shared.UV && values.Tint == shared.Tint && values.Rotation == shared.Rotation && values.Position == shared.Position);
        Check(values.I64 == long.MinValue && values.U64 == ulong.MaxValue && values.Price == decimal.MaxValue);
        Check(codec.Serialize(restored).SequenceEqual(json));
        shared.Maybe = null;
        shared.Mode = Mode.Idle;
        shared.Enabled = false;
        using var edited = codec.Deserialize(codec.Serialize(store));
        Check(edited.Find<Values>(shared.Id) is { Maybe: null, Mode: Mode.Idle, Enabled: false });
        a.Next = copy;
        Throws<ArgumentException>(() => codec.Serialize(store));
        a.Next = b;
        store.Destroy(b);
        Throws<ArgumentException>(() => codec.Serialize(store));
        Check(next.IsAlive);
    }

    private static void Migrations()
    {
        var codec = new ObjectSerializer(Types());
        using var store = new ObjectStore();
        var unit = store.Create<Unit>();
        var root = JsonNode.Parse(codec.Serialize(store))!;
        var record = root["objects"]![0]!;
        record["version"] = 1;
        record["data"] = new JsonObject { ["hp"] = 15 };
        var old = Encoding.UTF8.GetBytes(root.ToJsonString());
        Throws<InvalidDataException>(() => codec.Deserialize(old));
        codec.AddMigration<Unit>(1, data =>
        {
            data["points"] = data["hp"]!.GetValue<int>() + 5;
            data.Remove("hp");
        });
        Throws<InvalidDataException>(() => codec.Deserialize(old));
        Throws<ArgumentException>(() => codec.AddMigration<Unit>(1, _ => { }));
        Throws<ArgumentOutOfRangeException>(() => codec.AddMigration<Unit>(3, _ => { }));
        codec.AddMigration<Unit>(2, data =>
        {
            data["Health"] = data["points"]!.GetValue<int>() * 2;
            data.Remove("points");
        });
        using var current = codec.Deserialize(old);
        Check(current.Find<Unit>(unit.Id) is { Health: 40, Title: "Unit" });
        var latest = JsonNode.Parse(codec.Serialize(current))!["objects"]![0]!;
        Check(latest["version"]!.GetValue<int>() == 3 && latest["data"]!["Health"]!.GetValue<int>() == 40);
    }

    private static void DamagedInput()
    {
        var types = Types();
        var codec = new ObjectSerializer(types);
        using var store = new ObjectStore();
        var unit = store.Create<Unit>();
        var values = store.Create<Values>();
        var valid = codec.Serialize(store);
        void Reject(Action<JsonNode> edit)
        {
            var root = JsonNode.Parse(valid)!;
            edit(root);
            Throws<InvalidDataException>(() => codec.Deserialize(Encoding.UTF8.GetBytes(root.ToJsonString())));
        }
        void BadRecord(Action<JsonNode> edit) => Reject(root => edit(root["objects"]![0]!));
        void BadField(string name, JsonNode? value, int index = 0) =>
            Reject(root => root["objects"]![index]!["data"]![name] = value);

        foreach (string input in new[] { "", "null", "[]", "{}", "{", "{\"version\":1,\"version\":2}", new string('[', 40) + new string(']', 40) })
            Throws<InvalidDataException>(() => codec.Deserialize(Encoding.UTF8.GetBytes(input)));
        Throws<InvalidDataException>(() => codec.Deserialize(new byte[] { 0xff, 0xfe }));
        Throws<InvalidDataException>(() => codec.Deserialize(valid.AsMemory(0, valid.Length - 1)));
        string duplicate = Encoding.UTF8.GetString(valid).Replace("\"Health\": 95", "\"Health\": 1, \"Health\": 95");
        Throws<InvalidDataException>(() => codec.Deserialize(Encoding.UTF8.GetBytes(duplicate)));
        Reject(root => root["format"] = "wrong");
        Reject(root => root["version"] = 2);
        Reject(root => root["extra"] = true);
        Reject(root => root["objects"] = null);
        Reject(root => root["objects"]!.AsArray().Add(root["objects"]![0]!.DeepClone()));
        BadRecord(r => r["id"] = Guid.Empty);
        BadRecord(r => r["id"] = "no-id");
        BadRecord(r => r["type"] = "System.IO.FileInfo, System.Private.CoreLib");
        BadRecord(r => r["type"] = null);
        BadRecord(r => r["version"] = 4);
        BadRecord(r => r["version"] = 0);
        BadRecord(r => r["data"] = "bad");
        BadRecord(r => r["data"]!.AsObject().Remove("Health"));
        BadRecord(r => r["name"] = null);
        BadField("Coordinates", JsonNode.Parse("[[1,2,3]]"), 1);
        BadField("Colors", JsonNode.Parse("[[1,2,3,null]]"), 1);
        BadField("Colors", JsonNode.Parse("[[1,2,3,1e99]]"), 1);
        BadField("Assets", JsonNode.Parse("[null]"), 1);
        BadField("Modes", JsonNode.Parse("[1]"), 1);
        BadField("Empty", JsonNode.Parse("[2147483648]"), 1);
        BadField("Unsigned", JsonNode.Parse("[-1]"), 1);
        BadField("Health", -1);
        BadField("Health", 101);
        BadField("Health", "29");
        BadField("Health", null);
        BadField("Unknown", true);
        BadField("Id", Guid.NewGuid());
        BadField("Title", null);
        BadField("Next", Guid.NewGuid());
        BadField("Next", values.Id);
        BadField("Party", new JsonArray(Guid.NewGuid()));
        BadField("Children", new JsonArray((JsonNode?)null));
        BadField("RuntimeOnly", 55, 1);
        BadField("Ignored", 55, 1);
        BadField("Mode", "0", 1);
        BadField("Mode", "Future", 1);
        BadField("U8", 256, 1);
        BadField("U32", -1, 1);
        BadField("I64", 1.25, 1);
        BadField("Position", new JsonArray(1, 2), 1);
        BadField("UV", new JsonArray(1, 2, 3), 1);
        BadField("Samples", new JsonArray((JsonNode?)null), 1);
        BadField("Labels", new JsonArray((JsonNode?)null), 1);
        BadField("Samples", new JsonArray(1e100), 1);
        Check(unit.IsAlive && values.IsAlive && valid.SequenceEqual(codec.Serialize(store)));
        Throws<InvalidOperationException>(() => new ObjectSerializer(new TypeRegistry()).Serialize(store));
        Throws<InvalidDataException>(() => new ObjectSerializer(new TypeRegistry()).Deserialize(valid));
    }

    private static void Limits()
    {
        var types = Types();
        using var store = new ObjectStore();
        var first = store.Create<Unit>();
        var second = store.Create<Unit>();
        first.Children = [second];
        second.Party = [first, null];
        var json = new ObjectSerializer(types).Serialize(store);
        foreach (var codec in new[] { new ObjectSerializer(types, maxBytes: json.Length - 1),
            new ObjectSerializer(types, maxObjects: 1), new ObjectSerializer(types, maxElements: 2) })
        {
            Throws<InvalidDataException>(() => codec.Deserialize(json));
            Throws<InvalidDataException>(() => codec.Serialize(store));
        }
        var exact = new ObjectSerializer(types, json.Length, 2, 3);
        using var copy = exact.Deserialize(exact.Serialize(store));
        Check(copy.Count == 2);
        Throws<ArgumentOutOfRangeException>(() => new ObjectSerializer(types, maxBytes: 0));
        Throws<ArgumentOutOfRangeException>(() => new ObjectSerializer(types, maxObjects: 0));
        Throws<ArgumentOutOfRangeException>(() => new ObjectSerializer(types, maxElements: -1));
        store.Dispose();
        Throws<ObjectDisposedException>(() => exact.Serialize(store));
    }

    private static void SegmentedOutput()
    {
        var types = Types();
        var codec = new ObjectSerializer(types);
        using var store = new ObjectStore();
        var item = store.Create<Values>();
        item.Samples = Enumerable.Range(1, 25000).Select(i => 1f / i).ToArray();
        item.Caption = new string('界', 32769) + "\t\n\ud83d\ude80";
        item.Labels = [new string('x', 100000), "\\\""];
        var saved = codec.Serialize(store);
        var exact = new ObjectSerializer(types, saved.Length);
        var reused = new byte[saved.Length];
        Check(ReferenceEquals(reused, exact.Serialize(store, null, reused)) && reused.AsSpan().SequenceEqual(saved));
        foreach (int size in new[] { saved.Length - 1, saved.Length + 1 })
        {
            var other = new byte[size];
            Check(exact.Serialize(store, null, other).AsSpan().SequenceEqual(saved));
            Check(other.AsSpan().IndexOfAnyExcept((byte)0) == -1);
        }
        Array.Fill(reused, (byte)123);
        Check(exact.ContentEquals(store, saved));
        Check(!exact.ContentEquals(store, saved.AsSpan(1)));
        foreach (int position in new[] { 0, 4095, 4096, 65535, 65536, saved.Length / 2, saved.Length - 1 })
        {
            saved[position] ^= 1;
            Check(!exact.ContentEquals(store, saved));
            saved[position] ^= 1;
        }
        using var restored = exact.Deserialize(saved);
        Check(exact.ContentEquals(restored, saved));
        foreach (int limit in new[] { 1, 4095, 65536, saved.Length - 1 })
        {
            var restricted = new ObjectSerializer(types, limit);
            Throws<InvalidDataException>(() => restricted.ContentEquals(store, []));
            Throws<InvalidDataException>(() => restricted.Serialize(store));
            Throws<InvalidDataException>(() => restricted.Serialize(store, null, reused));
            Check(reused.AsSpan().IndexOfAnyExcept((byte)123) == -1);
        }
        item.Samples[^1] = float.NaN;
        Throws<ArgumentOutOfRangeException>(() => exact.ContentEquals(store, []));
        Throws<ArgumentOutOfRangeException>(() => exact.Serialize(store, null, reused));
        Check(reused.AsSpan().IndexOfAnyExcept((byte)123) == -1);
        item.Samples[^1] = 1f / item.Samples.Length;
        Check(exact.Serialize(store).AsSpan().SequenceEqual(saved));

        var temp = store.Create<Unit>();
        var omit = new HashSet<EngineObject> { temp };
        Check(codec.ContentEquals(store, saved, omit) && !codec.ContentEquals(store, saved));
        // Returned snapshots must stay valid after reuse, including overlapping writes on independent stores.
        Parallel.For(0, 8, _ =>
        {
            using var worker = exact.Deserialize(saved);
            if (!exact.ContentEquals(worker, saved)) throw new Exception("Snapshot corruption.");
        });
        Check(exact.ContentEquals(restored, saved));
    }

    private static void Files()
    {
        var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "Documents", "Codex", $"Toy3D-Core-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        Console.WriteLine($"Test inputs: {directory}");
        var path = Path.Combine(directory, "objects.json");
        var invalid = Path.Combine(directory, "directory");
        try
        {
            var codec = new ObjectSerializer(Types());
            using var store = new ObjectStore();
            var item = store.Create<Unit>();
            Throws<FileNotFoundException>(() => codec.Load(path));
            codec.Save(path, store);
            item.Health = 42;
            item.Title = new string('Z', 100000);
            codec.Save(path, store);
            var saved = File.ReadAllBytes(path);
            Check(saved.AsSpan().SequenceEqual(codec.Serialize(store)));
            item.Health = -1;
            Throws<ArgumentOutOfRangeException>(() => codec.Save(path, store));
            Check(saved.SequenceEqual(File.ReadAllBytes(path)));
            using var copy = codec.Load(path);
            Check(copy.Find<Unit>(item.Id)?.Health == 42);
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 8; i++)
            {
                using var read = codec.Load(path);
                Check(read.Find<Unit>(item.Id)?.Title == item.Title);
            }
            long bytes = (GC.GetAllocatedBytesForCurrentThread() - before) / 8;
            Console.WriteLine($"[Document read] {saved.Length} B on disk, {bytes} B per load");
            Check(bytes < 5 * saved.Length / 2);
            File.WriteAllBytes(path, saved.AsSpan(0, saved.Length - 2));
            Throws<InvalidDataException>(() => codec.Load(path));
            File.WriteAllBytes(path, saved);
            using var recovered = codec.Load(path);
            Check(codec.ContentEquals(recovered, saved));
            Throws<InvalidDataException>(() => new ObjectSerializer(Types(), maxBytes: 10).Load(path));
            Directory.CreateDirectory(invalid);
            try { codec.Save(invalid, copy); throw new Exception("Replaced a directory."); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Check(Directory.Exists(invalid)); }
            Check(Directory.GetFiles(directory).SequenceEqual([path]));
        }
        finally
        {
            if (Directory.Exists(invalid)) Directory.Delete(invalid);
            File.Delete(path);
            Directory.Delete(directory);
        }
    }
}
