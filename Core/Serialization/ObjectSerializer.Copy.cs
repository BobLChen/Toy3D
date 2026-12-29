using System.Collections;
using Toy3D.Core.Objects;

namespace Toy3D.Core.Serialization;

public sealed partial class ObjectSerializer
{
    /// <summary>Copy a subgraph with fresh identities. Internal references follow their clones.</summary>
    public IReadOnlyDictionary<Guid, EngineObject> CopyTo(IEnumerable<EngineObject> source, ObjectStore destination)
    {
        destination.CheckWritable();
        var input = source.ToArray();
        if (input.Length > _maxObjects - destination.Count) throw new InvalidDataException("Too many objects.");
        var copies = new Dictionary<Guid, EngineObject>();
        try
        {
            foreach (var item in input)
            {
                if (!item.IsAlive || item.Owner != input[0].Owner || copies.ContainsKey(item.Id))
                    throw new ArgumentException("Expected distinct live objects from one store.", nameof(source));
                var copy = _registry.Get(item.GetType()).Factory();
                copy.Name = item.Name;
                destination.Attach(copy, Guid.NewGuid());
                copies.Add(item.Id, copy);
            }
            foreach (var item in input)
            {
                var copy = copies[item.Id];
                foreach (var field in _registry.Get(item.GetType()).Properties)
                {
                    if (field.Transient) continue;
                    var value = field.GetValue(item);
                    if (field.ElementType != null && value is IList list)
                    {
                        var cloned = field.ValueType.IsArray ? Array.CreateInstance(field.ElementType, list.Count) :
                            (IList)Activator.CreateInstance(field.ValueType)!;
                        for (int i = 0; i < list.Count; i++)
                            if (cloned.IsFixedSize) cloned[i] = Map(list[i]);
                            else cloned.Add(Map(list[i]));
                        field.Restore(copy, cloned);
                    }
                    else field.Restore(copy, Map(value));
                }
            }
            destination.ActivateAll(copies.Values);
            return copies;
        }
        catch (Exception error)
        {
            List<Exception> cleanup = [];
            foreach (var item in copies.Values.Reverse())
                try { destination.Destroy(item); }
                catch (Exception release) { cleanup.Add(release); }
            if (cleanup.Count != 0) throw new AggregateException([error, .. cleanup]);
            throw;
        }

        object? Map(object? original)
        {
            if (original is not EngineObject reference) return original;
            if (reference.Owner != input[0].Owner) throw new InvalidDataException("Foreign or dangling reference.");
            return copies.GetValueOrDefault(reference.Id) ?? (reference.Owner == destination ? reference : null);
        }
    }
}
