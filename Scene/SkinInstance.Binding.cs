using Toy3D.Assets;

namespace Toy3D.Scenes;

internal sealed partial class SkinInstance
{
    // A single entry, local to one activation pass. No game objects, palettes,
    // asset leases or channel weights can escape one actor through this plan.
    internal sealed class BindingPlan
    {
        private sealed class Mesh
        {
            public readonly List<SkinCluster[]> Sources = [];
            public readonly List<ModelMorphChannel> Morphs = [];
            public ControlPointMap? Points;
            public MorphCurve[]? Curves;
            public int OffsetCount;
            public SkinCluster[]? Selected;
            public SkinDeformer? Deformer;

            public SkinCluster[] Resolve(Func<int, GameObject?> bone)
            {
                // Preserve the last usable deformer in connection order. An actor
                // can omit bones that exist on its siblings, including every bone.
                for (int i = Sources.Count - 1; i >= 0; i--)
                {
                    var group = Sources[i];
                    int count = 0;
                    foreach (var cluster in group)
                        if (bone(cluster.BoneElement) != null) count++;
                    if (count == 0) continue;
                    if (count == group.Length) return group;
                    return Array.FindAll(group, c => bone(c.BoneElement) != null);
                }
                return [];
            }
        }

        private readonly AssetCatalog _catalog;
        private readonly Guid _model;
        private readonly ModelSceneData _data;
        private readonly Dictionary<Guid, Mesh> _meshes = [];
        private readonly Dictionary<int, ModelMorphChannel> _channels = [];

        public BindingPlan(AssetManager assets, Guid model)
        {
            _catalog = assets.Catalog;
            _model = model;
            _data = assets.ReadFields(model, AssetKind.ModelScene, static f => ModelSceneData.Load(f));
            var definitions = _data.Morphs.ToDictionary(c => c.Element);
            var sources = _data.Connections.ToLookup(c => c.To, c => c.From);
            foreach (var link in _data.Connections)
            {
                var type = _data.Elements[link.From].Type;
                var target = _data.Elements[link.To];
                if (target.Type != ModelElementType.Mesh ||
                    type is not (ModelElementType.SkinDeformer or ModelElementType.BlendDeformer)) continue;
                if (!_meshes.TryGetValue(target.Asset, out var mesh)) _meshes.Add(target.Asset, mesh = new());
                if (type == ModelElementType.SkinDeformer)
                {
                    var clusters = sources[link.From].Select(i => _data.Elements[i])
                        .Where(e => e.Type == ModelElementType.SkinCluster)
                        .Select(e => assets.ReadFields(e.Asset, AssetKind.Skin, SkinCluster.Load)).ToArray();
                    mesh.Sources.Add(clusters);
                    continue;
                }
                foreach (int element in sources[link.From])
                {
                    if (!definitions.TryGetValue(element, out var channel)) continue;
                    mesh.Morphs.Add(channel);
                    _channels.TryAdd(element, channel);
                }
            }
        }

        public bool Matches(AssetManager assets, Guid model) => _model == model && _catalog == assets.Catalog;

        public void Bind(AssetManager assets, Func<int, GameObject?> bone, List<MeshFilter> filters,
            List<SkinInstance> result, Dictionary<int, MorphChannel> channels)
        {
            foreach (var (element, channel) in _channels)
                channels.Add(element, new(element, _data.Elements[element].Name, channel.Default));
            int budget = 8_000_000;
            Dictionary<Mesh, MorphSource>? sources = null;
            foreach (var filter in filters)
            {
                if (!_meshes.TryGetValue(filter.Mesh, out var mesh)) continue;
                var weights = mesh.Resolve(bone);
                if (weights.Length == 0 && mesh.Morphs.Count == 0) continue;
                if (filter.Node.Get<Cloth>() is { Enabled: true })
                    throw new InvalidDataException("Cloth and skin or morph animation require separate mesh filters.");

                mesh.Points ??= new(assets.ReadFields(filter.Mesh, AssetKind.Model, MeshData.LoadControlPoints));
                if (mesh.Curves == null)
                {
                    int before = budget;
                    var curves = new MorphCurve[mesh.Morphs.Count];
                    for (int i = 0; i < curves.Length; i++)
                        curves[i] = new(mesh.Morphs[i], mesh.Points, _data, assets, ref budget);
                    mesh.OffsetCount = before - budget;
                    mesh.Curves = curves;
                }
                else if ((budget -= mesh.OffsetCount) < 0)
                    throw new InvalidDataException("Too many morph offsets.");

                // Bound the number of cached variants even for many different partial skeletons.
                if (mesh.Deformer == null || !weights.AsSpan().SequenceEqual(mesh.Selected))
                {
                    mesh.Deformer = new(mesh.Points, weights);
                    mesh.Selected = weights;
                }
                MorphSource? source = null;
                if (mesh.Curves.Length != 0)
                {
                    sources ??= [];
                    if (!sources.TryGetValue(mesh, out source))
                        sources.Add(mesh, source = new(mesh.Curves, channels));
                }
                result.Add(new(assets, filter, weights, bone, mesh.Deformer, source));
            }
        }
    }
}
