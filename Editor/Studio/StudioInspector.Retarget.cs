using System.Globalization;
using Avalonia.Controls;
using Toy3D.Assets;
using Toy3D.Assets.Build;
using static Toy3D.Editor.Studio.StudioUI;

namespace Toy3D.Editor.Studio;

internal sealed partial class StudioInspector
{
    private void Retarget(StackPanel body, AssetRecord clip)
    {
        var assets = Studio.Assets;
        var source = assets.Catalog.Dependents(clip.Id).FirstOrDefault(a => a.Kind == AssetKind.ModelScene);
        if (source == null) return;
        var targets = assets.Catalog.Entries.Where(a => a.Kind == AssetKind.ModelScene && a.Id != source.Id)
            .OrderBy(a => a.Path).ToArray();
        var panel = Group(body, "Retarget animation", "Hierarchy");
        panel.Tag = "Retarget panel";
        panel.Children.Add(Note($"From {source.Path}"));
        if (targets.Length == 0)
        {
            panel.Children.Add(Note("Import a second FBX to transfer this take."));
            return;
        }

        var settings = new StackPanel { Spacing = 5 };
        var choice = Choice(["Choose a model", .. targets.Select(t => t.Path)], 0, i =>
        {
            settings.Children.Clear();
            if (i > 0) Studio.Guard(() => Configure(targets[i - 1]));
        });
        choice.Tag = "Retarget model";
        panel.Children.Add(Field("Target", choice));
        panel.Children.Add(settings);

        void Configure(AssetRecord model)
        {
            var from = AnimationRetargeter.ReadRig(assets, source.Id);
            var to = AnimationRetargeter.ReadRig(assets, model.Id);
            using var lease = assets.AcquireAnimation(clip.Id);
            var map = AnimationRetargeter.Match(from, to, lease.Value);
            var animated = AnimationRetargeter.Animated(lease.Value);
            var translations = lease.Value.Tracks.Where(t => t.Type == TrackType.Position && t.Keys.Length > 0)
                .Select(t => t.Element).Distinct().ToArray();
            if (animated.Length == 0 || animated.Any(i => (uint)i >= from.Elements.Length))
                throw new InvalidDataException("This take has no compatible transform channels.");
            static string Name(ModelSceneData data, int element) =>
                $"{(string.IsNullOrWhiteSpace(data.Elements[element].Name) ? "Root" : data.Elements[element].Name)}  ·  {element}";
            var targetNames = to.Nodes.Select(n => Name(to, n.Element)).ToArray();
            var count = Note("");
            void RefreshCount() => count.Text = $"{map.Count} / {animated.Length} animated joints mapped";
            RefreshCount();
            settings.Children.Add(count);
            var row = new StackPanel();
            void ShowPair(int index)
            {
                int id = animated[index];
                row.Children.Clear();
                int linked = map.TryGetValue(id, out int value) ? Array.FindIndex(to.Nodes, n => n.Element == value) : -1;
                var pick = Choice(["Skip", .. targetNames], linked + 1, j =>
                {
                    if (j == 0) map.Remove(id);
                    else map[id] = to.Nodes[j - 1].Element;
                    RefreshCount();
                });
                pick.Tag = "Retarget joint";
                row.Children.Add(Field("Target joint", pick));
            }

            var joint = Choice(animated.Select(i => Name(from, i)).ToArray(), 0, ShowPair);
            joint.Tag = "Retarget source joint";
            settings.Children.Add(Field("Source joint", joint));
            settings.Children.Add(row);
            ShowPair(0);
            int motion = -1;
            var scale = Input("1", _ => { });
            scale.Tag = "Retarget scale";
            scale.IsEnabled = false;
            var root = Choice(["In place", .. translations.Select(i => Name(from, i))], 0, i =>
            {
                motion = i == 0 ? -1 : translations[i - 1];
                scale.IsEnabled = motion >= 0;
            });
            root.Tag = "Retarget motion";
            settings.Children.Add(Field("Motion joint", root));
            settings.Children.Add(Field("Motion scale", scale));
            settings.Children.Add(Note("Retains joint lengths and key timing. Only the motion joint transfers translation."));
            var path = Input($"Animations/{Path.GetFileNameWithoutExtension(model.Path)}-Take.anim", _ => { });
            path.Tag = "Retarget path";
            settings.Children.Add(Field("New asset", path));
            var bake = ActionButton("Bake animation", () => Studio.Guard(() =>
            {
                if (new[] { source, model, clip }.Any(a => assets.Catalog[a.Id].Revision != a.Revision))
                    throw new InvalidOperationException("Model or animation changed. Select the clip again.");
                using var selected = assets.AcquireAnimation(clip.Id);
                var result = AnimationRetargeter.Bake(from, to, selected.Value, map, motion,
                    motion < 0 ? 1 : float.Parse(scale.Text!, CultureInfo.InvariantCulture));
                string relative = ProjectPaths.Normalize(path.Text!.Trim());
                AnimationRetargeter.Save(Studio.Project!, result, relative);
                Studio.Rebuild();
                Studio.Inspect(assets.Catalog[relative]);
            }), "Ready", true);
            bake.Tag = "Bake animation";
            settings.Children.Add(bake);
        }
    }
}
