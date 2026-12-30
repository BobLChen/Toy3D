using System.Numerics;
using Toy3D.Assets;
using Toy3D.Core.Entities;
using Toy3D.Scenes;

namespace Toy3D.Rendering;

public sealed partial class SceneFrame
{
    private readonly record struct Prototype(MeshRenderer Renderer, MeshData Mesh, int Part, Matrix4x4 Transform,
        Matrix4x4 Previous, string Keywords);

    private readonly Dictionary<Guid, Prototype> _prototypes = [];

    // Consecutive instances of one prototype share all material and descriptor decisions.
    private (Guid Node, int Part, int Group, InstanceData Material) _entityMaterial;

    // Render extraction is ordered on the scene thread. Only simulation jobs write columns in parallel.
    private readonly record struct GatherEntities(SceneFrame Frame) : IEntityJob
    {
        public void Execute(EntityChunk chunk)
        {
            var visuals = chunk.Values<EntityVisual>();
            var ids = chunk.Entities;
            for (int i = 0; i < visuals.Length; i++)
            {
                ref readonly var visual = ref visuals[i];
                if (!Frame._prototypes.TryGetValue(visual.Prototype, out var source)) continue;
                if (!float.IsFinite(visual.Tint.LengthSquared())) throw new InvalidDataException("Invalid entity tint.");
                var current = visual.Current.Matrix * source.Transform;
                var previous = Frame.Coast == null ? current : visual.Previous.Matrix * source.Previous;
                int end = source.Part < 0 ? source.Mesh.Parts.Length : source.Part + 1;
                for (int part = Math.Max(0, source.Part); part < end; part++)
                    Frame.Add(visual.Prototype, source.Renderer, current, source.Mesh, part, visual.Tint,
                        previous, source.Keywords, entity: ids[i]);
            }
        }
    }
}
