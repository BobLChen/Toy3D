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
    private readonly record struct InstanceMaterial(int Group, Vector4 Tint, Vector2 Tiling,
        Vector2 Surface, Vector3 Emission, float Dissolve, bool Transparent, float Exposure)
    {
        public Vector4 Color(Vector4 instance)
        {
            var result = Tint * instance;
            return Exposure == 1 ? result : result * new Vector4(Exposure, Exposure, Exposure, 1);
        }
    }

    private readonly Dictionary<(Guid Node, int Part), InstanceMaterial> _instanceMaterials = [];
    private bool CanReuseMaterial => Trace == null && Coast?.Rays != true &&
        Coast?.World.DebugFeature is not (RenderFeature.WorldStreaming or RenderFeature.WorldPartition);

    private void AddInstance(Guid node, MeshRenderer renderer, MeshData mesh, int part, Vector4 tint,
        in Matrix4x4 model, in Matrix4x4 previous, string keywords, bool reusable, EntityId entity = default)
    {
        if (reusable && _instanceMaterials.TryGetValue((node, part), out var basis))
        {
            var bounds = mesh.Bounds[part].Transform(model);
            bool visible = IsVisible(bounds);
            if (!visible)
            {
                Culled++;
                if (basis.Transparent || Coast == null || !InShadowRange(bounds)) return;
            }
            var data = new InstanceData(model, basis.Color(tint), basis.Tiling)
            {
                Previous = Coast == null ? default : previous,
                Surface = basis.Surface,
                Emission = basis.Emission,
                Dissolve = basis.Dissolve,
            };
            (basis.Transparent ? _transparent : visible ? _visible : _casters).Add(
                new(basis.Group, node, data, bounds, null, entity));
            if (visible) Triangles += mesh.Parts[part].IndexCount / 3;
            return;
        }
        Add(node, renderer, model, mesh, part, tint, previous, keywords, entity: entity, reusable: reusable);
    }

    // Render extraction is ordered on the scene thread. Only simulation jobs write columns in parallel.
    private readonly record struct GatherEntities(SceneFrame Frame) : IEntityJob
    {
        public void Execute(EntityChunk chunk)
        {
            var visuals = chunk.Values<EntityVisual>();
            var ids = chunk.Entities;
            bool history = Frame.Coast != null;
            bool reusable = Frame.CanReuseMaterial;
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
                        Frame.AddInstance(node, source.Renderer, source.Mesh, part, visual.Tint,
                            in current, in previous, source.Keywords, reusable, ids[i]);
                } while (++i < visuals.Length && visuals[i].Prototype == node);
            }
        }
    }
}
