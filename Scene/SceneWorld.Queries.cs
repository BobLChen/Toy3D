using System.Runtime.InteropServices;

namespace Toy3D.Scenes;

public sealed partial class SceneWorld
{
    private readonly Dictionary<Type, IComponentIndex> _indices = [];

    // Indices contain membership only. Enabled, hierarchy activation and all data stay live.
    // As with Children, consume the span before the next structural edit.
    internal ReadOnlySpan<T> Components<T>() where T : Component
    {
        ThrowIfDisposed();
        // Concurrent readers may request the same cold index from different views.
        lock (_indices)
        {
            if (!_indices.TryGetValue(typeof(T), out var index))
            {
                if (!typeof(T).IsSealed) throw new InvalidOperationException("Component indices require an exact sealed type.");
                _indices.Add(typeof(T), index = new ComponentIndex<T>());
            }
            return ((ComponentIndex<T>)index).Read(_nodes);
        }
    }

    internal T? FirstActive<T>() where T : Component
    {
        foreach (var part in Components<T>())
            if (part.Enabled && part.Node.ActiveInHierarchy) return part;
        return null;
    }

    private interface IComponentIndex
    {
        void Add(Component part);
        void Remove(Component part);
    }

    private sealed class ComponentIndex<T> : IComponentIndex where T : Component
    {
        private readonly List<T> _items = [];
        private bool _dirty = true;

        public ReadOnlySpan<T> Read(List<GameObject> nodes)
        {
            if (_dirty)
            {
                _items.Clear();
                foreach (var node in nodes)
                    if (node.Get<T>() is { IsAlive: true } part) _items.Add(part);
                if (_items.Capacity > 256 && _items.Count < _items.Capacity / 4) _items.TrimExcess();
                _dirty = false;
            }
            return CollectionsMarshal.AsSpan(_items);
        }

        public void Add(Component part)
        {
            if (_dirty) return;
            // Appends are the common spawning path. Restored objects may bind before
            // their nodes enter the scene, and older nodes can acquire parts later.
            if (part.Node.Scene != null &&
                (_items.Count == 0 || GameObject.SceneOrder.Compare(_items[^1].Node, part.Node) < 0))
                _items.Add((T)part);
            else Invalidate();
        }

        public void Remove(Component part)
        {
            if (_dirty) return;
            if (_items.Count != 0 && _items[^1] == part) _items.RemoveAt(_items.Count - 1);
            else Invalidate();
        }

        private void Invalidate()
        {
            // Collapse arbitrary bulk edits into one ordered scan without retaining deleted objects.
            _items.Clear();
            _dirty = true;
        }
    }
}
