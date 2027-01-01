using System.Collections;
using Toy3D.Core.Objects;
using Toy3D.Core.Reflection;

namespace Toy3D.Scenes;

public sealed partial class SceneWorld
{
    private readonly Dictionary<Type, EnginePropertyInfo[]> _referenceFields = [];
    private readonly Dictionary<Component, EnginePropertyInfo[]> _referenceOwners = new(ReferenceEqualityComparer.Instance);

    private void IndexReferences(Component part)
    {
        // Node is structural. Timeline cuts and mesh materials have their own removal rules.
        if (part is Transform or Timeline or MeshRenderer) return;
        var type = part.GetType();
        if (!_referenceFields.TryGetValue(type, out var fields))
        {
            fields = Schema.Types.Get(type).Properties.Where(static property =>
                property.MemberName != nameof(Component.Node) && !(property.ReadOnly && property.Transient) &&
                typeof(EngineObject).IsAssignableFrom(property.ElementType ?? property.ValueType)).ToArray();
            _referenceFields.Add(type, fields);
        }
        if (fields.Length != 0) _referenceOwners.Add(part, fields);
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
