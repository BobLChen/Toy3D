using System.Collections;
using Toy3D.Core.Objects;

namespace Toy3D.Core.Serialization;

public sealed partial class ObjectSerializer
{
    /// <summary>Copy a subgraph with fresh identities. Internal references follow their clones.</summary>
    public IReadOnlyDictionary<Guid, EngineObject> CopyTo(IEnumerable<EngineObject> source, ObjectStore destination)
    {
        using var batch = destination.GuardMembership();
        int available = _maxObjects - destination.Count;
        bool known = source.TryGetNonEnumeratedCount(out int count);
        if (available < 0 || known && count > available)
            throw new InvalidDataException("Too many objects.");
        var input = known || available == int.MaxValue ? source.ToArray() : source.Take(available + 1).ToArray();
        if (input.Length > available) throw new InvalidDataException("Too many objects.");
        var copies = new Dictionary<Guid, EngineObject>(input.Length);
        if (input.Length == 0) return copies;
        if (input[0]?.Owner is not { } origin) throw new ArgumentException("Expected a live object.", nameof(source));
        using var read = origin == destination ? default : origin.BeginRead();
        int remaining = _maxElements;
        try
        {
            foreach (var item in input)
            {
                if (item?.Owner != origin || copies.ContainsKey(item.Id))
                    throw new ArgumentException("Expected distinct live objects from one store.", nameof(source));
                var copy = _registry.Get(item.GetType()).Factory();
                copy.Name = item.Name;
                batch.Attach(copy, Guid.NewGuid());
                copies.Add(item.Id, copy);
            }
            foreach (var item in input)
            {
                var copy = copies[item.Id];
                foreach (var field in _registry.Get(item.GetType()).StoredProperties)
                {
                    var value = field.GetValue(item);
                    if (field.ElementType != null && value is IList list)
                    {
                        if (list.Count > remaining) throw new InvalidDataException("Collection element limit exceeded.");
                        remaining -= list.Count;
                        var cloned = field.CloneCollection(list);
                        if (field.ElementType.IsAssignableTo(typeof(EngineObject)))
                            for (int i = 0; i < cloned.Count; i++) cloned[i] = Map(cloned[i]);
                        field.Restore(copy, cloned);
                    }
                    else field.Restore(copy, Map(value));
                }
            }
            batch.ActivateAll(copies.Values);
            return copies;
        }
        catch (Exception error)
        {
            List<Exception> cleanup = [];
            foreach (var item in copies.Values.Reverse())
                try { batch.Rollback(item); }
                catch (Exception release) { cleanup.Add(release); }
            if (cleanup.Count != 0) throw new AggregateException([error, .. cleanup]);
            throw;
        }

        object? Map(object? original)
        {
            if (original is not EngineObject reference) return original;
            if (reference.Owner != origin) throw new InvalidDataException("Foreign or dangling reference.");
            return copies.GetValueOrDefault(reference.Id) ?? (reference.Owner == destination ? reference : null);
        }
    }
}
