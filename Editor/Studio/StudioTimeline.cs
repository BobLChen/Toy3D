using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Toy3D.Assets;
using Toy3D.Scenes;
using static Toy3D.Editor.Theme.Palette;
using static Toy3D.Editor.Views.EditorUI;
using static Toy3D.Editor.Studio.StudioUI;

namespace Toy3D.Editor.Studio;

internal sealed class StudioTimeline : StudioPanel
{
    private double _scroll;

    internal static double MediaDuration(AssetManager assets, AssetRecord asset)
    {
        if (asset.Kind == AssetKind.Animation)
        {
            using var motion = assets.AcquireAnimation(asset.Id);
            return motion.Value.Duration;
        }
        if (asset.Storage == AssetStorage.Legacy)
        {
            using var audio = assets.AcquireAudio(asset.Id);
            return audio.Value.Duration;
        }
        using var sound = assets.StreamAudio(asset.Id);
        return (double)sound.Frames / sound.SampleRate;
    }

    protected override Control CreateGUI()
    {
        var studio = Studio;
        var host = Scene;
        var world = studio.World;
        bool editing = !studio.Document.Playing;
        var timelines = world.Nodes.Select(n => n.Get<Timeline>()).OfType<Timeline>().ToArray();
        var sequence = timelines.FirstOrDefault(t => t.Id == studio.TimelineId) ?? timelines.FirstOrDefault();
        void Create() => studio.Edit(scene =>
        {
            var node = scene.Create($"Timeline {timelines.Length + 1}");
            studio.TimelineId = scene.Add<Timeline>(node).Id;
            studio.TimelineCursor = 0;
            studio.Document.Select([node.Id]);
        });
        if (sequence == null)
        {
            var create = ActionButton("Create timeline", Create, "Plus", primary: true);
            create.Tag = "Create timeline";
            create.IsEnabled = editing;
            create.HorizontalAlignment = HorizontalAlignment.Center;
            return new StackPanel
            {
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                Spacing = 9, Children = { Note("Record transforms, camera lenses and lighting across the scene."), create },
            };
        }

        studio.TimelineId = sequence.Id;
        studio.TimelineCursor = editing ? Math.Min(studio.TimelineCursor, sequence.Duration) : sequence.Time;
        var tracks = sequence.Tracks();
        var keys = tracks.SelectMany(t => t.Times.Concat(Enumerable.Range(0, t.ClipCount)
            .SelectMany(i => new[] { t.ClipAt(i).Start, t.ClipAt(i).End })))
            .Concat(Enumerable.Range(0, sequence.CutCount).Select(i => sequence.CutAt(i).Start)).Distinct().Order().ToArray();
        var selected = studio.Document.Selected.ToArray();
        var lanes = new List<Lane>();
        var picker = Choice(timelines.Select(t => t.Node.Name).ToArray(), Array.IndexOf(timelines, sequence), i =>
        {
            studio.TimelineId = timelines[i].Id;
            studio.TimelineCursor = 0;
            studio.Select(timelines[i].Node.Id);
        });
        picker.Width = 132;
        var add = IconButton("Plus", "Create timeline", Create);
        add.IsEnabled = editing;
        var settings = IconButton("Inspector", "Select timeline settings", () => studio.Select(sequence.Node.Id));
        var clock = new TextBox
        {
            Width = 68, MinWidth = 0, FontFamily = CodeFont, Foreground = Highlight, Classes = { "search" },
            Padding = new(6, 0), Tag = "Timeline time", TextAlignment = TextAlignment.Center,
            [ToolTip.TipProperty] = "Playhead time in seconds. Press Enter to seek.",
        };
        var length = Label($"/ {sequence.Duration:0.##} s");
        length.Foreground = Muted;
        length.VerticalAlignment = VerticalAlignment.Center;
        var play = IconButton("PlayTimeline", "Preview or pause the timeline", () => studio.Guard(() =>
        {
            if (editing) host.TogglePreview();
            if (studio.Document.Playing && studio.World.Find<Timeline>(sequence.Id) is { } current)
            {
                if (!editing && !host.Paused && current.Playing) host.TogglePause();
                else
                {
                    current.Seek(studio.TimelineCursor);
                    current.Play();
                    if (host.Paused) host.TogglePause();
                }
            }
        }));
        play.Tag = "Preview timeline";
        var stop = IconButton("StopTimeline", "Stop preview and return to editing", () =>
        {
            if (host.Playing) host.TogglePreview();
        });
        stop.Tag = "Stop timeline";
        stop.IsEnabled = !editing;
        var key = ActionButton("Key selection", () => studio.Edit(scene =>
        {
            foreach (var node in selected)
            {
                var track = node.Get<TimelineTrack>() ?? scene.Add<TimelineTrack>(node);
                if (track.Director != null && track.Director != sequence.Node)
                    throw new InvalidOperationException($"{node.Name} already belongs to another timeline.");
                track.Director = sequence.Node;
                track.Capture(studio.TimelineCursor);
            }
        }), "Keyframe", true);
        key.Tag = "Key selection";
        key.IsEnabled = editing && selected.Length > 0;
        var media = ActionButton("Clip", () => { }, "Plus");
        media.Tag = "Add timeline clip";
        var assets = studio.Assets.Catalog.Entries.Where(a => a.Kind is AssetKind.Animation or AssetKind.Audio)
            .OrderBy(a => a.Kind).ThenBy(a => a.Path).ToArray();
        media.IsEnabled = editing && selected.Length == 1 && assets.Length > 0;
        ToolTip.SetTip(media, "Add animation or sound to a single selected object at the playhead");
        if (media.IsEnabled)
        {
            var menu = new ContextMenu();
            media.ContextMenu = menu;
            media.Click += (_, _) =>
            {
                if (menu.Items.Count == 0)
                    foreach (var asset in assets)
                    {
                        var item = Item($"{asset.Kind}    ·    {asset.Path}", () => Insert(asset));
                        item.Tag = asset.Id;
                        menu.Items.Add(item);
                    }
                menu.Open(media);
            };
        }

        void Insert(AssetRecord asset) => studio.Edit(scene =>
        {
            var node = selected.Single();
            var track = node.Get<TimelineTrack>() ?? scene.Add<TimelineTrack>(node);
            if (track.Director != null && track.Director != sequence.Node)
                throw new InvalidOperationException($"{node.Name} already belongs to another timeline.");
            track.Director = sequence.Node;
            double duration = MediaDuration(studio.Assets, asset);
            if (asset.Kind == AssetKind.Animation && node.Get<AnimationPlayer>() == null)
                scene.Add<AnimationPlayer>(node).PlayOnStart = false;
            if (asset.Kind == AssetKind.Audio && node.Get<AudioSource>() == null)
            {
                var source = scene.Add<AudioSource>(node);
                source.PlayOnStart = false;
                source.Streaming = duration >= 5 && asset.Storage != AssetStorage.Legacy;
            }
            double start = studio.TimelineCursor;
            double end = sequence.Duration;
            for (int i = 0; i < track.ClipCount; i++)
            {
                var clip = track.ClipAt(i);
                if (clip.Kind == asset.Kind && clip.Start >= start) end = Math.Min(end, clip.Start);
            }
            track.AddClip(new(asset.Kind, asset.Id, start, Math.Min(duration, end - start)));
        });

        var activeCamera = selected.Length == 1 ? selected[0].Get<Camera>() : null;
        var cut = IconButton("Camera", "Cut to the selected camera at the playhead", () =>
            studio.Edit(_ => sequence.SetCut(studio.TimelineCursor, activeCamera!)));
        cut.IsVisible = activeCamera != null;
        cut.Tag = "Cut to camera";
        int SelectedCut()
        {
            for (int i = 0; i < sequence.CutCount; i++)
            {
                var shot = sequence.CutAt(i);
                if (shot.Start == studio.TimelineCursor && shot.Camera == activeCamera) return i;
            }
            return -1;
        }
        var remove = IconButton("Minus", "Delete the selected cut or keys at the playhead", () => studio.Edit(_ =>
        {
            int indexToRemove = SelectedCut();
            if (indexToRemove >= 0)
            {
                sequence.RemoveCut(indexToRemove);
                return;
            }
            foreach (var track in tracks)
                if (selected.Contains(track.Node) && Array.IndexOf(track.Times, studio.TimelineCursor) is var index && index >= 0)
                    track.RemoveAt(index);
        }));
        remove.Tag = "Delete key";
        var previous = IconButton("PreviousKey", "Previous key", () =>
            Seek(keys.LastOrDefault(t => t < studio.TimelineCursor, 0)));
        var next = IconButton("NextKey", "Next key", () =>
            Seek(keys.FirstOrDefault(t => t > studio.TimelineCursor, sequence.Duration)));
        var bar = new Grid
        {
            ColumnDefinitions = new("Auto,*,Auto"), Margin = new(8, 0, 6, 0),
            Children =
            {
                Row(2, picker, add, settings),
                Row(3, previous, play, stop, next, clock, length),
                Row(4, cut, media, key, remove),
            },
        };
        Grid.SetColumn(bar.Children[1], 1);
        Grid.SetColumn(bar.Children[2], 2);
        bar.Children[1].HorizontalAlignment = HorizontalAlignment.Center;
        var list = new StackPanel();
        var header = Label("", "label");
        header.Margin = new(12, 0, 0, 0);
        header.Foreground = Muted;
        header.VerticalAlignment = VerticalAlignment.Center;
        list.Children.Add(Line(header, null, Muted, false));
        if (sequence.CutCount > 0)
        {
            var shots = new Segment[sequence.CutCount];
            for (int i = 0; i < shots.Length; i++)
            {
                var (start, camera) = sequence.CutAt(i);
                double end = i + 1 < shots.Length ? sequence.CutAt(i + 1).Start : sequence.Duration;
                shots[i] = new(i, new(AssetKind.Camera, camera.Id, start, end - start), camera.Node.Name);
            }
            var title = Row(7, SmallIcon("Camera", Amber), Label("Camera cuts"));
            title.Margin = new(10, 0);
            list.Children.Add(Line(title, null, Amber, false, shots));
        }
        foreach (var track in tracks)
        {
            bool chosen = selected.Contains(track.Node);
            bool camera = track.Node.Get<Camera>() != null;
            bool light = track.Node.Get<LocalLight>() != null || track.Node.Get<DirectionalLight>() != null;
            var tint = !track.Enabled ? Muted : camera ? Green : light ? Amber : Highlight;
            if (track.Times.Length != 0 || track.ClipCount == 0)
                AddRow(null, camera ? "Camera" : light ? "Bolt" : "Move", tint);
            if (track.ClipCount == 0) continue;
            foreach (var kind in new[] { AssetKind.Animation, AssetKind.Audio })
            {
                var segments = new List<Segment>();
                for (int i = 0; i < track.ClipCount; ++i)
                {
                    var clip = track.ClipAt(i);
                    if (clip.Kind != kind) continue;
                    var name = studio.Assets.Catalog.TryGet(clip.Asset, out var info)
                        ? Path.GetFileNameWithoutExtension(info.Path) : "Missing";
                    segments.Add(new(i, clip, name));
                }
                if (segments.Count > 0)
                    AddRow(segments.ToArray(), kind == AssetKind.Animation ? "PlayTimeline" : "Bolt",
                        !track.Enabled ? Muted : kind == AssetKind.Animation ? Purple : Green);
            }

            void AddRow(Segment[]? clips, string icon, IBrush color)
            {
                var title = Label(track.Node.Name);
                title.MaxWidth = 122;
                title.TextTrimming = TextTrimming.CharacterEllipsis;
                title.Foreground = chosen ? Text : Secondary;
                var button = new Button
                {
                    Classes = { "flat" }, Padding = new(10, 0), HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Left, MinHeight = 0, Height = 22, Background = chosen ? Selected : Header,
                    Content = Row(7, SmallIcon(icon, color), title),
                    [ToolTip.TipProperty] = clips == null ? $"{track.Node.Name}   ·   {track.Curve}   ·   {track.Times.Length} keys" :
                        $"{track.Node.Name}   ·   {clips[0].Clip.Kind}   ·   {clips.Length} clips",
                };
                button.Click += (_, _) => studio.Select(track.Node.Id);
                list.Children.Add(Line(button, track, color, chosen, clips));
            }
        }
        header.Text = $"{list.Children.Count - 1} TRACKS";
        if (tracks.Length == 0 && sequence.CutCount == 0)
            list.Children.Add(new Border { Margin = new(12, 15), Child = Note("Select scene objects, set the playhead, then click Key selection.") });
        var scroll = new ScrollViewer { [Grid.RowProperty] = 1, Content = list, Background = Inset };
        scroll.ScrollChanged += (_, _) => _scroll = scroll.Offset.Y;
        var root = new Grid { RowDefinitions = new("31,*"), Children = { bar, scroll } };
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
        timer.Tick += (_, _) =>
        {
            if (studio.World != world || !sequence.IsAlive) return;
            studio.TimelineCursor = sequence.Time;
            Refresh();
        };
        root.AttachedToVisualTree += (_, _) =>
        {
            if (!editing) timer.Start();
            scroll.Offset = new(0, _scroll);
        };
        root.DetachedFromVisualTree += (_, _) => timer.Stop();
        root.SizeChanged += (_, _) =>
        {
            double width = root.Bounds.Width;
            width -= cut.IsVisible ? 30 : 0;
            media.IsVisible = width >= 490;
            length.IsVisible = width >= 720;
            previous.IsVisible = next.IsVisible = width >= 650;
            settings.IsVisible = add.IsVisible = width >= 578;
            picker.Width = width < 568 ? 92 : 132;
        };
        clock.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            if (double.TryParse(clock.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var time) && double.IsFinite(time))
                Seek(time);
            clock.Text = Format();
            e.Handled = true;
        };
        clock.LostFocus += (_, _) => clock.Text = Format();
        Refresh();
        return root;

        string Format() => studio.TimelineCursor.ToString("0.000", CultureInfo.InvariantCulture);

        void Refresh()
        {
            if (!clock.IsFocused) clock.Text = Format();
            string icon = !editing && !host.Paused && sequence.Playing ? "PauseTimeline" : "PlayTimeline";
            if (play.Content is Views.Glyph glyph) glyph.Kind = icon;
            cut.IsEnabled = editing && activeCamera != null && studio.TimelineCursor < sequence.Duration;
            remove.IsEnabled = editing && (SelectedCut() >= 0 ||
                tracks.Any(t => selected.Contains(t.Node) && Array.IndexOf(t.Times, studio.TimelineCursor) >= 0));
            foreach (var lane in lanes)
            {
                if (lane.CursorTime == studio.TimelineCursor) continue;
                lane.CursorTime = studio.TimelineCursor;
                lane.InvalidateVisual();
            }
        }

        void Seek(double time)
        {
            studio.TimelineCursor = Math.Clamp(time, 0, sequence.Duration);
            if (!editing)
            {
                if (!host.Paused) host.TogglePause();
                sequence.Seek(studio.TimelineCursor);
                studio.Redraw();
            }
            Refresh();
        }

        Grid Line(Control title, TimelineTrack? track, IBrush color, bool selectedRow, Segment[]? clips = null)
        {
            var lane = new Lane(track, sequence.Duration, color, selectedRow, clips)
            {
                [Grid.ColumnProperty] = 1, ClipToBounds = true, Height = track == null ? 20 : 22,
            };
            lane.Tag = (track, clips) switch
            {
                (null, null) => "Timeline ruler",
                (null, _) => "Camera cuts",
                (_, null) => track.Node.Id,
                _ => $"Timeline {clips[0].Clip.Kind} {track.Node.Id}",
            };
            lanes.Add(lane);
            int drag = -1;
            Point start = default;
            bool moving = false;
            lane.PointerPressed += (_, e) =>
            {
                if (!e.GetCurrentPoint(lane).Properties.IsLeftButtonPressed) return;
                start = e.GetPosition(lane);
                moving = false;
                drag = clips != null
                    ? Array.FindIndex(clips, s => start.X >= lane.X(s.Clip.Start) && start.X < lane.X(s.Clip.End))
                    : track == null ? -1 : Array.FindIndex(track.Times, t => Math.Abs(lane.X(t) - start.X) <= 6);
                Seek(drag < 0 || clips != null ? lane.At(start.X) : track!.Times[drag]);
                e.Pointer.Capture(lane);
                e.Handled = true;
            };
            lane.PointerMoved += (_, e) =>
            {
                if (e.Pointer.Captured != lane) return;
                double x = e.GetPosition(lane).X;
                if (!moving && Math.Abs(x - start.X) < 3) return;
                moving = true;
                if (clips != null && drag >= 0 && editing)
                {
                    var clip = clips[drag].Clip;
                    double bound = clip.Kind == AssetKind.Camera ? 1.0 / 30 : clip.Length;
                    Seek(Math.Clamp(clip.Start + lane.At(x) - lane.At(start.X), 0, Math.Max(0, sequence.Duration - bound)));
                }
                else Seek(lane.At(x));
            };
            lane.PointerReleased += (_, e) =>
            {
                if (e.Pointer.Captured != lane) return;
                e.Pointer.Capture(null);
                if (track == null)
                {
                    if (clips != null && drag >= 0)
                    {
                        var shot = sequence.CutAt(drag);
                        if (editing && moving) studio.Edit(_ => sequence.MoveCut(drag, studio.TimelineCursor));
                        studio.Select(shot.Camera.Node.Id);
                    }
                    e.Handled = true;
                    return;
                }
                if (drag >= 0 && editing && moving)
                    studio.Edit(_ =>
                    {
                        if (clips == null) track.Move(drag, studio.TimelineCursor);
                        else track.EditClip(clips[drag].Index, clips[drag].Clip with { Start = studio.TimelineCursor });
                    });
                if (drag >= 0 && !selectedRow) studio.Select(track.Node.Id);
                e.Handled = true;
            };
            return new Grid
            {
                ColumnDefinitions = new("164,*"), Margin = new(0, 0, 0, 1),
                Background = selectedRow ? Raised : Surface, Children = { title, lane },
            };
        }
    }

    private readonly record struct Segment(int Index, TimelineClip Clip, string Name);

    private sealed class Lane(TimelineTrack? track, double duration, IBrush color, bool selected, Segment[]? clips) : Control
    {
        public double CursorTime = double.NaN;
        private static readonly Pen Tick = new(Rule), Marker = new(Red, 1.35);
        private double WidthAvailable => Math.Max(1, Bounds.Width - 28);
        public double X(double time) => 14 + time / duration * WidthAvailable;
        public double At(double x) => Math.Clamp(Math.Round((x - 14) / WidthAvailable * duration * 30) / 30, 0, duration);

        public override void Render(DrawingContext context)
        {
            double h = Bounds.Height, mid = h * 0.5;
            bool ruler = track == null && clips == null;
            context.FillRectangle(ruler ? Header : selected ? Raised : Inset, new Rect(Bounds.Size));
            double desired = duration / Math.Clamp((int)WidthAvailable / 66, 2, 20);
            double unit = Math.Pow(10, Math.Floor(Math.Log10(desired)));
            double step = unit * ((desired / unit) switch { <= 1 => 1, <= 2 => 2, <= 5 => 5, _ => 10 });
            for (int i = 0; i * step <= duration * 5 + 1e-9; i++)
            {
                double t = step * i / 5, x = X(t);
                if (ruler && i % 5 == 0)
                {
                    var label = new FormattedText(t.ToString("0.####", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture,
                        FlowDirection.LeftToRight, new Typeface(CodeFont), 11, Muted);
                    context.DrawText(label, new(Math.Clamp(x - label.Width / 2, 0, Math.Max(0, Bounds.Width - label.Width)), 1));
                }
                if (i % 5 == 0 || ruler)
                    context.DrawLine(Tick, new(x, ruler ? h - 6 : 0), new(x, h));
            }
            if (clips != null)
            {
                foreach (var strip in clips)
                {
                    double left = X(strip.Clip.Start);
                    double width = Math.Max(2, X(strip.Clip.End) - left - 1);
                    var rect = new Rect(left, 2, width, h - 4);
                    using (context.PushOpacity(0.22)) context.FillRectangle(color, rect, 3);
                    context.FillRectangle(color, new Rect(left, 2, 2, h - 4), 1);
                    if (width < 18) continue;
                    using var clip = context.PushClip(rect);
                    var text = new FormattedText(strip.Name, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                        new Typeface(CodeFont), 11, color);
                    context.DrawText(text, new(left + 7, (h - text.Height) * 0.5));
                }
            }
            else if (track is { Times.Length: > 0 })
            {
                var times = track.Times;
                using (context.PushOpacity(0.16))
                    context.FillRectangle(color, new Rect(X(times[0]), 4, X(times[^1]) - X(times[0]), h - 8), 3);
                foreach (double time in times)
                {
                    using var transform = context.PushTransform(Matrix.CreateRotation(Math.PI / 4) * Matrix.CreateTranslation(X(time), mid));
                    context.FillRectangle(time == CursorTime ? Text : color, new Rect(-3.8, -3.8, 7.6, 7.6), 1);
                }
            }
            double cursor = X(CursorTime);
            context.DrawLine(Marker, new(cursor, 0), new(cursor, h));
            if (ruler) context.FillRectangle(Red, new Rect(cursor - 4, 0, 8, 5), 1);
        }
    }
}
