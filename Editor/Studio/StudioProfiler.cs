using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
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
        var cursor = Value(Amber);
        var chart = new Chart(history) { ClipToBounds = true };
        ToolTip.SetTip(chart, "Select a frame to freeze. CPU includes simulation, extraction and submission.");
        var pause = Command("Freeze");
        var previous = Command("‹");
        var next = Command("›");
        var clear = Command("Clear");
        var export = Command("Export");
        bool exporting = false;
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
        var bar = new Grid
        {
            Margin = new(10, 0, 5, 0), ColumnDefinitions = new("*,Auto"),
            Children = { Row(12, cpu, gpu, cursor), Row(2, pause, previous, next, stacks, graph, capture, replay, clear, export) },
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
        var root = new Grid { RowDefinitions = new("30,*"), Children = { bar, body } };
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
            double available = root.Bounds.Width - (capture.IsVisible ? 135 : 0);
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
            chart.InvalidateVisual();
            capture.IsEnabled = studio.PendingCapture == null;
            replay.IsVisible = capture.IsVisible && studio.LastCapture != null;
            pause.Content = history.Selected < 0 ? "Freeze" : "Resume";
            pause.IsEnabled = history.Count > 0;
            export.IsEnabled = !exporting && history.Count > 0;
            graph.IsEnabled = history.Display >= 0 && history[history.Display].PassCount > 0;
            previous.IsEnabled = history.Display > 0;
            next.IsEnabled = history.Display < history.Count - 1;
            if (history.Display < 0)
            {
                cpu.Text = "Waiting for frames";
                gpu.Text = cursor.Text = summary.Text = detail.Text = passes.Text = "";
                return;
            }
            var sample = history[history.Display];
            cpu.Text = $"CPU {sample.Cpu:F2} ms";
            gpu.Text = sample.Gpu == null ? "GPU —" : $"GPU {sample.Gpu:F2} ms";
            cursor.Text = $"#{sample.Id}";
            summary.Text = $"P95 {history.CpuP95():F2} ms  ·  {sample.Allocated / 1024.0:F1} KB alloc  ·  {sample.Draws} draws";
            detail.Text = $"Sim {sample.Tick:F2}  ·  Build {sample.Build:F2}  ·  Submit {sample.Submit:F2} ms";
            ToolTip.SetTip(summary, $"{sample.Graphics / 1048576.0:F2} MB buffers and images   ·   " +
                $"{sample.Assets / 1048576.0:F2} MB assets\n" +
                $"VMA   {sample.Allocator.AllocationCount:N0} allocations   ·   {sample.Allocator.AllocationBytes / 1048576.0:F2} MB\n" +
                $"Reserved   {sample.Allocator.BlockCount:N0} blocks   ·   {sample.Allocator.BlockBytes / 1048576.0:F2} MB\n" +
                $"{sample.Triangles:N0} triangles   ·   " +
                $"{sample.Bodies} bodies   ·   {sample.Voices} voices" +
                (sample.Skinning.Dispatches == 0 ? "" : $"\nSkinning   {sample.Skinning.Dispatches} dispatches   ·   " +
                    $"{sample.Skinning.Vertices:N0} vertices\n{sample.Skinning.PaletteBytes / 1024.0:F2} KB pose   ·   " +
                    $"{sample.Skinning.SourceBytes / 1024.0:F2} KB source"));
            passes.Text = sample.PassCount == 0 ? "No pass timestamps" :
                string.Join("\n", sample.Passes.Take(sample.PassCount).OrderByDescending(p => p.GpuMilliseconds ?? p.CpuMilliseconds)
                    .Select(p => $"{(p.Name.Length > 17 ? p.Name[..16] + "…" : p.Name),-17}{p.CpuMilliseconds,8:F3}" +
                        $"{(p.GpuMilliseconds?.ToString("F3") ?? "—"),8}{p.ThreadAllocatedBytes / 1024.0,8:F1}"));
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
