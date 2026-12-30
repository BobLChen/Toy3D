using System.Numerics;
using System.Text.Json;

namespace Toy3D.Assets.Build;

/// <summary>Offline FK transfer between hierarchies with corresponding joints. IDs are document-local element indices.</summary>
public static class AnimationRetargeter
{
    private readonly record struct Joint(ModelNode Node, int Parent, Quaternion ParentRotation, Matrix4x4 ParentWorld);

    private static Dictionary<int, Joint> Rig(ModelSceneData data)
    {
        var joints = new Dictionary<int, Joint>();
        var rotation = new Quaternion[data.Nodes.Length];
        var world = new Matrix4x4[data.Nodes.Length];
        for (int i = 0; i < data.Nodes.Length; i++)
        {
            var n = data.Nodes[i];
            if (n.Parent < -1 || n.Parent >= i || (uint)n.Element >= data.Elements.Length ||
                !(n.Rotation.LengthSquared() > 1e-12f && float.IsFinite(n.Rotation.LengthSquared())))
                throw new InvalidDataException("Invalid rig hierarchy or bind rotation.");
            var parentRotation = n.Parent < 0 ? Quaternion.Identity : rotation[n.Parent];
            var parentWorld = n.Parent < 0 ? Matrix4x4.Identity : world[n.Parent];
            var rest = Quaternion.Normalize(n.Rotation);
            rotation[i] = Quaternion.Normalize(parentRotation * rest);
            world[i] = Matrix4x4.CreateScale(n.Scale) * Matrix4x4.CreateFromQuaternion(rest) *
                Matrix4x4.CreateTranslation(n.Position) * parentWorld;
            int parent = n.Parent < 0 ? -1 : data.Nodes[n.Parent].Element;
            if (!joints.TryAdd(n.Element, new(n with { Rotation = rest }, parent, parentRotation, parentWorld)))
                throw new InvalidDataException("Duplicate rig node.");
        }
        return joints;
    }

    public static int[] Animated(ModelAnimation clip) => clip.Tracks
        .Where(t => t.Type is TrackType.Rotation or TrackType.Position && t.Keys.Length > 0)
        .Select(t => t.Element).Distinct().ToArray();

    // Never guess between two nodes with the same name. Leave those pairs for the user.
    public static Dictionary<int, int> Match(ModelSceneData source, ModelSceneData target, ModelAnimation clip)
    {
        static Dictionary<string, int> Names(ModelSceneData model)
        {
            var names = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var node in model.Nodes)
            {
                var name = model.Elements[node.Element].Name;
                name = name[(name.LastIndexOf(':') + 1)..].Trim();
                if (name.Length != 0 && !names.TryAdd(name, node.Element)) names[name] = -1;
            }
            return names;
        }
        var animated = Animated(clip).ToHashSet();
        var targets = Names(target);
        var map = new Dictionary<int, int>();
        foreach (var (key, from) in Names(source))
            if (from >= 0 && animated.Contains(from) && targets.TryGetValue(key, out int to) && to >= 0)
                map.Add(from, to);
        return map;
    }

    public static ModelAnimation Bake(ModelSceneData source, ModelSceneData target, ModelAnimation clip,
        IReadOnlyDictionary<int, int> links, int motion = -1, float translationScale = 1)
    {
        if (translationScale is not (> 0 and <= 1000) || motion < -1 || motion >= 0 && !links.ContainsKey(motion))
            throw new InvalidDataException("Select a mapped motion joint and a positive scale up to 1000.");
        var from = Rig(source);
        var to = Rig(target);
        var targets = new HashSet<int>();
        foreach (var (a, b) in links)
            if (!from.ContainsKey(a) || !to.ContainsKey(b) || !targets.Add(b))
                throw new InvalidDataException("Retargeting requires a one-to-one map of existing nodes.");
        foreach (var (a, b) in links)
        {
            // Extra unanimated helpers are fine. Parent motion must be inherited from the corresponding joint.
            int p = from[a].Parent, q = to[b].Parent;
            while (p >= 0 && !links.ContainsKey(p)) p = from[p].Parent;
            while (q >= 0 && !targets.Contains(q)) q = to[q].Parent;
            if ((p < 0 ? -1 : links[p]) != q)
                throw new InvalidDataException($"Mapped ancestry differs at {source.Elements[a].Name}.");
        }

        var output = new List<ModelTrack>();
        var channels = new HashSet<(int, TrackType)>();
        int remaining = 1_000_000;
        foreach (var track in clip.Tracks)
        {
            if (!links.TryGetValue(track.Element, out int id) || track.Keys.Length == 0 ||
                !(track.Type == TrackType.Rotation || track.Type == TrackType.Position && track.Element == motion)) continue;
            if (!channels.Add((id, track.Type)) || (remaining -= track.Keys.Length) < 0)
                throw new InvalidDataException("Duplicate channel or more than one million output keys.");
            var a = from[track.Element];
            var b = to[id];
            var keys = new ModelKey[track.Keys.Length];
            if (track.Type == TrackType.Rotation)
            {
                // Change the source rest-relative rotation into the target parent's rest frame.
                // Constant unit factors on each side preserve slerp and the original key times.
                var basis = Quaternion.Normalize(Quaternion.Conjugate(b.ParentRotation) * a.ParentRotation);
                var right = Quaternion.Conjugate(a.Node.Rotation) * Quaternion.Conjugate(basis) * b.Node.Rotation;
                for (int i = 0; i < keys.Length; ++i)
                {
                    var key = track.Keys[i];
                    var v = key.Value;
                    var q = Quaternion.Normalize(basis * new Quaternion(v.X, v.Y, v.Z, v.W) * right);
                    if (!float.IsFinite(q.LengthSquared())) throw new InvalidDataException("Invalid rotation key.");
                    keys[i] = key with { Value = new(q.X, q.Y, q.Z, q.W) };
                }
            }
            else
            {
                if (!Matrix4x4.Invert(b.ParentWorld, out var inverse))
                    throw new InvalidDataException("Singular target bind transform.");
                var change = a.ParentWorld * inverse;
                for (int i = 0; i < keys.Length; ++i)
                {
                    var key = track.Keys[i];
                    var v = key.Value;
                    var delta = new Vector3(v.X, v.Y, v.Z) - a.Node.Position;
                    var point = b.Node.Position + Vector3.TransformNormal(delta, change) * translationScale;
                    if (!float.IsFinite(point.LengthSquared())) throw new InvalidDataException("Invalid translation key.");
                    keys[i] = key with { Value = new(point, 0) };
                }
            }
            output.Add(track with { Element = id, Keys = keys });
        }
        if (output.Count == 0 || motion >= 0 && !channels.Contains((links[motion], TrackType.Position)))
            throw new InvalidDataException("No compatible tracks or missing translation on the motion joint.");
        return new(clip.Start, clip.End, output.ToArray()) { Events = [.. clip.Events] };
    }

    public static void Save(ProjectPaths paths, ModelAnimation baked, string relative)
    {
        if (!relative.EndsWith(".anim", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Choose a new .anim asset.");
        string file = ProjectPaths.Resolve(paths.Sources, relative);
        if (File.Exists(file) || File.Exists(file + ".meta")) throw new IOException("Choose a new animation name.");
        var bytes = JsonSerializer.SerializeToUtf8Bytes(baked, new JsonSerializerOptions(ProjectPaths.Json)
        {
            IncludeFields = true, WriteIndented = false, IgnoreReadOnlyProperties = true,
        });
        if (bytes.Length > ProjectPaths.MaxFile) throw new InvalidDataException("Animation exceeds the project file limit.");
        _ = ModelAnimation.Parse(bytes);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        ProjectPaths.WriteAtomic(file, bytes, overwrite: false);
    }

    public static ModelSceneData ReadRig(AssetManager assets, Guid id) =>
        assets.ReadFields(id, AssetKind.ModelScene, f => ModelSceneData.Load(f, includeConnections: false));

    public static AssetRecord Export(ProjectPaths paths, string source, string take, string target, string output,
        string? motion = null, float scale = 1)
    {
        var builder = new ProjectBuilder(paths);
        builder.Build();
        using var assets = new AssetManager(paths, 0);
        var a = ReadRig(assets, assets.Catalog[source].Id);
        var b = ReadRig(assets, assets.Catalog[target].Id);
        var clips = a.Elements.Where(e => e.Type == ModelElementType.AnimationStack && e.Name == take).ToArray();
        if (clips.Length != 1) throw new InvalidDataException("Select a unique source animation stack by name.");
        using var lease = assets.AcquireAnimation(clips[0].Asset);
        var matches = Match(a, b, lease.Value);
        int root = -1;
        if (motion != null)
        {
            int[] named = matches.Keys.Where(i => a.Elements[i].Name == motion).ToArray();
            if (named.Length != 1) throw new InvalidDataException("Select a uniquely matched motion joint.");
            root = named[0];
        }
        var baked = Bake(a, b, lease.Value, matches, root, scale);
        Save(paths, baked, output);
        return builder.Build().Catalog[output];
    }
}
