using Toy3D.Core.Objects;
using static Verify;

internal static class ObjectCases
{
    private class Node : EngineObject
    {
        public List<string>? Deleted;
        public Action? Destroying;
        public bool Activated;
        protected override void OnCreated() => Activated = IsAlive && Id != Guid.Empty;
        protected override void OnDestroyed()
        {
            if (IsAlive) throw new Exception("Object still live during cleanup.");
            Deleted?.Add(Name);
            Destroying?.Invoke();
        }
    }

    private sealed class Derived : Node;
    private sealed class Broken : EngineObject
    {
        public static int Cleaned;
        protected override void OnCreated() => throw new FormatException();
        protected override void OnDestroyed() => Cleaned++;
    }

    public static void Run()
    {
        using var store = new ObjectStore();
        using var other = new ObjectStore();
        var a = store.Create<Derived>("mesh");
        Check(a.Activated && a.Name == "mesh" && store.Count == 1);
        Check(store.Find<Node>(a.Id) == a && other.Find<Node>(a.Id) == null);
        var b = store.Create<Node>("mesh");
        Check(a.Id != b.Id && store.Find<Derived>(b.Id) == null && store.Find<Node>(Guid.Empty) == null);
        Check(store.Objects.SequenceEqual([a, b]));
        Throws<ArgumentException>(() => other.Destroy(a));
        Throws<InvalidOperationException>(() => new ObjectHandle<Node>(new Node()));
        Check(!default(ObjectHandle<Node>).IsAlive);
        var handle = new ObjectHandle<Node>(a);
        Check(handle.IsAlive && handle.Id == a.Id && handle.Resolve() == a);
        a.Destroying = () =>
        {
            Check(!handle.IsAlive && store.Find<Node>(a.Id) == null);
            Throws<InvalidOperationException>(() => store.Create<Node>());
            Throws<InvalidOperationException>(store.Dispose);
        };
        Check(store.Destroy(a) && !store.Destroy(a));
        Check(handle.Resolve() == null && !a.IsAlive && b.IsAlive);
        Throws<InvalidOperationException>(() => new ObjectHandle<Node>(a));
        int oldCount = Broken.Cleaned;
        Throws<FormatException>(() => store.Create<Broken>());
        Check(store.Count == 1 && Broken.Cleaned == oldCount + 1);
        b.Destroying = () => throw new FormatException();
        Throws<FormatException>(() => store.Destroy(b));
        Check(!b.IsAlive && store.Count == 0);

        List<string> deleted = [];
        foreach (string name in new[] { "first", "second", "last" })
        {
            var item = store.Create<Node>(name);
            item.Deleted = deleted;
            if (name != "second") item.Destroying = () => throw new IOException();
        }
        Check(Throws<AggregateException>(store.Dispose).InnerExceptions.Count == 2);
        Check(deleted.SequenceEqual(["last", "second", "first"]) && store.Count == 0);
        store.Dispose();
        Throws<ObjectDisposedException>(() => store.Create<Node>());
        Throws<ObjectDisposedException>(() => store.Destroy(b));

        var many = Enumerable.Range(0, 10_000).Select(_ => other.Create<Node>()).ToArray();
        Check(many.Select(x => x.Id).Distinct().Count() == many.Length);
        for (int i = 1; i < many.Length; i += 2) other.Destroy(many[i]);
        Check(other.Count == 5000 && many.Select((x, i) => x.IsAlive == (i % 2 == 0)).All(v => v));
        other.Dispose();
        Check(many.All(x => !x.IsAlive));
    }
}
