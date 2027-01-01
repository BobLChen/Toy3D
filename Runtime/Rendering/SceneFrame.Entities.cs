using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Toy3D.Assets;
using Toy3D.Core.Entities;
using Toy3D.Scenes;

namespace Toy3D.Rendering;

public sealed partial class SceneFrame
{
    private readonly record struct Prototype(MeshRenderer Renderer, MeshData Mesh, int Part, Matrix4x4 Transform,
        Matrix4x4 Previous, string Keywords)
    {
        internal readonly bool Local = Transform.IsIdentity;
        internal readonly bool PreviousLocal = Previous.IsIdentity;
    }

    private readonly Dictionary<Guid, Prototype> _prototypes = [];

    // Only submitted parts acquire a material. Interleaved prototypes can share a draw
    // group while retaining distinct per-instance constants for the current build.
    private readonly record struct EntityMaterial(int Group, Vector4 Tint, Vector2 Tiling,
        Vector2 Surface, Vector3 Emission, float Dissolve, bool Transparent);
    private readonly Dictionary<(Guid Node, int Part), EntityMaterial> _entityMaterials = [];

    private void AddEntity(in Prototype source, int part, in EntityVisual visual, EntityId id,
        in Matrix4x4 model, in Matrix4x4 previous, bool reusable)
    {
        if (reusable && _entityMaterials.TryGetValue((visual.Prototype, part), out var basis))
        {
            var bounds = source.Mesh.Bounds[part].Transform(model);
            bool visible = IsVisible(bounds);
            if (!visible)
            {
                Culled++;
                if (basis.Transparent || Coast == null || !InShadowRange(bounds)) return;
            }
            var data = new InstanceData(model, basis.Tint * visual.Tint, basis.Tiling)
            {
                Previous = previous,
                Surface = basis.Surface,
                Emission = basis.Emission,
                Dissolve = basis.Dissolve,
            };
            (basis.Transparent ? _transparent : visible ? _visible : _casters).Add(
                new(basis.Group, visual.Prototype, data, bounds, null, id));
            if (visible) Triangles += source.Mesh.Parts[part].IndexCount / 3;
            return;
        }
        Add(visual.Prototype, source.Renderer, model, source.Mesh, part, visual.Tint,
            previous, source.Keywords, entity: id, reusable: reusable);
    }

    // Render extraction is ordered on the scene thread. Only simulation jobs write columns in parallel.
    private readonly record struct GatherEntities(SceneFrame Frame) : IEntityJob
    {
        public void Execute(EntityChunk chunk)
        {
            var visuals = chunk.Values<EntityVisual>();
            var ids = chunk.Entities;
            bool history = Frame.Coast != null;
            bool reusable = Frame.Trace == null && Frame.Coast?.Rays != true &&
                Frame.Coast?.World.DebugFeature is not (RenderFeature.WorldStreaming or RenderFeature.WorldPartition);
            for (int i = 0; i < visuals.Length;)
            {
                var node = visuals[i].Prototype;
                ref readonly var source = ref CollectionsMarshal.GetValueRefOrNullRef(Frame._prototypes, node);
                if (Unsafe.IsNullRef(in source)) { i++; continue; }
                int start = Math.Max(0, source.Part);
                int end = source.Part < 0 ? source.Mesh.Parts.Length : start + 1;
                do
                {
                    ref readonly var visual = ref visuals[i];
                    if (!float.IsFinite(visual.Tint.LengthSquared())) throw new InvalidDataException("Invalid entity tint.");
                    var current = visual.Current.Matrix;
                    if (!source.Local) current *= source.Transform;
                    Matrix4x4 previous = default;
                    if (history)
                    {
                        previous = visual.Previous.Matrix;
                        if (!source.PreviousLocal) previous *= source.Previous;
                    }
                    for (int part = start; part < end; part++)
                        Frame.AddEntity(in source, part, in visual, ids[i], in current, in previous, reusable);
                } while (++i < visuals.Length && visuals[i].Prototype == node);
            }
        }
    }
}
