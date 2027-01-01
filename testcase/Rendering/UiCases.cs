using System.Diagnostics;
using System.Numerics;
using RuntimeProfiling;
using Toy3D;
using Toy3D.Assets;
using Toy3D.Core;
using Toy3D.Core.Geometry;
using Toy3D.Rendering;
using Toy3D.Scenes;
using Toy3D.UI;
using VulkanMemory;
using static Tests;
using F = Toy3D.Scenes.RenderFeature;

internal static class UiCases
{
    private static SceneWorld Headland() => SceneWorld.Load("Examples/Headland/Assets/Headland.toy3d");

    public static void Widgets()
    {
        TextEditing();
        RebuildInput();
        LargeCanvas();
        NestedScrolling();
        using var ui = new UiCanvas();
        bool check = false;
        int presses = 0, menu = 0;
        double value = 0;
        float scroll = 0;
        string text = "34";
        var size = new Vector2(260, 320);
        CanvasMesh Draw() => ui.Render(size, 1.25f, c =>
        {
            var rows = new StackLayout(new(10, 10, 240, 300), 4);
            c.CheckBox("check", rows.Next(30), "Toggle", check, b => check = b);
            c.Slider("slide", rows.Next(30), value, -1, 1, 0.01, v => value = v);
            c.TextBox("field", rows.Next(30), text, s => text = s, limit: 5);
            c.Button("disabled", rows.Next(30), "Disabled", () => presses++, enabled: false);
            c.DropDown("menu", rows.Next(30), ["Alpha", "Beta", "Gamma"], menu, n => menu = n);
            c.Tabs("tabs", rows.Next(30), ["Alpha", "Beta", "Gamma"], menu, n => menu = n);
            c.ScrollView("list", rows.Next(80), 160, scroll, v => scroll = v,
                r => c.Button("clipped", new(r.X, r.Y + 130, 100, 30), "Action", () => presses++));
        });
        void Click(Vector2 p) { ui.Down(p); ui.Up(p); Draw(); }
        var first = Draw();
        Check(ReferenceEquals(first, Draw()) && first.Width == 325 && first.Height == 400);
        Reject<ArgumentException>(() => new CanvasTexture(3, 2, new byte[6]));
        Click(new(20, 24));
        Check(check && first.Version != Draw().Version);
        Check(ui.Key(UiKey.Tab) && ui.Focused == "slide");
        ui.Key(UiKey.Right);
        Check(Math.Abs(value - 0.01) < 1e-6);
        Draw();
        ui.Down(new(35, 50));
        Check(ui.Captured && value < -0.5);
        ui.Move(new(400, 50));
        ui.Up(new(400, 50));
        Check(!ui.Captured && value == 1);
        Click(new(20, 88));
        ui.Input('9');
        ui.Key(UiKey.Escape);
        Check(text == "34");
        Draw();
        Click(new(20, 88));
        foreach (char ch in "123456") ui.Input(ch);
        ui.Key(UiKey.Backspace);
        ui.Key(UiKey.Left, true);
        ui.Input('7');
        ui.Key(UiKey.Enter);
        Check(text == "1237" && !ui.Editing);
        Click(new(20, 121));
        Check(presses == 0);
        Click(new(20, 158));
        Check(ui.MenuOpen);
        ui.Key(UiKey.Down);
        ui.Key(UiKey.Enter);
        Check(menu == 1 && !ui.MenuOpen);
        Draw();
        Click(new(230, 194));
        Check(menu == 2);
        Click(new(25, 350));
        Check(presses == 0);
        ui.Move(new(25, 250));
        ui.Wheel(-10);
        Draw();
        Click(new(25, 282));
        Check(scroll == 80 && presses == 1);
        ui.Invalidate();
        ui.Render(size, 1, c =>
        {
            c.RadioButton("radio", new(8, 8, 120, 32), "First", false, () => menu = 0);
            c.RadioButton("radio2", new(8, 48, 120, 32), "Second", true, () => menu = 1);
        });
        ui.Down(new(14, 23));
        ui.Up(new(14, 23));
        Check(menu == 0);
        var camera = new CameraView(Matrix4x4.Identity, 1.6f, 0.1f, 500, 1);
        var viewport = new Vector2(1280, 800);
        var world = CanvasPlacement.World(viewport, size, camera, Matrix4x4.CreateRotationY(0.3f) *
            Matrix4x4.CreateTranslation(0, 1, -4), 1.5f);
        var behind = CanvasPlacement.World(viewport, size, camera, Matrix4x4.CreateTranslation(0, 0, 2), 1.5f);
        Check(!behind.TryLocal(viewport / 2, out _));
        foreach (var placement in new[] { world, CanvasPlacement.Screen(viewport, size, new(22, 35), 1.75f) })
        foreach (var p in new[] { Vector2.Zero, size / 2, size, new Vector2(72, 23) })
            Check(placement.TryLocal(placement.Project(p), out var local) && Vector2.Distance(p, local) < 0.01f);
    }

    private static void NestedScrolling()
    {
        using var ui = new UiCanvas();
        var size = new Vector2(250, 240);
        Box pane = new(10, 10, 160, 100);
        float outer = 0, inner = 0;
        int changes = 0;
        void Draw()
        {
            ui.Invalidate();
            ui.Render(size, 1, c => c.ScrollView("parent", pane, 350, outer, value => outer = value, rows =>
                c.ScrollView("child", new(rows.X, rows.Y + 40, 125, 80), 170, inner,
                    value => { inner = value; changes++; }, cells =>
                    {
                        c.Button("first", new(cells.X, cells.Y, 100, 20), "", static () => { });
                        c.Button("last", new(cells.X, cells.Y + 150, 100, 20), "", static () => { });
                    })));
        }

        Draw();
        ui.Move(new(50, 115));
        Check(!ui.Wheel(-1) && outer == 0 && inner == 0);
        ui.Move(new(50, 70));
        Check(!ui.Wheel(float.NaN) && !ui.Wheel(float.PositiveInfinity) && !ui.Wheel(0));
        Check(ui.Wheel(-1) && inner == 38 && outer == 0);
        Check(ui.Wheel(-10) && inner == 90 && outer == 0);
        Check(ui.Wheel(-1) && inner == 90 && outer == 38 && changes == 2);
        Draw();
        Check(ui.Wheel(1) && inner == 52 && outer == 38);
        outer = inner = 0;
        Draw();
        Check(ui.Focus("last") && inner == 90 && outer == 20);
        Check(ui.Focus("last") && inner == 90 && outer == 20);
        Check(ui.Key(UiKey.Tab, true) && ui.Focused == "first" && inner == 0 && outer == 20);
        Check(ui.Key(UiKey.Tab) && inner == 90 && outer == 20);
        Draw();
        Check(ui.Move(ui.BoundsOf("last")!.Value.Center) && ui.Hovered("last"));

        outer = inner = 0;
        ui.Invalidate();
        ui.Render(size, 1, c =>
        {
            c.ScrollView("back", pane, 200, 0, v => outer = v, _ => { });
            c.Mask(pane, 32, () => c.ScrollView("front", pane, 200, 0, v => inner = v, _ => { }));
        });
        ui.Move(new(11, 11));
        Check(ui.Wheel(-1) && inner == 0 && outer == 38);
        ui.Move(pane.Center);
        Check(ui.Wheel(-10) && inner == 100 && outer == 38);
        Check(ui.Wheel(-1) && inner == 100 && outer == 38);
        void Scroll()
        {
            for (int i = 0; i < 4096; i++) ui.Wheel(i % 2 == 0 ? 1 : -1);
        }
        Scroll();
        long before = GC.GetAllocatedBytesForCurrentThread();
        Scroll();
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Console.WriteLine($"[UI] Nested scrolling, 4096 wheel inputs {bytes} B");
        Check(bytes < 4096 && inner == 100 && outer == 38);

        ui.Render(size, 1, c => c.ScrollView("large", pane, 440, 0, v => outer = v,
            r => c.Button("tall", new(r.X, r.Y + 70, 100, 150), "", static () => { })));
        Check(ui.Focus("tall") && outer == 70 && ui.Focus("tall") && outer == 70);
        ui.Blur();
        ui.Move(pane.Center);
        ui.Render(size, 1, c => c.ScrollView("error", pane, 200, 0, _ => throw new IOException(), _ => { }));
        Check(!ui.Dirty);
        Reject<IOException>(() => ui.Wheel(-1));
        Check(ui.Dirty);
        Reject<ArgumentOutOfRangeException>(() => ui.Render(size, 1, c =>
            c.ScrollView("none", pane, float.NaN, 0, _ => { }, _ => { })));
        Reject<ArgumentOutOfRangeException>(() => ui.Render(size, 1, c =>
            c.ScrollView("none", pane, 10, float.NaN, _ => { }, _ => { })));
    }

    private static void LargeCanvas()
    {
        using var ui = new UiCanvas();
        const int count = 4096, repeats = 32;
        var ids = Enumerable.Range(0, count).Select(x => $"cell/{x}").ToArray();
        var size = new Vector2(1024);
        static Box Cell(int i) => new((i % 64) * 16, (i / 64) * 16, 16, 16);
        Action<UiCanvas> grid = c =>
        {
            for (int i = 0; i < count; i++)
                c.Button(ids[i], Cell(i), "", static () => { }, flat: true);
        };
        void Draw()
        {
            ui.Invalidate();
            ui.Render(size, 1, grid);
        }
        for (int i = 0; i < 8; i++) Draw();
        long before = GC.GetAllocatedBytesForCurrentThread();
        long start = Stopwatch.GetTimestamp();
        for (int i = 0; i < repeats; i++) Draw();
        double redraw = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        long allocated = (GC.GetAllocatedBytesForCurrentThread() - before) / repeats;
        start = Stopwatch.GetTimestamp();
        for (int i = 0; i < count; i++)
        {
            int n = i * 991 % count;
            Check(ui.BoundsOf(ids[n]) == Cell(n));
            Check(ui.Key(UiKey.Tab) && ui.Focused == ids[i]);
        }
        Check(ui.Key(UiKey.Tab) && ui.Focused == ids[0]);
        Check(ui.Key(UiKey.Tab, true) && ui.Focused == ids[^1]);
        double lookup = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        // Warm the same loop so tiered compilation of a long scan is outside the allocation sample.
        void MoveCells()
        {
            for (int i = 0; i < count * 4; i++)
            {
                int n = i * 997 % count;
                Check(ui.Move(Cell(n).Center) && ui.Hovered(ids[n]));
            }
        }
        MoveCells();
        before = GC.GetAllocatedBytesForCurrentThread();
        start = Stopwatch.GetTimestamp();
        MoveCells();
        double pointer = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        long events = GC.GetAllocatedBytesForCurrentThread() - before;
        Console.WriteLine($"[UI] {count} controls, {allocated} B and {redraw / repeats:F3} ms per draw, " +
            $"lookup + Tab {lookup:F2} ms, {count * 4} moves {pointer:F2} ms / {events} B after warmup");
        Check(allocated < 1024 && events < count);

        ui.Blur();
        ui.Invalidate();
        ui.Render(size, 1, c =>
        {
            grid(c);
            for (int i = 0; i < 16; i++) Check(c.BoundsOf(ids[i]) == Cell(i));
            c.Clip(new(4, 0, 12, 16), () => c.Button("top", Cell(0), "", static () => { }));
            c.Mask(Cell(0), 8, () => c.Button("round", Cell(0), "", static () => { }));
            c.Button(ids[0], Cell(1), "", static () => { });
        });
        for (int i = 0; i < 16; i++) Check(ui.BoundsOf(ids[0]) == Cell(0) && ui.BoundsOf("round") == Cell(0));
        for (int i = 0; i < 4; i++) Check(ui.Move(Cell(count - 1).Center) && ui.Hovered(ids[^1]));
        Check(ui.Move(new(0, 0)) && ui.Hovered(ids[0]));
        Check(ui.Move(new(15, 0)) && ui.Hovered("top"));
        Check(ui.Move(new(8, 8)) && ui.Hovered("round"));
        Check(ui.Move(new(16, 0)) && ui.Hovered(ids[0]));
        Check(!ui.Move(new(1024, 0)) && !ui.Hovered(ids[0]));
        ui.Render(size, 1, c => c.Button("only", Cell(2), "", static () => { }));
        Check(!ui.Focus(ids[0]) && ui.BoundsOf("top") == null && ui.Focus("only"));
        Check(ui.Move(Cell(2).Center) && ui.Hovered("only"));
    }

    private static void RebuildInput()
    {
        using var ui = new UiCanvas();
        Vector2 size = new(220, 180);
        Box row = new(4, 4, 160, 36);
        int calls = 0, choice = -1;
        string text = "initial";
        void Draw(Action<UiCanvas> draw)
        {
            ui.Invalidate();
            ui.Render(size, 1, draw);
        }

        Draw(c => c.TextBox("name", row, text, _ => calls++));
        Check(ui.Focus("name") && ui.Input("ab"));
        Draw(c => c.TextBox("name", row, text, value => text = value, limit: 3));
        Check(ui.Input("c") && ui.Input("d") && ui.Key(UiKey.Enter));
        Check(text == "abc" && calls == 0);
        Check(ui.Focus("name"));
        Draw(c => c.TextBox("name", row, "external", _ => calls++));
        Check(ui.Key(UiKey.Enter) && calls == 0);
        Check(ui.Focus("name") && ui.Input("cancel"));
        Draw(c => c.Button("name", row, "Replaced", () => calls++));
        Check(!ui.Editing && !ui.HasFocus && !ui.Input("ignored") && !ui.Key(UiKey.Enter));

        Draw(c => c.DropDown("list", row, ["a", "b", "c"], 2, _ => calls++));
        Check(ui.Focus("list") && ui.Key(UiKey.Enter) && ui.MenuOpen);
        Draw(c => c.DropDown("list", row, ["only"], 0, i => choice = i));
        Check(ui.Key(UiKey.Enter) && !ui.MenuOpen && choice == 0 && calls == 0);
        var items = new List<string> { "one", "two" };
        Draw(c => c.DropDown("list", row, items, 1, _ => calls++));
        Check(ui.Key(UiKey.Enter));
        items.Clear();
        Check(ui.Key(UiKey.Enter) && !ui.MenuOpen && calls == 0);

        Draw(c => c.Button("action", row, "Press", () => calls++));
        ui.Down(row.Center);
        Check(ui.Captured);
        Reject<IOException>(() => Draw(c =>
        {
            c.Button("action", row, "Partial", () => calls++);
            throw new IOException("Draw aborted");
        }));
        Check(ui.Dirty && !ui.HasFocus && !ui.Captured && ui.BoundsOf("action") == null);
        Check(!ui.Up(row.Center) && !ui.Focus("action") && !ui.Key(UiKey.Enter) && calls == 0);
        int drags = 0;
        Draw(c => c.Slider("slider", row, 0, 0, 1, 0.1, _ => { if (++drags == 2) c.Blur(false); }));
        Check(ui.Down(row.Center) && ui.Up(new(210, 170)) && !ui.Captured && drags == 2);
        Draw(c => c.TextBox("save", row, "", _ => throw new IOException("Save failed")));
        Check(ui.Focus("save") && ui.Input("message"));
        Draw(c => c.TextBox("save", row, "", _ => throw new IOException("Save failed")));
        Check(!ui.Dirty);
        Reject<IOException>(() => ui.Blur());
        Check(ui.Dirty && !ui.HasFocus && !ui.Editing);
        Draw(c => c.Button("ok", row, "OK", () => calls++));
        Check(ui.Down(row.Center) && ui.Up(row.Center) && calls == 1);
        ui.Down(row.Center);
        ui.Dispose();
        Check(!ui.HasFocus && !ui.Captured && !ui.MenuOpen && !ui.Up(row.Center));
    }

    private static void TextEditing()
    {
        using var ui = new UiCanvas();
        string text = new('w', 2048);
        int limit = 4096;
        void Draw() => ui.Render(new(300, 48), 1, c =>
            c.TextBox("path", new(0, 0, 300, 40), text, s => text = s, limit: limit));
        void Click()
        {
            ui.Down(new(275, 20));
            ui.Up(new(275, 20));
        }
        Draw();
        Check(ui.Focus("path"));
        Draw();
        Click();
        long before = GC.GetAllocatedBytesForCurrentThread();
        long start = Stopwatch.GetTimestamp();
        for (int i = 0; i < 8; i++) Click();
        double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Console.WriteLine($"[UI caret] 2048 characters, eight clicks {ms:F4} ms, {bytes} B");
        Check(bytes == 0);
        ui.Key(UiKey.Escape);

        void Begin(string initial, int max = 4096)
        {
            text = initial;
            limit = max;
            ui.Invalidate();
            Draw();
            Check(ui.Focus("path"));
        }
        void Commit(string expected)
        {
            Check(ui.Key(UiKey.Enter) && !ui.Editing && text == expected);
        }

        // A redraw between press and release must not cancel the initial selection.
        text = "old";
        Draw();
        ui.Down(new(30, 18));
        Draw();
        ui.Up(new(30, 18));
        Check(ui.Input("新值"));
        Commit("新值");

        const string family = "👩‍👩‍👦", accent = "e\u0301";
        Begin("A" + family + accent + "B");
        ui.Key(UiKey.End);
        ui.Key(UiKey.Left);
        ui.Key(UiKey.Backspace);
        ui.Key(UiKey.Left, true);
        Check(ui.Input("🚀"));
        Commit("A🚀B");
        Begin("A" + family + accent + "B");
        ui.Key(UiKey.Home);
        ui.Key(UiKey.Right);
        ui.Key(UiKey.Delete);
        ui.Key(UiKey.Right);
        ui.Input('C');
        Commit("A" + accent + "CB");

        Begin("replace", 3);
        Check(!ui.Input("\uD83D!") && !ui.Input("a\nb") && !ui.Input('\uDE80'));
        foreach (char c in "🚀AB") Check(ui.Input(c));
        Commit("🚀A");
        Begin("A", 2);
        ui.Key(UiKey.End);
        Check(ui.Input("🚀"));
        Commit("A");
        Begin("A");
        Check(ui.Input('\uD83D'));
        ui.Key(UiKey.End);
        Check(!ui.Input('\uDE80'));
        Commit("A");

        Begin("A" + family + "B");
        Draw();
        float x = 9 + ui.Measure("A") + ui.Measure(family) * 0.72f;
        ui.Down(new(x, 20));
        ui.Up(new(x, 20));
        ui.Input('!');
        Commit("A" + family + "!B");

        ui.Invalidate();
        ui.Render(new(280, 60), 1, c =>
        {
            c.TextBox("tiny", new(0, 0, 10, 20), "A", _ => { });
            c.Button("next", new(25, 0, 100, 22), "Next", () => { });
        });
        Check(ui.Key(UiKey.Tab, true) && ui.Focused == "next");
        Check(ui.Key(UiKey.Tab) && ui.Focused == "tiny");
        ui.Render(new(280, 60), 1, c => c.TextBox("tiny", new(0, 0, 10, 20), "A", _ => { }));
        Check(ui.Key(UiKey.Tab, true) && ui.Focused == "tiny");
    }

    public static void Controls()
    {
        using var scene = Headland();
        using var assets = new AssetManager();
        using var frame = new SceneFrame(assets);
        using var gpu = SceneRenderer.CreateHeadless(new FrameProfiler(default), BufferAlgorithms.Tlsf);
        using var target = new FloatRenderTarget(gpu, 480, 270);
        frame.Build(scene, 16f / 9);
        var coast = frame.Coast!;
        var world = coast.World;
        var controls = new RenderControls(scene, world);
        using var panel = new RenderPanel(scene, controls);
        var ui = panel.Canvas;
        var original = scene.Serialize();
        var seen = new HashSet<F>();
        void Layout()
        {
            frame.Build(scene, 16f / 9);
            panel.AddTo(frame, 1600, 900, gpu.ActiveCoast);
        }
        Box BoxOf(string id) => ui.BoundsOf(id) ?? throw new InvalidOperationException("Missing " + id);
        void Click(string id)
        {
            var point = panel.Placement.Project(BoxOf(id).Center);
            panel.Down(point);
            panel.Up(point);
            Layout();
        }
        void Select(int index)
        {
            Click("group");
            Click("group/item/" + index);
        }
        void Submit(F f, bool enabled)
        {
            Check(controls.Enabled(f) == enabled && world.IsEnabled(f) == enabled, $"UI {f} {enabled}");
            Check(coast.On(f) == enabled, $"Camera {f} {enabled}");
            target.RenderScene(frame);
            Check(gpu.ActiveCoast!.Value.Disabled == world.DisabledMask, $"GPU {f} {enabled}");
        }

        Layout();
        for (int i = 0; i < RenderControls.FeatureGroups.Count; i++)
        {
            Select(i);
            foreach (var f in RenderControls.FeatureGroups[i].Features)
            {
                Check(seen.Add(f));
                var id = "feature/" + (int)f;
                bool initial = controls.Enabled(f);
                Click(id);
                Submit(f, !initial);
                Click(id);
                Submit(f, initial);
                Click("debug/" + (int)f);
                target.RenderScene(frame);
                Check(world.DebugFeature == f && gpu.ActiveCoast?.Debug == f, $"Debug {f}");
                Click("beauty");
                Check(world.DebugFeature == F.None);
            }
            Click("reset");
            Check(original.SequenceEqual(scene.Serialize()), "Restore original scene");
        }
        Check(seen.Count == 84 && seen.SetEquals(Enum.GetValues<F>().Skip(1)));

        var parameters = panel.Parameters.All;
        Check(parameters.Select(p => p.Id).Distinct().Count() == parameters.Count);
        foreach (var item in parameters)
        {
            Select(item.Group);
            string id = "parameter/" + item.Id;
            Check(ui.Focus(id), id);
            Layout();
            object before = item.Value;
            if (before is bool) ui.Key(UiKey.Space);
            else if (before is Enum)
            {
                ui.Key(UiKey.Enter);
                Layout();
                ui.Key(UiKey.Down);
                ui.Key(UiKey.Enter);
            }
            else if (before is string)
            {
                foreach (var ch in "test.cube") ui.Input(ch);
                ui.Key(UiKey.Enter);
            }
            else
            {
                var (min, max, step) = item.Range;
                Check(double.IsFinite(min + max + step) && min < max && step > 0, id);
                ui.Key(item.Number < max ? UiKey.Right : UiKey.Left);
            }
            Check(!Equals(before, item.Value), "Change " + id);
            Layout();
            Click("reset");
            Check(Equals(before, item.Value));
        }
        panel.Search();
        foreach (char c in "ssr") ui.Input(c);
        Layout();
        Check(ui.BoundsOf("feature/19") != null && ui.BoundsOf("feature/1") == null);
        Click("clear");
        Select(6);
        Click("parameter/Hour/value");
        foreach (char c in "NaN") ui.Input(c);
        ui.Key(UiKey.Enter);
        Check(panel.Parameters.Error != null && float.IsFinite(coast.Sky.Hour));
        Layout();
        Click("reset");
        Check(original.SequenceEqual(scene.Serialize()));
        Console.WriteLine($"[UI] {seen.Count} switches + debug views · {parameters.Count} parameter controls · {gpu.DeviceName}");
    }

    public static void Render(string? directory)
    {
        using var scene = Headland();
        using var assets = new AssetManager();
        using var frame = new SceneFrame(assets);
        using var gpu = SceneRenderer.CreateHeadless(new FrameProfiler(default), BufferAlgorithms.Tlsf);
        const int w = 1600, h = 900;
        using var target = new FloatRenderTarget(gpu, w, h);
        frame.Build(scene, (float)w / h);
        var coast = frame.Coast!;
        using var panel = new RenderPanel(scene, new(scene, coast.World), gpu.IsCanvasPointVisible);
        void Build()
        {
            frame.Build(scene, (float)w / h);
            panel.AddTo(frame, w, h, gpu.ActiveCoast);
        }
        void Save(string name, Vector4[] pixels)
        {
            Check(pixels.All(p => float.IsFinite(p.LengthSquared()) && Math.Abs(1 - p.W) < 0.001f));
            if (directory != null) VisibilityCases.Save(directory, name, pixels, w, h);
        }
        var scenePixels = target.DrawScene(frame, 8).ToArray();
        ulong baseImages = gpu.Statistics.ImageBytes;
        Build();
        var pixels = target.DrawScene(frame).ToArray();
        Save("headland-ui", pixels);
        int sample = 100 * w + 1275;
        Check(Vector4.Distance(pixels[sample], scenePixels[sample]) > 0.1f);
        Check(Vector4.Distance(pixels[100], scenePixels[100]) < 0.1f);
        long bytes = gpu.CanvasUploadBytes;
        var mesh = frame.Overlays.Single().Mesh;
        var counters = gpu.LastCanvas;
        Console.WriteLine($"[UI] {counters}");
        Check(counters.Draws == mesh.Batches.Length && counters.Draws == 1 && counters.Vertices >= 1000);
        Check(counters.Indices == mesh.Indices.Length && counters.Vertices == mesh.Vertices.Length);
        Check(bytes == counters.GeometryUploadBytes + counters.TextureUploadBytes && bytes > 0);
        Check(gpu.Statistics.ImageBytes >= baseImages + (ulong)counters.TextureUploadBytes);
        Check(gpu.LastGraph[^2].Name == "UI" && gpu.LastGraph[^1].Name == "Output");
        Build();
        target.RenderScene(frame);
        Check(bytes == gpu.CanvasUploadBytes, "Static UI uploaded more than once");
        gpu.ProfilePasses = true;
        var samples = new List<double>();
        for (int i = 0; i < 32; i++)
        {
            Build();
            target.RenderScene(frame);
            var timing = gpu.LastPassTimings[^2];
            Check(timing.Name == "UI" && gpu.LastCanvas is { Draws: 1, GeometryUploadBytes: 0, TextureUploadBytes: 0 });
            if (timing.GpuMilliseconds is { } ms) samples.Add(ms);
        }
        gpu.ProfilePasses = false;
        if (samples.Count == 32)
        {
            samples.Sort();
            Console.WriteLine($"[UI] Warm GPU P50 {(samples[15] + samples[16]) / 2:F4} ms, P95 {samples[30]:F4} ms on {samples.Count} frames");
        }
        var hover = panel.Placement.Project(panel.Canvas.BoundsOf("feature/70")!.Value.Center);
        panel.Move(hover);
        Build();
        target.RenderScene(frame);
        Check(gpu.LastCanvas is { GeometryUploadBytes: > 0, TextureUploadBytes: 0, Draws: 1 });
        Console.WriteLine($"[UI] Hover upload {gpu.LastCanvas.GeometryUploadBytes} bytes");
        panel.Move(new(-1, -1));
        var hour = panel.Canvas.BoundsOf("parameter/Hour")!.Value;
        var midnight = panel.Placement.Project(new Vector2(hour.X + 6, hour.Center.Y));
        panel.Down(midnight);
        panel.Up(midnight);
        Build();
        Check(coast.Sky.Hour < 0.01f);
        var night = target.DrawScene(frame, 4).ToArray();
        Check(CoastFixture.Difference(pixels, night) > 0.12, "Changing time of day changes actual lighting");
        panel.Parameters.Reset();
        panel.Pin();
        Build();
        var pinned = target.DrawScene(frame, 6).ToArray();
        Save("headland-world", pinned);
        Check(CoastFixture.Difference(pixels, pinned) > 0.015);
        var point = panel.Placement.Project(panel.Canvas.BoundsOf("feature/70")!.Value.Center);
        panel.Down(point);
        panel.Up(point);
        Check(coast.Sky.Weather == Weather.Rain);
        Build();
        target.RenderScene(frame);
        panel.ToggleVisibility();
        Build();
        Check(frame.Overlays.Count == 0);
        target.RenderScene(frame);
        Check(gpu.Statistics.ImageBytes == baseImages, "Hidden UI released slot image");
        using var solid = new UiCanvas();
        var image = solid.Render(new(64, 64), 1, ui => ui.Panel(ui.Bounds, new(255, 0, 255), 0));
        var pose = Matrix4x4.CreateTranslation(0, 0, -3000) * frame.Camera.World;
        var far = CanvasPlacement.World(new(w, h), new(64, 64), frame.Camera, pose, 4000);
        frame.Overlays.Add(far.Layer(image));
        var withDepth = target.DrawScene(frame).ToArray();
        Vector2 uv = new(1f / 3, 2f / 3);
        Check(far.TryLocal(uv * new Vector2(w, h), out _, out float depth));
        Check(!gpu.IsCanvasPointVisible(uv, depth) && gpu.IsCanvasPointVisible(uv, 0));
        frame.Overlays[0] = far.Layer(image) with { DepthTest = false };
        var withoutDepth = target.DrawScene(frame).ToArray();
        int probe = h * 2 / 3 * w + w / 3;
        Check(withoutDepth[probe].X > 0.99f && withoutDepth[probe].Z > 0.99f);
        Check(Vector4.Distance(withDepth[probe], withoutDepth[probe]) > 0.2f, "World UI hidden by scene depth");
        // Changing UI geometry while the camera replays a frame must not replay the old UI.
        coast.Film.FrameGeneration = true;
        bool replayed = false;
        for (int i = 0; i < 8; i++)
        {
            frame.Build(scene, (float)w / h);
            var top = new Vector2(10 + 100 * i, 10);
            frame.Overlays.Add(CanvasPlacement.Screen(new(w, h), new(64, 64), top).Layer(image));
            var replay = target.DrawScene(frame);
            if (!gpu.LastGraph.Any(pass => pass.Name == "Composite") || gpu.LastGraph.Count > 5) continue;
            Check(replay[32 * w + 32 + 100 * i] == new Vector4(1, 0, 1, 1));
            Check(gpu.LastCanvas is { Draws: 1, GeometryUploadBytes: 0, TextureUploadBytes: 0 });
            replayed = true;
            break;
        }
        Check(replayed, "Expected history presentation with UI");
        using var demo = SceneWorld.Demo();
        frame.Build(demo, (float)w / h);
        var back = CanvasPlacement.World(new(w, h), new(64, 64), frame.Camera,
            Matrix4x4.CreateTranslation(0, 0, -15) * frame.Camera.World, 20);
        var front = CanvasPlacement.Screen(new(w, h), new(64, 64), new(20, 20));
        frame.Overlays.Add(back.Layer(image));
        frame.Overlays.Add(front.Layer(image));
        var forward = target.DrawScene(frame);
        var frontPixel = forward[40 * w + 40];
        Check(gpu.ActiveCoast == null && frontPixel == new Vector4(1, 0, 1, 1),
            $"Forward canvas {frontPixel}, coast={gpu.ActiveCoast}, {gpu.LastCanvas}");
        var pixel = new Vector2(w * 0.43f, h * 0.52f);
        Check(back.TryLocal(pixel, out _, out float behindCube));
        Check(!gpu.IsCanvasPointVisible(pixel / new Vector2(w, h), behindCube));
        Check(forward[(int)pixel.Y * w + (int)pixel.X].Z < 0.9f);
        frame.Build(demo, (float)w / h);
        Check(frame.Overlays.Count == 0);
        target.RenderScene(frame);
        Console.WriteLine($"[UI] {gpu.DeviceName} · {w}×{h} · first upload {bytes} bytes · cached upload 0 bytes");
    }
}
