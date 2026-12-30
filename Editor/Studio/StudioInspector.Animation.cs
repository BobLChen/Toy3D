using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Toy3D.Assets;
using Toy3D.Scenes;
using static Toy3D.Editor.Studio.StudioUI;
using static Toy3D.Editor.Theme.Palette;

namespace Toy3D.Editor.Studio;

internal sealed partial class StudioInspector
{
    private void ClipFields(StackPanel group, TimelineTrack track)
    {
        for (int i = 0; i < track.ClipCount; i++)
        {
            int index = i;
            var clip = track.ClipAt(index);
            var name = Studio.Assets.Catalog.TryGet(clip.Asset, out var asset) ? Path.GetFileName(asset.Path) : "Missing";
            var row = new Grid { ColumnDefinitions = new("*,Auto"), Margin = new(0, 5, 0, 0) };
            var caption = Note($"{clip.Kind}    ·    {name}");
            caption.Foreground = clip.Kind == AssetKind.Audio ? Green : Purple;
            row.Children.Add(caption);
            var remove = IconButton("Minus", "Remove this clip", () => Studio.Edit(_ => track.RemoveClip(index)));
            remove.Tag = $"Remove clip {index}";
            Grid.SetColumn(remove, 1);
            row.Children.Add(remove);
            group.Children.Add(row);
            void Number(string field, double value, Func<double, TimelineClip> update)
            {
                var box = Input(value.ToString("0.######", CultureInfo.InvariantCulture), text => Studio.Edit(_ =>
                {
                    var next = update(double.Parse(text, CultureInfo.InvariantCulture));
                    if (asset != null && next.Offset + next.Length > StudioTimeline.MediaDuration(Studio.Assets, asset) + 1e-6)
                        throw new InvalidOperationException("Trim the length or reduce the source offset.");
                    track.EditClip(index, next);
                }));
                box.Tag = $"Clip {index} {field}";
                group.Children.Add(Field(field, box));
            }
            Number("Start", clip.Start, x => clip with { Start = x });
            Number("Length", clip.Length, x => clip with { Length = x });
            Number("Source in", clip.Offset, x => clip with { Offset = x });
        }
    }

    private void BlendTree(StackPanel group, AnimationPlayer player)
    {
        var clips = Studio.Assets.Catalog.Entries.Where(a => a.Kind == AssetKind.Animation)
            .OrderBy(a => a.Path, StringComparer.OrdinalIgnoreCase).ToArray();
        var ids = player.BlendClips;
        var values = player.Thresholds;
        if (ids.Length == 0)
        {
            var create = ActionButton("Create 1D blend tree", () => Studio.Edit(_ =>
            {
                var first = player.Clip == Guid.Empty ? clips[0].Id : player.Clip;
                var second = player.MovingClip == Guid.Empty ? clips.FirstOrDefault(a => a.Id != first)?.Id ?? first : player.MovingClip;
                player.BlendClips = [first, second];
                player.Thresholds = [0, 1];
            }), "Plus");
            create.IsEnabled = clips.Length > 0;
            group.Children.Add(create);
            var pad = ActionButton("Create 2D blend tree", () => Studio.Edit(_ =>
            {
                var motion = new[] { player.Clip, player.MovingClip }.Concat(clips.Select(c => c.Id))
                    .Where(id => id != Guid.Empty).Distinct().ToArray();
                player.BlendPoints = [new(0, 0), new(1, 0), new(0, 1), new(-1, 0), new(0, -1)];
                player.BlendClips = player.BlendPoints.Select((_, i) => motion[i % motion.Length]).ToArray();
            }), "Plus");
            pad.Tag = "Create 2D blend tree";
            pad.IsEnabled = clips.Length > 0;
            group.Children.Add(pad);
            return;
        }
        if (player.TwoDimensional)
        {
            BlendPad(group, player, clips);
            return;
        }

        if (player.MotionMatching) group.Children.Add(Note("Each clip has a target speed. Root −1 uses these speeds for in-place animation."));
        else group.Children.Add(new Weights(values) { Value = player.Parameter });
        var paths = clips.Select(a => a.Path).ToArray();
        for (int i = 0; i < ids.Length; i++)
        {
            int at = i;
            var threshold = Input(values[at].ToString("G", CultureInfo.InvariantCulture), text => Studio.Edit(_ =>
            {
                var value = float.Parse(text, CultureInfo.InvariantCulture);
                var sorted = ids.Select((id, j) => (id, threshold: at == j ? value : values[j]))
                    .OrderBy(entry => entry.threshold).ToArray();
                player.Thresholds = sorted.Select(e => e.threshold).ToArray();
                player.BlendClips = sorted.Select(e => e.id).ToArray();
            }));
            threshold.Tag = $"Threshold {at}";
            ToolTip.SetTip(threshold, "Threshold");
            var pick = Choice(paths, Array.FindIndex(clips, a => a.Id == ids[at]), index =>
                Studio.Edit(_ => player.BlendClips[at] = clips[index].Id));
            var remove = IconButton("Minus", "Remove clip", () => Studio.Edit(_ =>
            {
                player.BlendClips = ids.Where((_, j) => j != at).ToArray();
                player.Thresholds = values.Where((_, j) => j != at).ToArray();
            }));
            remove.IsEnabled = ids.Length > 2;
            Grid.SetColumn(pick, 1);
            Grid.SetColumn(remove, 2);
            group.Children.Add(new Grid
            {
                ColumnDefinitions = new("65,*,Auto"), ColumnSpacing = 4,
                Children = { threshold, pick, remove },
            });
        }
        var add = ActionButton("Add clip", () => Studio.Edit(_ =>
        {
            player.BlendClips = [.. ids, clips.FirstOrDefault(a => !ids.Contains(a.Id))?.Id ?? ids[^1]];
            player.Thresholds = [.. values, values[^1] + Math.Max(1, values[^1] - values[^2])];
        }), "Plus");
        add.Tag = "Add blend clip";
        add.IsEnabled = ids.Length < AnimationPlayer.MaxBlendClips;
        var clear = ActionButton("Single clip", () => Studio.Edit(_ =>
        {
            player.Clip = ids[0];
            player.MovingClip = Guid.Empty;
            player.BlendClips = [];
            player.Thresholds = [];
            player.MotionMatching = false;
        }));
        Grid.SetColumn(clear, 1);
        group.Children.Add(new Grid { ColumnDefinitions = new("*,*"), ColumnSpacing = 5, Children = { add, clear } });
    }

    private Action PreviewBlend(StackPanel group, AnimationPlayer player)
    {
        if (player.TwoDimensional) return PreviewPad(group, player);
        var session = Studio;
        var thresholds = player.Thresholds;
        var weights = new Weights(thresholds);
        var summary = Note("");
        var value = new Slider
        {
            Minimum = thresholds[0], Maximum = thresholds[^1], Value = player.CurrentParameter, Tag = "Blend parameter",
        };
        bool updating = false;
        value.ValueChanged += (_, _) =>
        {
            if (updating || !player.IsAlive || !player.Blending) return;
            session.Guard(() => { player.OverrideParameter((float)value.Value); session.Redraw(); });
        };
        var chart = AddMotionChart(group, player);
        if (chart == null) group.Children.Add(weights);
        group.Children.Add(summary);
        group.Children.Add(Field("Parameter", value));
        group.Children.Add(ActionButton("Use animation driver", () => session.Guard(() =>
        {
            if (player.Blending) player.OverrideParameter(null);
            session.Redraw();
        })));
        return () =>
        {
            value.IsEnabled = player.Blending;
            if (!player.Blending) return;
            updating = true;
            weights.Value = player.CurrentParameter;
            weights.InvalidateVisual();
            chart?.InvalidateVisual();
            if (!value.IsPointerOver) value.Value = player.CurrentParameter;
            updating = false;
            string Name(Guid id) => Path.GetFileNameWithoutExtension(session.Assets.Catalog[id].Path);
            summary.Text = player.MotionMatching ? MotionSummary(player) : $"{Name(player.ActiveClip)}  {1 - player.UpperWeight:P0}" +
                (player.UpperClip == Guid.Empty ? "" : $"     {Name(player.UpperClip)}  {player.UpperWeight:P0}");
        };
    }

    private string MotionSummary(AnimationPlayer player)
    {
        var name = Path.GetFileNameWithoutExtension(Studio.Assets.Catalog[player.ActiveClip].Path);
        return $"{name}    {player.Time:F2} s    ·    Cost {player.MotionCost:F3}\n" +
            $"{player.IndexedPoses:N0} poses    ·    {player.MotionBytes / 1024.0:N1} KB    ·    {player.MotionTransitions} selections";
    }

    private sealed class Weights : Control
    {
        private static readonly Pen[] Lines = [new(Highlight, 1.6), new(Green, 1.6), new(Red, 1.6)];
        private static readonly Pen Guide = new(Rule), CursorLine = new(Amber);
        private readonly float[] _values;
        public float Value { get; set; }

        public Weights(float[] values)
        {
            _values = values;
            Height = 65;
        }

        public override void Render(DrawingContext context)
        {
            if (Bounds.Width < 14 || _values.Length < 2) return;
            double width = Bounds.Width - 12, bottom = Bounds.Height - 6;
            double X(double x) => 6 + width * Math.Clamp((x - _values[0]) / ((double)_values[^1] - _values[0]), 0, 1);
            context.FillRectangle(Inset, new Rect(Bounds.Size), 4);
            context.DrawLine(Guide, new(6, bottom), new(width + 6, bottom));
            for (int i = 0; i < _values.Length; i++)
            {
                double x = X(_values[i]);
                var pen = Lines[i % Lines.Length];
                context.DrawLine(Guide, new(x, 6), new(x, bottom));
                if (i > 0) context.DrawLine(pen, new(X(_values[i - 1]), bottom), new(x, 6));
                if (i + 1 < _values.Length) context.DrawLine(pen, new(x, 6), new(X(_values[i + 1]), bottom));
                context.DrawEllipse(pen.Brush, null, new Point(x, 6), 2.6, 2.6);
            }
            double marker = X(Value);
            context.DrawLine(CursorLine, new(marker, 1), new(marker, bottom + 5));
        }
    }
}
