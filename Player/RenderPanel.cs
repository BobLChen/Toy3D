using System.Numerics;
using Toy3D.Rendering;
using Toy3D.Scenes;
using Toy3D.UI;
using static Toy3D.Scenes.RenderControls;
using F = Toy3D.Scenes.RenderFeature;

/// <summary>The same controls and input state travel with the panel when pinned to the scene.</summary>
internal sealed class RenderPanel : IDisposable
{
    private const float Width = 368, FeatureHeight = 35, ParameterHeight = 37;
    private static readonly string[] Groups = FeatureGroups.Select((g, i) => $"{i + 1:00}    {g.Name}").ToArray();
    private static readonly F[] Features = FeatureGroups.SelectMany(g => g.Features).Order().ToArray();
    private readonly string _title;
    private readonly RenderControls _controls;
    private readonly Action<UiCanvas> _draw;
    private readonly RenderingParameters _parameters;
    private readonly Coast _world;
    private int _group = 6;
    private string _query = "";
    private float _scroll;
    private CoastStatus? _status;
    private Matrix4x4? _anchor;
    private Vector2 _pointer = new(-1, -1);
    private Vector2 _size, _viewport;
    private readonly Func<Vector2, float, bool>? _visibleAt;

    public UiCanvas Canvas { get; } = new();
    public CanvasPlacement Placement { get; private set; }
    public bool Visible { get; private set; } = true;
    public bool Pinned { get; private set; }
    public bool BlocksCamera => Visible && (Canvas.Editing || Canvas.MenuOpen || Canvas.Captured);
    public RenderingParameters Parameters => _parameters;

    public RenderPanel(SceneWorld scene, RenderControls controls, Func<Vector2, float, bool>? visibleAt = null)
    {
        _visibleAt = visibleAt;
        _world = controls.World;
        _controls = controls;
        _parameters = new(scene, controls);
        _title = scene.Settings.Name.ToUpperInvariant();
        _draw = Draw;
    }

    public void ToggleVisibility()
    {
        Canvas.Blur();
        Visible = !Visible;
    }

    public void Pin()
    {
        Canvas.Blur();
        Pinned = !Pinned;
        _anchor = null;
        Visible = true;
    }

    public void Search()
    {
        Visible = true;
        Canvas.Focus("search");
    }

    public void Escape()
    {
        if (Canvas.Editing || Canvas.MenuOpen) Canvas.Key(UiKey.Escape);
        else if (_query != "") Clear();
        else if (_world.DebugFeature != F.None || _world.View != CoastView.Beauty) _controls.Inspect(F.None);
        else if (Pinned) Pin();
        else ToggleVisibility();
        Canvas.Invalidate();
    }

    public void AddTo(SceneFrame frame, int width, int height, CoastStatus? status, float dpi = 1)
    {
        if (!Visible || width < 1 || height < 1) return;
        if (_status != status) { _status = status; Canvas.Invalidate(); }
        var viewport = _viewport = new Vector2(width, height);
        float scale = Math.Min(Math.Clamp(dpi, 1, 2), Math.Min(width / (Width + 14), height / 450f));
        float margin = MathF.Round(Math.Min(22 * scale, height * 0.025f));
        _size = new(Width, Math.Clamp(MathF.Floor((height - 2 * margin) / scale), 410, 842));
        if (Pinned)
        {
            // Anchor once in camera space. Fly past it or look back at it from another angle.
            _anchor ??= Matrix4x4.CreateRotationY(-0.28f) * Matrix4x4.CreateTranslation(0.66f, 0, -3) * frame.Camera.World;
            float panelHeight = 4.6f / MathF.Abs(frame.Camera.Projection.M22);
            Placement = CanvasPlacement.World(viewport, _size, frame.Camera, _anchor.Value, panelHeight * Width / _size.Y);
        }
        else
        {
            var topLeft = new Vector2(MathF.Round(width - margin - scale * Width), margin);
            Placement = CanvasPlacement.Screen(viewport, _size, topLeft, scale);
        }
        if (Pinned && !Canvas.Captured) Canvas.Move(Local(_pointer));
        var mesh = Canvas.Render(_size, Pinned ? Math.Max(1.25f, scale) : scale, _draw);
        frame.Overlays.Add(Placement.Layer(mesh));
    }

    private Vector2 Local(Vector2 point) => Placement.TryLocal(point, out var local) ? local : new(-1, -1);
    public void Move(Vector2 point) { _pointer = point; if (Visible) Canvas.Move(Local(point)); }
    public void Down(Vector2 point)
    {
        _pointer = point;
        if (!Visible) return;
        if (Placement.TryLocal(point, out var local, out var depth) &&
            (!Placement.DepthTest || !Canvas.Bounds.Contains(local) || _visibleAt?.Invoke(point / _viewport, depth) != false))
            Canvas.Down(local);
        else Canvas.Blur();
    }
    public void Up(Vector2 point) { _pointer = point; if (Visible) Canvas.Up(Local(point)); }
    public void Wheel(float lines) { if (Visible) Canvas.Wheel(lines); }

    private void Clear()
    {
        Canvas.Blur();
        _query = "";
        _scroll = 0;
    }

    private void Group(int index)
    {
        Clear();
        _group = (index + Groups.Length) % Groups.Length;
    }

    private void Draw(UiCanvas ui)
    {
        var t = ui.Theme;
        float h = _size.Y;
        var panel = ui.Bounds.Inset(1, 1);
        ui.Gradient(panel, new(22, 32, 44, 251), t.Panel, Vector2.UnitY, 15);
        ui.Mask(panel, 15, () => ui.Gradient(new(0, 0, Width, 128), t.Accent.WithAlpha(13),
            t.Accent.WithAlpha(0), Vector2.UnitY, 0));
        ui.Panel(panel, t.Edge, 15, 1);
        DrawHeader(ui);
        bool searching = _query.Length != 0;
        if (searching)
        {
            ui.Label(new(20, 110, 220, 32), "Results in all groups", 14, face: Face.Strong);
            ui.Button("clear", new(265, 111, 83, 29), "Clear filter", Clear);
        }
        else
        {
            ui.DropDown("group", new(19, 109, 255, 33), Groups, _group, Group);
            ui.Button("previous", new(280, 109, 32, 33), "", () => Group(_group - 1), icon: (r, c) => Arrow(r, c, -1));
            ui.Button("next", new(316, 109, 33, 33), "", () => Group(_group + 1), icon: (r, c) => Arrow(r, c, 1));
        }
        float y = 152;
        if (_world.DebugFeature != F.None || _world.View != CoastView.Beauty)
            y = DebugBanner(ui, y);
        string filter = _query.Trim();
        bool Matches(string name) => name.Contains(filter, StringComparison.OrdinalIgnoreCase);
        IReadOnlyList<F> features = searching ? Features.Where(f => Matches(Title(f)) || Matches(f.ToString()) ||
            (int.TryParse(filter.TrimStart('#'), out int number) && (int)f == number)).ToArray() : FeatureGroups[_group].Features;
        var parameters = _parameters.All.Where(p => searching ? Matches(p.Label) || Matches(p.Id) : p.Group == _group)
            .OrderBy(p => Priority(p.Id)).ToArray();

        float featureBlock = features.Count == 0 ? 0 : features.Count * FeatureHeight + 33;
        float parameterBlock = parameters.Length == 0 ? 0 : parameters.Length * ParameterHeight + 38;
        var body = new Box(19, y, Width - 27, h - 72 - y);
        float total = featureBlock + parameterBlock + 6;
        _scroll = Math.Clamp(_scroll, 0, Math.Max(0, total - body.Height));
        ui.ScrollView("scroll", body, total, _scroll, v => _scroll = v, content =>
        {
            var rows = new StackLayout(content);
            if (features.Count > 0)
            {
                var section = rows.Next(33);
                Section(ui, section, "FEATURES", features.Count);
                if (parameters.Length > 0 && total > body.Height)
                    ui.Button("jump", section.End(102).Inset(0, 3), "Parameters  ↓", () => _scroll = featureBlock, flat: true);
                foreach (var feature in features) FeatureRow(ui, rows.Next(FeatureHeight), feature);
            }
            if (parameters.Length > 0)
            {
                var section = rows.Next(38);
                Section(ui, section, "PARAMETERS", parameters.Length);
                if (features.Count > 0 && _scroll > 0)
                    ui.Button("top", section.End(92).Inset(0, 5), "Features  ↑", () => _scroll = 0, flat: true);
                foreach (var item in parameters) _parameters.Draw(ui, item, rows.Next(ParameterHeight));
            }
            if (features.Count + parameters.Length == 0)
                ui.Label(rows.Next(68), "No matching features or parameters", 13, t.Muted, align: TextAlign.Center);
        });
        Footer(ui, h);

        void Arrow(Box box, UiColor color, int sign)
        {
            var p = box.Center;
            ui.Line(p.X - sign * 2, p.Y - 4, p.X + sign * 2, p.Y, color, 1.5f);
            ui.Line(p.X - sign * 2, p.Y + 4, p.X + sign * 2, p.Y, color, 1.5f);
        }

        static int Priority(string name) => name switch
        {
            "Hour" or "Shadows" or "Occlusion" or "Reconstruction" or "ExposureEV" or "Bloom" => 0,
            "Weather" or "Scale" or "BloomThreshold" or "CloudCover" => 1,
            "Intensity" or "ApertureRadius" or "FocusDistance" => 2, _ => 3,
        };
    }

    private void DrawHeader(UiCanvas ui)
    {
        var t = ui.Theme;
        ui.Gradient(new(19, 18, 36, 36), t.Accent.WithAlpha(36), t.Accent.WithAlpha(12), Vector2.One, 10);
        for (int i = 0; i < 3; i++)
        {
            float x = 31 + i * 6, y = i == 1 ? 33 : i == 0 ? 39 : 37;
            ui.Line(x, 28, x, 44, t.Accent, 1.6f);
            ui.Circle(x, y, 3.3f, t.Panel);
            ui.Circle(x, y, 2.3f, t.Accent);
        }
        ui.Label(new(66, 13, 188, 26), "Render controls", 18, face: Face.Strong);
        ui.Label(new(67, 38, 172, 18), _title, 11, t.Muted, Face.Mono);
        ui.Button("pin", new(262, 20, 48, 31), Pinned ? "2D" : "3D", Pin, selected: Pinned);
        ui.Button("hide", new(316, 20, 33, 31), "", ToggleVisibility, flat: true, icon: (r, c) =>
        {
            var p = r.Center;
            ui.Line(p.X - 5, p.Y, p.X + 5, p.Y, c, 1.6f);
        });

        ui.TextBox("search", new(19, 66, 330, 35), _query, text => { _query = text; _scroll = 0; },
            $"Search {Features.Length} features and parameters", true, 64, padding: 33);
        ui.Circle(35, 82, 5, t.Muted, 1.4f);
        ui.Line(39, 86, 43, 90, t.Muted, 1.5f);
        if (_query.Length == 0 && !ui.Editing)
            ui.Label(new(293, 66, 46, 35), "Ctrl F", 11, t.Muted, Face.Mono, TextAlign.Right);
    }

    private static void Section(UiCanvas ui, Box row, string label, int count)
    {
        ui.Label(row, label, 11, ui.Theme.Muted, Face.Strong);
        float x = row.X + ui.Measure(label, 11, Face.Strong) + 10;
        ui.Label(new(x, row.Y, 28, row.Height), $"{count:00}", 11.5f, ui.Theme.Accent, Face.Mono);
    }

    private void FeatureRow(UiCanvas ui, Box row, F feature)
    {
        var t = ui.Theme;
        bool enabled = _controls.Enabled(feature), debug = _world.DebugFeature == feature;
        string toggle = "feature/" + (int)feature;
        string inspect = "debug/" + (int)feature;
        var line = row.Inset(0, 2);
        if (debug || ui.Hovered(toggle)) ui.Panel(line, t.Accent.WithAlpha(debug ? (byte)24 : (byte)12));
        ui.Label(line.Left(28), $"{(int)feature:00}", 12, t.Muted, Face.Mono);
        ui.Switch(toggle, line.End(row.Width - 28), enabled, value =>
        {
            _controls.Set(feature, value);
            _parameters.BindOptionalComponents();
        }, Title(feature));
        // Registered after the switch so the diagnostic button wins hit testing.
        var eye = new Box(row.Right - 80, row.Y + 4, 31, row.Height - 8);
        ui.Button(inspect, eye, "", () => _controls.Inspect(debug ? F.None : feature), debug, flat: true, icon: (box, _) =>
        {
            var p = box.Center;
            var color = debug || ui.Hovered(inspect) ? t.Accent : t.Muted.WithAlpha(170);
            ui.Circle(p.X, p.Y, 2, color);
            for (int i = -1; i <= 1; i += 2)
            {
                ui.Line(p.X - 7, p.Y, p.X - 3, p.Y + i * 4, color, 1.25f);
                ui.Line(p.X - 3, p.Y + i * 4, p.X + 3, p.Y + i * 4, color, 1.25f);
                ui.Line(p.X + 3, p.Y + i * 4, p.X + 7, p.Y, color, 1.25f);
            }
        });
    }

    private float DebugBanner(UiCanvas ui, float top)
    {
        var f = _world.DebugFeature;
        string title = f == F.None ? _world.View.ToString() : Title(f);
        ui.Button("beauty", new(19, top, 330, 31), $"Exit debug    /    {title}     ×", () => _controls.Inspect(F.None), true);
        top += 36;
        if (f == F.None || _size.Y < 530) return top;
        string line = "";
        foreach (string word in Legend(f).Split(' '))
        {
            if (ui.Measure(line + " " + word, 12) > 325)
            {
                ui.Label(new(21, top, 328, 17), line, 12, ui.Theme.Muted);
                top += 17;
                line = "";
            }
            line = line.Length == 0 ? word : line + " " + word;
        }
        ui.Label(new(21, top, 328, 17), line, 12, ui.Theme.Muted);
        return top + 23;
    }

    private void Footer(UiCanvas ui, float h)
    {
        var t = ui.Theme;
        ui.Line(20, h - 65, Width - 20, h - 65, t.Edge);
        string status = _status is { } s
            ? $"{(s.Deferred ? "Deferred" : "Forward")}  ·  {s.Active}  ·  {s.Shadows}  ·  {s.Occlusion}"
            : "Preparing frame";
        string? message = _parameters.Error ?? Warning();
        ui.Circle(24, h - 45, 3, message == null ? t.Accent : new UiColor(251, 191, 101));
        ui.Label(new(35, h - 58, 312, 26), message ?? status, 12, message == null ? t.Text : new UiColor(251, 202, 132), Face.Strong);
        ui.Label(new(20, h - 35, 240, 24), Pinned ? "B  Dock     H  Hide     WASD  Fly" : "B  Pin in 3D     H  Hide     WASD  Fly", 11.5f, t.Muted);
        ui.Button("reset", new(271, h - 34, 78, 24), "Reset all", () => { _parameters.Reset(); Clear(); }, flat: true);
    }

    private string? Warning()
    {
        if (_status is not { } s) return null;
        bool On(F feature) => _controls.Enabled(feature);
        return _group switch
        {
            0 when On(F.OcclusionCulling) && !s.GpuDriven => "Occlusion culling needs GPU driven draws.",
            0 when On(F.MeshShader) && !s.MeshShader => "Mesh shader inactive. Using vertex shading.",
            0 when On(F.VRS) && !s.VariableRate => "VRS inactive. Using the normal shading rate.",
            3 when On(F.GI) && !s.HardwareRays => "Ray GI needs deferred lighting and hardware rays.",
            4 when On(F.RayTracedShadow) && s.Shadows != ShadowFilter.RayTraced => $"Ray shadows unavailable. Active · {s.Shadows}",
            5 when On(F.RTAO) && s.Occlusion != AmbientOcclusion.RayTraced => $"Ray AO unavailable. Active · {s.Occlusion}",
            6 when !On(F.RayMarching) => "Clouds and volumetric fog need ray marching.",
            6 when !On(F.AtmosphericScattering) => "Rayleigh and Mie need atmospheric scattering.",
            8 when !On(F.GPUParticle) => "Simulation and spray need GPU particles.",
            8 when !On(F.CPUParticle) => "Ribbon and trail need CPU particles.",
            10 when s.Requested != s.Active => $"{s.Requested} requested. Active · {s.Active}",
            10 when On(F.FrameGeneration) && !s.FrameGeneration => "Frame generation currently inactive.",
            _ => null,
        };
    }

    public void Dispose() => Canvas.Dispose();
}
