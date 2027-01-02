using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Toy3D.Diagnostics;
using Toy3D.Editor.Views;
using Toy3D.Vulkan;
using static Toy3D.Editor.Theme.Palette;
using static Toy3D.Editor.Views.EditorUI;

namespace Toy3D.Editor.Studio;

internal sealed class StudioProfiler : WorkspaceView
{
    protected override Control CreateGUI()
    {
        var studio = Scene.Studio!;
        var history = studio.Profile;
        var cpu = Value(Highlight);
        var gpu = Value(Green);
        var summary = Value(Secondary);
        var detail = Value(Secondary);
        var passes = Value(Text);
        var table = new PassTable();
        long rendered = -1;
        bool showingStats = false;
        var cursor = Value(Amber);
        var chart = new Chart(history) { ClipToBounds = true };
        ToolTip.SetTip(chart, "Select a frame to freeze. CPU includes simulation, extraction and submission.");
        var pause = Command("Freeze");
        var previous = Command("‹");
        var next = Command("›");
        var clear = Command("Clear");
        var export = Command("Export");
        bool exporting = false;
        var stats = Command("Stats");
        ToolTip.SetTip(stats, "Switch between frame timings and memory, scene, audio and network counters.");
        var graph = Command("Graph");
        var stacks = Command("Stacks");
        var capture = Command("RenderDoc");
        var replay = Command("Replay");
        capture.IsVisible = RenderDocCapture.Enabled;
        ToolTip.SetTip(capture, "Save the next live Scene or Game frame, including unsaved changes. Frozen history is unaffected.");
        ToolTip.SetTip(replay, "Open this session's last capture in RenderDoc");
        capture.Click += async (_, _) =>
        {
            if (TopLevel.GetTopLevel(this) is not { } host) return;
            try
            {
                using var file = await host.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
                {
                    Title = "Save the next viewport frame to a new file", DefaultExtension = "rdc",
                    SuggestedFileName = $"Toy3D-{DateTime.Now:yyyyMMdd-HHmmss}.rdc",
                    FileTypeChoices = [new FilePickerFileType("RenderDoc") { Patterns = ["*.rdc"] }],
                });
                if (file?.TryGetLocalPath() is { } path) studio.RequestCapture(path);
            }
            catch (Exception error) { studio.Error(error); }
        };
        replay.Click += (_, _) => studio.Guard(() =>
        {
            if (studio.LastCapture is not { } path || !File.Exists(path)) throw new IOException("Capture file unavailable.");
            string viewer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "RenderDoc", "qrenderdoc.exe");
            if (!File.Exists(viewer)) throw new FileNotFoundException($"Open in RenderDoc manually · {path}");
            using var process = Process.Start(new ProcessStartInfo(viewer)
            {
                UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(viewer)!,
                ArgumentList = { path }, Environment = { ["ENABLE_VULKAN_RENDERDOC_CAPTURE"] = null },
            });
        });
        ToolTip.SetTip(stacks, "Sample this editor's managed threads and allocations for three seconds. Click again to cancel.");
        CancellationTokenSource? recording = null;
        stacks.Click += async (_, _) =>
        {
            if (recording != null) { recording.Cancel(); return; }
            if (TopLevel.GetTopLevel(this) is not Window window) return;
            using var stop = new CancellationTokenSource();
            recording = stop;
            stacks.Content = "Cancel";
            try
            {
                var result = await ManagedSampler.CaptureAsync(TimeSpan.FromSeconds(3), stop.Token);
                if (stop.IsCancellationRequested || !window.IsVisible) return;
                await new FlameGraphWindow(result).ShowDialog(window);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            catch (Exception error) { studio.Error(error); }
            finally { recording = null; stacks.Content = "Stacks"; }
        };
        var bar = new Grid
        {
            Margin = new(10, 0, 5, 0), ColumnDefinitions = new("*,Auto"),
            Children = { Row(12, cpu, gpu, cursor), Row(2, pause, previous, next, stacks, graph, stats, capture, replay, clear, export) },
        };
        Grid.SetColumn(bar.Children[1], 1);
        var list = new Grid
        {
            [Grid.ColumnProperty] = 1, RowDefinitions = new("Auto,*"), Margin = new(12, 0, 0, 0),
            Children =
            {
                new TextBlock
                {
                    FontFamily = CodeFont, Classes = { "label" }, Foreground = Muted, Margin = new(0, 0, 0, 3),
                    Text = $"{"Pass",-17}{"CPU ms",8}{"GPU ms",8}{"KB",8}",
                },
                new ScrollViewer { [Grid.RowProperty] = 1, Content = passes },
            },
        };
        passes.VerticalAlignment = VerticalAlignment.Top;
        var body = new Grid
        {
            [Grid.RowProperty] = 1, Margin = new(10, 6, 8, 6), ColumnDefinitions = new("*,Auto"),
            Children =
            {
                new Grid
                {
                    RowDefinitions = new("*,Auto,Auto"),
                    Children =
                    {
                        new Border { Background = Inset, CornerRadius = new(4), Child = chart, Margin = new(0, 0, 0, 4) },
                        summary, detail,
                    },
                },
                list,
            },
        };
        Grid.SetRow(summary, 1);
        Grid.SetRow(detail, 2);
        var counters = new Counters();
        var resources = new ScrollViewer
        {
            [Grid.RowProperty] = 1, Content = counters, Margin = new(6, 2, 6, 3), IsVisible = false,
        };
        var root = new Grid { RowDefinitions = new("30,*"), Children = { bar, body, resources } };
        ToolTip.SetTip(graph, "Inspect pass order, dependencies and resource lifetimes");
        graph.Click += async (_, _) =>
        {
            if (history.Display < 0 || history[history.Display].PassCount == 0 ||
                TopLevel.GetTopLevel(this) is not Window window) return;
            int previousSelection = history.Selected;
            Select(history.Display);
            try { await new RenderGraphWindow(history[history.Display]).ShowDialog(window); }
            catch (Exception error) { studio.Error(error); }
            finally { Select(previousSelection); }
        };
        pause.Click += (_, _) => Select(history.Selected >= 0 ? -1 : history.Display);
        previous.Click += (_, _) => Select(Math.Max(0, history.Display - 1));
        next.Click += (_, _) => Select(history.Display + 1);
        clear.Click += (_, _) => { history.Clear(); studio.Redraw(); Refresh(); };
        export.Click += (_, _) => Export();
        stats.Click += (_, _) =>
        {
            resources.IsVisible = !resources.IsVisible;
            body.IsVisible = !resources.IsVisible;
            stats.Content = resources.IsVisible ? "Chart" : "Stats";
            Refresh();
        };
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(160) };
        timer.Tick += (_, _) => Refresh();
        root.AttachedToVisualTree += (_, _) =>
        {
            history.Visible = true;
            timer.Start();
            studio.Redraw();
            Refresh();
        };
        root.DetachedFromVisualTree += (_, _) => { recording?.Cancel(); timer.Stop(); history.Visible = false; };
        root.SizeChanged += (_, _) =>
        {
            list.IsVisible = root.Bounds.Width >= 603;
            double available = root.Bounds.Width - 48 - (capture.IsVisible ? 135 : 0);
            cpu.IsVisible = available >= 410;
            cursor.IsVisible = available >= 650;
            gpu.IsVisible = available >= 478;
            previous.IsVisible = next.IsVisible = available >= 580;
        };
        chart.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(chart).Properties.IsLeftButtonPressed || history.Count == 0) return;
            Select((int)Math.Round(e.GetPosition(chart).X / Math.Max(1, chart.Bounds.Width) * (history.Count - 1)));
            e.Handled = true;
        };
        return root;

        void Select(int index)
        {
            history.Select(index);
            if (index < 0) studio.Redraw();
            Refresh();
        }

        void Refresh()
        {
            capture.IsEnabled = studio.PendingCapture == null;
            replay.IsVisible = capture.IsVisible && studio.LastCapture != null;
            if (rendered == history.Revision && showingStats == resources.IsVisible) return;
            rendered = history.Revision;
            showingStats = resources.IsVisible;
            if (body.IsVisible) chart.InvalidateVisual();
            int display = history.Display;
            pause.Content = history.Selected < 0 ? "Freeze" : "Resume";
            pause.IsEnabled = history.Count > 0;
            export.IsEnabled = !exporting && history.Count > 0;
            stats.IsEnabled = resources.IsVisible || history.Count > 0;
            graph.IsEnabled = display >= 0 && history[display].PassCount > 0;
            previous.IsEnabled = display > 0;
            next.IsEnabled = display < history.Count - 1;
            counters.IsVisible = display >= 0;
            if (display < 0)
            {
                ToolTip.SetTip(summary, null);
                cpu.Text = "Waiting for frames";
                gpu.Text = cursor.Text = summary.Text = detail.Text = passes.Text = "";
                return;
            }
            var sample = history[display];
            cpu.Text = $"CPU {sample.Cpu:F2} ms";
            gpu.Text = sample.Gpu == null ? "GPU —" : $"GPU {sample.Gpu:F2} ms";
            cursor.Text = $"#{sample.Id}";
            if (resources.IsVisible)
            {
                counters.Show(sample);
                return;
            }
            summary.Text = $"P95 {history.CpuP95():F2} ms  ·  {sample.Allocated / 1024.0:F1} KB alloc  ·  {sample.Draws} draws";
            detail.Text = $"Sim {sample.Tick:F2}  ·  Build {sample.Build:F2}  ·  Submit {sample.Submit:F2} ms";
            ToolTip.SetTip(summary, $"{sample.Graphics / 1048576.0:F2} MB buffers and images   ·   " +
                $"{sample.Assets / 1048576.0:F2} MB assets\n" +
                $"VMA   {sample.Allocator.AllocationCount:N0} allocations   ·   {sample.Allocator.AllocationBytes / 1048576.0:F2} MB\n" +
                $"Reserved   {sample.Allocator.BlockCount:N0} blocks   ·   {sample.Allocator.BlockBytes / 1048576.0:F2} MB\n" +
                $"{sample.Triangles:N0} triangles   ·   " +
                $"{sample.Bodies} bodies   ·   {sample.Audio.Voices} voices" +
                (sample.Skinning.Dispatches == 0 ? "" : $"\nSkinning   {sample.Skinning.Dispatches} dispatches   ·   " +
                    $"{sample.Skinning.Vertices:N0} vertices\n{sample.Skinning.PaletteBytes / 1024.0:F2} KB pose   ·   " +
                    $"{sample.Skinning.SourceBytes / 1024.0:F2} KB source"));
            passes.Text = table.Format(sample.Passes.AsSpan(0, sample.PassCount));
        }

        async void Export()
        {
            if (exporting || history.Count == 0 || TopLevel.GetTopLevel(this) is not { } host) return;
            exporting = true;
            export.IsEnabled = false;
            try
            {
                var data = history.Capture();
                using var file = await host.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
                {
                    Title = "Export profiler frames", ShowOverwritePrompt = true, DefaultExtension = "json",
                    SuggestedFileName = $"frames-{DateTime.Now:yyyyMMdd-HHmmss}.json",
                    FileTypeChoices = [new FilePickerFileType("JSON") { Patterns = ["*.json"] }],
                });
                if (file?.TryGetLocalPath() is { } path) await data.SaveAsync(path, overwrite: true);
            }
            catch (Exception error) { studio.Error(error); }
            finally
            {
                exporting = false;
                export.IsEnabled = history.Count > 0;
            }
        }
    }

    private static TextBlock Value(IBrush color) => new()
    {
        FontFamily = CodeFont, Foreground = color, VerticalAlignment = VerticalAlignment.Center,
        TextTrimming = TextTrimming.CharacterEllipsis, Classes = { "label" },
    };

    private static Button Command(string name) =>
        new() { Classes = { "flat" }, Content = name, MinWidth = 23, Height = 25, Padding = new(6, 1) };

    private sealed class CounterCard : Border
    {
        private readonly TextBlock[] _names = new TextBlock[5], _values = new TextBlock[5];
        private readonly string[] _wide, _narrow;
        private bool _compact;
        public double LabelSize => _names[0].FontSize;

        public CounterCard(string title, IBrush color, string labels, string? compact = null, TextBlock? suffix = null)
        {
            _wide = labels.Split('\n');
            _narrow = compact?.Split('\n') ?? _wide;
            Background = Inset;
            CornerRadius = new(4);
            Margin = new(3, 1);
            Padding = new(7, 3);
            var rows = new StackPanel();
            var heading = Value(color);
            heading.Text = title;
            heading.Margin = new(0, 0, 0, 2);
            rows.Children.Add(suffix == null ? heading : Pair(heading, suffix));
            // A long label must only affect its own reading, not all five values.
            for (int i = 0; i < _names.Length; i++)
            {
                _names[i] = Value(Secondary);
                _names[i].Text = _wide[i];
                _values[i] = Value(Text);
                rows.Children.Add(Pair(_names[i], _values[i]));
            }
            Child = rows;
        }

        private static Grid Pair(TextBlock name, TextBlock value)
        {
            value.TextAlignment = TextAlignment.Right;
            Grid.SetColumn(value, 1);
            return new Grid { ColumnDefinitions = new("Auto,*"), ColumnSpacing = 3, Children = { name, value } };
        }

        public void Compact(bool compact)
        {
            if (_compact == compact) return;
            _compact = compact;
            var labels = compact ? _narrow : _wide;
            for (int i = 0; i < _names.Length; i++) _names[i].Text = labels[i];
        }

        public void Show(string first, string second, string third, string fourth, string fifth)
        {
            _values[0].Text = first;
            _values[1].Text = second;
            _values[2].Text = third;
            _values[3].Text = fourth;
            _values[4].Text = fifth;
        }
    }

    private sealed class Counters : UniformGrid
    {
        private readonly TextBlock _step = Value(Secondary);
        private readonly CounterCard _memory, _scene, _mixer, _simulation, _particles, _network;

        public Counters()
        {
            VerticalAlignment = VerticalAlignment.Top;
            _memory = new("Memory", Highlight, "Thread alloc\nCached assets\nGPU resources\nVMA used\nVMA reserved",
                "Thread\nAssets\nGPU\nVMA used\nVMA held");
            _scene = new("Scene", Amber, "Draw calls\nTriangles\nCPU draw queue\nPhysics bodies\nSkin calls/vtx",
                "Draws\nTriangles\nCPU queue\nBodies\nSkin/vtx");
            ToolTip.SetTip(_scene, "CPU bytes reserved for instance data, picking metadata and sorting across all views. " +
                "Skin counts compute dispatches and skinned vertices.");
            _mixer = new("Audio mixer", Green, "Voices/streams\nShared PCM\nStream pages\nReverb/HRTF\nStarved frames",
                "Voices/str\nPCM\nPages\nFX\nStarved");
            ToolTip.SetTip(_mixer, "Voices/streams, shared PCM, streaming pages and reverb/HRTF buffers. " +
                "Starved frames accumulate per voice since playback started.");
            Children.Add(_memory);
            Children.Add(_scene);
            Children.Add(_mixer);
            _simulation = new("PhysX", Amber, "Awake/asleep\nPairs/changes\nSync/simulate\nRead/dispatch\nTotal ms",
                "Awake/sleep\nPairs/events\nSync/sim\nRead/send\nTotal ms", _step);
            ToolTip.SetTip(_simulation, "Latest fixed step in milliseconds. Dynamic bodies awake/asleep, touching pairs " +
                "and enter/exit notices. Dispatch includes joint checks and callbacks. Frames can share a step.");
            _particles = new("Particles", Highlight, "CPU live\nCPU pool\nGPU slots\nCalls/steps\nUpload/GPU",
                "CPU live\nCPU pool\nGPU slots\nCalls/steps\nUp/GPU");
            ToolTip.SetTip(_particles, "CPU pool includes graph columns. GPU work counts each camera. " +
                "Slots include expired particles. Calls include indirect dispatches. Upload/GPU shows uploaded and device bytes.");
            _network = new("Network", Purple, "Peers / spawns\nSent / received\nPacket buffers\nPending writes\nDeferred updates");
            ToolTip.SetTip(_network, "Application traffic since session start, including message headers and partial transfers.");
            SizeChanged += (_, _) => Fit();
        }

        private void Fit()
        {
            double width = _network.Parent == null ? 16 * _memory.LabelSize + 4 : 19 * _memory.LabelSize + 5;
            bool compact = _network.Parent == null && Bounds.Width < width * Children.Count &&
                Bounds.Width >= (13 * _memory.LabelSize + 2) * Children.Count;
            foreach (CounterCard card in Children) card.Compact(compact);
            int columns = compact ? Children.Count : Math.Clamp((int)(Bounds.Width / width), 1, Children.Count);
            int rows = (Children.Count + columns - 1) / columns;
            Columns = (Children.Count + rows - 1) / rows;
        }

        public void Show(FrameHistory.Sample sample)
        {
            _memory.Show(Size(sample.Allocated), Size(sample.Assets), Size(sample.Graphics),
                Size(sample.Allocator.AllocationBytes), Size(sample.Allocator.BlockBytes));
            _scene.Show($"{sample.Draws:N0}", $"{sample.Triangles:N0}", Size(sample.InstanceQueueBytes),
                $"{sample.Bodies:N0}", $"{sample.Skinning.Dispatches:N0}/{sample.Skinning.Vertices:N0}");
            var step = sample.Physics;
            if (step.Step != 0)
            {
                if (_simulation.Parent == null) Children.Insert(Children.IndexOf(_mixer), _simulation);
                _step.Text = $"#{step.Step}";
                _simulation.Show($"{step.DynamicBodies - step.SleepingBodies}/{step.SleepingBodies}",
                    $"{step.TouchingPairs}/{step.PairChanges}", $"{step.SyncMilliseconds:F2}/{step.SimulationMilliseconds:F2}",
                    $"{step.ReadBackMilliseconds:F2}/{step.DispatchMilliseconds:F2}", $"{step.TotalMilliseconds:F3}");
            }
            else if (_simulation.Parent != null) Children.Remove(_simulation);
            var audio = sample.Audio;
            _mixer.Show($"{audio.Voices} / {audio.Streams}", Size(audio.ResidentSampleBytes), Size(audio.StreamBufferBytes),
                $"{Brief(audio.ReverbBufferBytes)}/{Brief(audio.BinauralBufferBytes)}", $"{audio.StarvedVoiceFrames:N0}");
            var cpu = sample.CpuParticles;
            var gpu = sample.GpuParticles;
            if (cpu.ReservedBytes != 0 || gpu.Dispatches != 0)
            {
                if (_particles.Parent == null) Children.Insert(1, _particles);
                _particles.Show($"{cpu.Live:N0}", Size(cpu.ReservedBytes), $"{gpu.Slots:N0}",
                    $"{gpu.Dispatches:N0} / {gpu.Steps:N0}", $"{Brief(gpu.UploadedBytes)}/{Brief(gpu.DeviceBytes)}");
            }
            else if (_particles.Parent != null) Children.Remove(_particles);
            if (sample.Network is { } link)
            {
                if (_network.Parent == null) Children.Add(_network);
                _network.Show($"{link.Connections} / {link.Spawned}", $"{Brief(link.SentBytes)} / {Brief(link.ReceivedBytes)}",
                    Size(link.PacketBufferBytes), $"{link.PendingWrites:N0}", $"{link.DeferredSnapshots:N0}");
            }
            else if (_network.Parent != null) Children.Remove(_network);
            Fit();
        }

        private static string Brief(double bytes) => bytes switch
        {
            < 1024 => $"{bytes:F0}B",
            < 1048576 => $"{bytes / 1024:F0}KB",
            < 1073741824 => $"{bytes / 1048576:F0}MB",
            _ => $"{bytes / 1073741824:F0}GB",
        };

        private static string Size(double bytes) => bytes switch
        {
            < 1024 => $"{bytes:N0} B",
            < 1048576 => $"{bytes / 1024:F1} KB",
            < 1073741824 => $"{bytes / 1048576:F1} MB",
            _ => $"{bytes / 1073741824:F1} GB",
        };
    }

    private sealed class Chart(FrameHistory history) : Control
    {
        private static readonly Pen GridLine = new(Rule), CpuLine = new(Highlight, 1.5),
            GpuLine = new(Green, 1.5), Marker = new(Amber);

        public override void Render(DrawingContext context)
        {
            double height = Bounds.Height, width = Bounds.Width;
            if (height < 2 || width < 1) return;
            context.FillRectangle(Inset, new Rect(Bounds.Size));
            double step = (width - 1) / Math.Max(1, history.Count - 1);
            double max = 16.667;
            for (int i = 0; i < history.Count; i++)
                max = Math.Max(max, Math.Max(history[i].Cpu, history[i].Gpu ?? 0));
            for (int i = 1; i < 4; i++)
                context.DrawLine(GridLine, new(0, height * i / 4), new(width, height * i / 4));
            Point At(int i, double ms) => new(i * step, height - 2 - ms / max * (height - 5));
            for (int i = 1; i < history.Count; i++)
            {
                var a = history[i - 1];
                var b = history[i];
                context.DrawLine(CpuLine, At(i - 1, a.Cpu), At(i, b.Cpu));
                if (a.Gpu is { } from && b.Gpu is { } to) context.DrawLine(GpuLine, At(i - 1, from), At(i, to));
            }
            if (history.Display >= 0)
            {
                double x = history.Display * step;
                context.DrawLine(Marker, new(x, 0), new(x, height));
            }
        }
    }
}
