using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Toy3D.Scenes;
using static Toy3D.Editor.Theme.Palette;

namespace Toy3D.Editor.Studio;

internal sealed partial class StudioInspector
{
    private MotionChart? AddMotionChart(StackPanel group, AnimationPlayer player)
    {
        if (!player.MotionMatching) return null;
        var chart = new MotionChart(player, player.BlendClips.Select(id =>
            Path.GetFileNameWithoutExtension(Studio.Assets.Catalog[id].Path)).ToArray());
        group.Children.Add(chart);
        return chart;
    }

    private sealed class MotionChart : Control
    {
        private readonly AnimationPlayer _player;
        private readonly string[] _names;
        private static readonly Pen Playhead = new(Amber, 2);
        private static readonly IBrush[] Shades = Enumerable.Range(0, 32).Select(i =>
            (IBrush)new SolidColorBrush(Color.FromRgb((byte)(43 + 1.6 * i), (byte)(47 + 5.6 * i), (byte)(68 + 4 * i)))).ToArray();

        public MotionChart(AnimationPlayer player, string[] names)
        {
            _names = names;
            _player = player;
            Height = 40 + 23 * names.Length;
            Tag = "Motion search";
            ClipToBounds = true;
            ToolTip.SetTip(this, "Each row covers one clip from start to end. Brighter frames have lower cost. Amber shows playback.");
        }

        public override void Render(DrawingContext context)
        {
            if (Bounds.Width < 140 || !_player.IsAlive || _player.IndexedPoses == 0) return;
            context.FillRectangle(Inset, new Rect(Bounds.Size), 5);
            double start = Math.Min(104, Bounds.Width * 0.37), width = Bounds.Width - start - 11;
            void Caption(string text, IBrush brush, double x, double y, double limit)
            {
                var format = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                    new Typeface(EditorFont), 11, brush) { MaxTextWidth = limit, MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis };
                context.DrawText(format, new(x, y));
            }
            Caption("Pose cost", Text, 10, 9, start - 12);
            Caption("High", Muted, start, 9, 36);
            Caption("Low", Green, Bounds.Width - 34, 9, 31);
            int steps = Math.Min(32, (int)(width - 60));
            for (int s = 0; s < steps; s++)
            {
                double w = (width - 60) / steps;
                context.FillRectangle(Shades[s * 32 / steps], new Rect(start + 31 + s * w, 13, w + 0.2, 5));
            }
            for (int i = 0; i < _names.Length; i++)
            {
                var scores = _player.MotionScores(i);
                bool active = i == _player.MotionClipIndex;
                double top = 32 + i * 23;
                Caption(_names[i], active ? Amber : Secondary, 10, top + 1, start - 18);
                int cells = Math.Min(Math.Max(1, (int)(width / 3)), scores.Length);
                double cell = width / cells;
                for (int j = 0; j < cells; j++)
                {
                    double min = double.PositiveInfinity;
                    for (int k = j * scores.Length / cells; k < (j + 1) * scores.Length / cells; k++)
                        min = Math.Min(min, scores[k]);
                    int shade = (int)(31 / (1 + 12 * min));
                    context.FillRectangle(Shades[shade], new Rect(start + j * cell, top + 2, cell - 0.6, 13), 0.8f);
                }
                if (active)
                {
                    double x = start + width * (_player.Time / _player.Duration);
                    context.DrawLine(Playhead, new(x, top - 1), new(x, top + 18));
                }
            }
        }
    }
}
