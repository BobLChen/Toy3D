using System.Collections;
using Toy3D.Core.Objects;
using Toy3D.Core.Reflection;

namespace Toy3D.Scenes;

public sealed partial class SceneWorld
{
    private readonly record struct ReferenceFields(EnginePropertyInfo[] Scene, EnginePropertyInfo[] Materials);
    private readonly Dictionary<Type, ReferenceFields> _referenceFields = [];
    private readonly Dictionary<Component, EnginePropertyInfo[]> _materialOwners = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<Component, EnginePropertyInfo[]> _referenceOwners = new(ReferenceEqualityComparer.Instance);

    private void IndexReferences(Component part)
    {
        // Node is structural. Timeline cuts and mesh materials have their own removal rules.
        if (part is Transform or Timeline or MeshRenderer) return;
        var type = part.GetType();
        if (!_referenceFields.TryGetValue(type, out var fields))
        {
            var links = Schema.Types.Get(type).Properties.Where(static property =>
                property.MemberName != nameof(Component.Node) && !(property.ReadOnly && property.Transient) &&
                typeof(EngineObject).IsAssignableFrom(property.ElementType ?? property.ValueType)).ToArray();
            fields = new(
                Array.FindAll(links, static p => (p.ElementType ?? p.ValueType) != typeof(Material)),
                Array.FindAll(links, static p => (p.ElementType ?? p.ValueType).IsAssignableFrom(typeof(Material))));
            _referenceFields.Add(type, fields);
        }
        if (fields.Scene.Length != 0) _referenceOwners.Add(part, fields.Scene);
        if (fields.Materials.Length != 0) _materialOwners.Add(part, fields.Materials);
    }

    private HashSet<EngineObject>? SnapshotExclusions()
    {
        var omitted = Streaming.TemporaryObjects();
        if (_prefabMaterials.Count == 0) return omitted;

        // Only owned prefab resources are temporary. A persistent renderer or script
        // may still need one after a cell unloads, even through a collection.
        omitted ??= new(ReferenceEqualityComparer.Instance);
        omitted.UnionWith(_prefabMaterials);
        using var read = _store.BeginRead();
        foreach (var renderer in Components<MeshRenderer>())
            if (renderer.Material is { } material && !omitted.Contains(renderer)) omitted.Remove(material);
        foreach (var (owner, fields) in _materialOwners)
            if (!omitted.Contains(owner))
                omitted.ExceptWith(MaterialReferences(owner, fields, storedOnly: true));
        return omitted.Count == 0 ? null : omitted;
    }

    // Consume under the source store's membership guard. Persistent references travel
    // with a prefab. Live transient references also retain materials until released.
    private IEnumerable<Material> ReferencedMaterials(List<GameObject> nodes, bool storedOnly = false)
    {
        foreach (var node in nodes)
        {
            if (node.Get<MeshRenderer>()?.Material is { } surface) yield return surface;
            if (_materialOwners.Count == 0) continue;
            for (int i = 0; i < node.Components.Count; i++)
            {
                var part = node.Components[i];
                if (!_materialOwners.TryGetValue(part, out var fields)) continue;
                foreach (var material in MaterialReferences(part, fields, storedOnly)) yield return material;
            }
        }
    }

    private static IEnumerable<Material> MaterialReferences(Component part, EnginePropertyInfo[] fields, bool storedOnly)
    {
        foreach (var property in fields)
        {
            if (storedOnly && property.Transient) continue;
            var value = property.GetValue(part);
            if (value is Material direct) yield return direct;
            if (value is IList list)
                for (int j = 0; j < list.Count; j++)
                    if (list[j] is Material material) yield return material;
        }
    }

    private readonly record struct EditReference(Component Owner, EnginePropertyInfo Property, object Before, object? After);

    // Read current values, never cached targets: scripts can change them without notifying the scene.
    // Required links are checked before changing any field, camera cut, joint or scene membership.
    private void ClearReferences(Component? single, GameObject? root, HashSet<GameObject>? selection)
    {
        if (_referenceOwners.Count == 0) return;
        using var guard = _store.GuardMembership();
        List<EditReference>? edits = null;
        foreach (var (owner, fields) in _referenceOwners)
        {
            if (Removing(owner)) continue;
            foreach (var property in fields)
            {
                if (single != null && !(property.ElementType ?? property.ValueType).IsInstanceOfType(single)) continue;
                var value = property.GetValue(owner);
                if (value is EngineObject target && Removing(target))
                {
                    if (property.ReadOnly || !property.AllowsNull) throw InUse(owner, property);
                    (edits ??= []).Add(new(owner, property, value, null));
                }
                else if (value is IList list)
                {
                    IList? replacement = null;
                    for (int i = 0; i < list.Count; ++i)
                    {
                        if (list[i] is not EngineObject element || !Removing(element)) continue;
                        if (property.ReadOnly || !property.AllowsNullElements) throw InUse(owner, property);
                        // Preserve slot numbers and leave any shared collection unchanged.
                        replacement ??= property.CloneCollection(list);
                        replacement[i] = null;
                    }
                    if (replacement != null) (edits ??= []).Add(new(owner, property, list, replacement));
                }
            }
        }
        if (edits == null) return;
        int applied = 0;
        try
        {
            foreach (var edit in edits)
            {
                ++applied; // A script setter may write the value before throwing.
                edit.Property.SetValue(edit.Owner, edit.After);
            }
        }
        catch (Exception failure)
        {
            List<Exception>? errors = null;
            while (applied > 0)
            {
                var edit = edits[--applied];
                try { edit.Property.SetValue(edit.Owner, edit.Before); }
                catch (Exception rollback) { (errors ??= [failure]).Add(rollback); }
            }
            if (errors != null) throw new AggregateException("Scene reference rollback failed.", errors);
            throw;
        }
        foreach (var edit in edits)
            if (edit.Owner is Joint joint) joint.Enabled = false;

        bool Removing(EngineObject value)
        {
            if (single != null) return ReferenceEquals(value, single);
            var node = value is Component component ? component.Node : value as GameObject;
            return node != null && (selection?.Contains(node) ?? IsDescendant(node, root!));
        }

        static InvalidOperationException InUse(Component owner, EnginePropertyInfo property) =>
            new($"Cannot delete target of {owner.Node.Name}/{owner.Name}.{property.Name}. Reassign the reference first.");
    }
}
