using System.Globalization;
using System.Numerics;
using Toy3D.Core.Reflection;
using Toy3D.Scenes;
using Toy3D.UI;
using F = Toy3D.Scenes.RenderFeature;

/// <summary>Bind the scene's existing validated inspector metadata. Each vector channel has its own input.</summary>
internal sealed class RenderingParameters
{
    internal sealed record Parameter(Component Owner, EnginePropertyInfo Property, int Group, int Axis, string Label)
    {
        public string Id => Property.MemberName + (Axis < 0 ? "" : "." + Axis);
        public object Value => Property.GetValue(Owner)!;
        public double Number => Value switch
        {
            Vector3 v => v[Axis],
            Vector2 v => v[Axis],
            var number => Convert.ToDouble(number, CultureInfo.InvariantCulture),
        };

        public (double Min, double Max, double Step) Range => Property.MemberName switch
        {
            "Seed" => (0, 9999, 1),
            "Lift" => (-1, 1, 0.001),
            "Gain" => (0, 4, 0.01),
            "Absorption" => (0, 4, 0.001),
            "Wind" => (-20, 20, 0.1),
            "SprayCenter" or "Emitter" or "DistortionSource" => (-100, 100, 0.01),
            "FocusDistance" => (0.001, 500, 0.1),
            "Near" => (0.001, Math.Min(10, ((Camera)Owner).Far * 0.9), 0.001),
            "Far" => (Math.Max(0.01, ((Camera)Owner).Near * 1.1), 32000, 1),
            _ => (Property.Minimum, Property.Maximum, Property.Step),
        };
    }

    private readonly SceneWorld _scene;
    private readonly RenderControls _controls;
    private readonly List<(Component Owner, EnginePropertyInfo Property, object Value)> _initial = [];
    private readonly RenderFeature[] _disabled;
    private readonly RenderFeature _debug;
    public List<Parameter> All { get; } = [];
    public string? Error { get; private set; }

    public RenderingParameters(SceneWorld scene, RenderControls controls)
    {
        _scene = scene;
        _controls = controls;
        _disabled = controls.World.DisabledFeatures;
        _debug = controls.World.DebugFeature;
        Bind(controls.World);
        Bind(scene.Settings.MainCamera);
        BindOptionalComponents();
    }

    public void BindOptionalComponents()
    {
        Bind(Find<SunAndSky>());
        Bind(Find<CoastLighting>());
        Bind(Find<Ocean>());
        Bind(Find<CoastEffects>());
        Bind(Find<CoastFilm>());

        T? Find<T>() where T : Component => _scene.Nodes.Where(n => n.ActiveInHierarchy)
            .Select(n => n.Get<T>()).FirstOrDefault(c => c is { Enabled: true });
    }

    private void Bind(Component? component)
    {
        if (component == null || _initial.Any(item => item.Owner == component)) return;
        foreach (var property in _scene.Schema.Types.Get(component.GetType()).InspectorProperties)
        {
            string name = property.MemberName;
            if (property.ReadOnly || name is "Enabled" or "AspectRatio") continue;
            _initial.Add((component, property, property.GetValue(component)!));
            // Booleans already bound directly by the numbered switches need no second control.
            if (name is "MeshShading" or "VariableRate" or "OcclusionCulling" or "UsePvs" or "Foliage" or "Grass"
                or "RayGI" or "ScreenGI" or "Reflections" or "EnvironmentLight" or "FourierWaves" or "GerstnerWaves"
                or "Embers" or "Trails" or "Smoke" or "FrameGeneration" or "AutoExposure" or "Dither" or "Grade") continue;
            int group = component switch
            {
                Coast => name switch
                {
                    "View" or "DepthMip" => 0, "TreeDensity" or "GrassDensity" => 2,
                    "Animate" or "StartSeconds" => 6, _ => 1,
                },
                Camera => name is "FocusDistance" or "ApertureRadius" ? 12 : 0,
                CoastLighting => name switch
                {
                    "Shadows" or "FilterRadius" or "SunRadius" => 4,
                    "Occlusion" or "OcclusionSamples" or "OcclusionRadius" => 5, _ => 3,
                },
                SunAndSky => 6, Ocean => 7,
                CoastEffects => name is "Wind" or "FieldStrength" or "Dissolve" or "Distortion" or
                    "DistortionSource" or "DistortionRadius" or "FlowSpeed" or "NoiseFrequency" ? 9 : 8,
                CoastFilm => name switch
                {
                    "Scale" or "Reconstruction" => 10,
                    "Bloom" or "BloomThreshold" or "MotionBlur" or "LensFlare" or "ChromaticAberration"
                        or "Vignette" or "FilmGrain" or "Sharpen" or "Outline" or "OutlineWidth" => 12,
                    _ => 11,
                },
                _ => throw new InvalidOperationException("Unexpected render component."),
            };
            string label = name switch
            {
                "Hour" => "Time of day", "DayLengthSeconds" => "Day length (s)", "Intensity" => "Precipitation",
                "FieldOfViewDegrees" => "Field of view", "Scale" => "Render scale", "ApertureRadius" => "Aperture",
                "LutPath" => "LUT asset", "LutStrength" => "LUT strength", "ChromaticAberration" => "Chromatic shift",
                "DistortionSource" => "Distortion origin", "MultipleScattering" => "Multi-scattering",
                "ReflectionThickness" => "SSR thickness", "MeshPrefetchMB" => "Prefetch (MB)",
                _ => RenderControls.Words(property.Label),
            };
            int axes = property.ValueType == typeof(Vector3) ? 3 : property.ValueType == typeof(Vector2) ? 2 : 0;
            if (axes == 0) All.Add(new(component, property, group, -1, label));
            string channels = name is "Lift" or "Gain" or "Absorption" ? "RGB" : "XYZ";
            for (int i = 0; i < axes; i++) All.Add(new(component, property, group, i, label + " " + channels[i]));
        }
    }

    public void Reset()
    {
        foreach (var item in _initial) item.Property.SetValue(item.Owner, item.Value);
        _controls.World.DisabledFeatures = _disabled;
        _controls.World.DebugFeature = _debug;
        Error = null;
    }

    // Parameter changes and shortcuts must also clear an earlier override in the renderer's feature mask.
    public static void EnableSelection(Coast world, object value)
    {
        var feature = value switch
        {
            ShadowFilter.PCF => F.PCF, ShadowFilter.PCSS => F.PCSS, ShadowFilter.Variance => F.VSM,
            ShadowFilter.RayTraced => F.RayTracedShadow, AmbientOcclusion.SSAO => F.SSAO,
            AmbientOcclusion.HBAO => F.HBAO, AmbientOcclusion.GTAO => F.GTAO, AmbientOcclusion.RayTraced => F.RTAO,
            Reconstruction.TAA => F.TAA, Reconstruction.TAAU => F.TAAU, Reconstruction.DLSS => F.DLSS,
            Weather.Rain or Weather.Snow => F.Weather, _ => F.None,
        };
        if (feature != F.None) world.SetFeature(feature, true);
    }

    private void Set(Parameter item, object value)
    {
        item.Property.SetValue(item.Owner, value);
        Error = null;
        var world = _controls.World;
        if (value is CoastView) world.DebugFeature = F.None;
        EnableSelection(world, value);
        if (value is not float number || number <= 0) return;
        var feature = item.Property.MemberName switch
        {
            "DayLengthSeconds" => F.DayNight, "Intensity" => F.Weather, "ApertureRadius" => F.DepthOfField,
            "LutStrength" => F.LUT, "Bloom" => F.Bloom, "LensFlare" => F.LensFlare, "MotionBlur" => F.MotionBlur,
            "ChromaticAberration" => F.ChromaticAberration, "Vignette" => F.Vignette, "FilmGrain" => F.FilmGrain,
            "Sharpen" => F.Sharpen, "Outline" => F.Outline, "Foam" => F.Foam, "Distortion" => F.Distortion,
            "Dissolve" => F.Dissolve, _ => F.None,
        };
        if (feature != F.None) world.SetFeature(feature, true);
    }

    public void Draw(UiCanvas ui, Parameter item, Box row)
    {
        string id = "parameter/" + item.Id;
        if (item.Value is bool flag)
        {
            ui.CheckBox(id, row, item.Label, flag, v => Set(item, v));
            return;
        }
        ui.Label(row.Left(127), item.Label, 12.5f);
        var control = row.End(row.Width - 130).Inset(0, 4);
        if (item.Value is Enum choice)
        {
            var values = Enum.GetValues(choice.GetType()).Cast<object>().ToArray();
            ui.DropDown(id, control, values.Select(x => RenderControls.Words(x.ToString()!)).ToArray(),
                Array.IndexOf(values, choice), index => Set(item, values[index]));
            return;
        }
        if (item.Value is string path)
        {
            ui.TextBox(id, control, path, text =>
            {
                if (text.Length == 0 || (text.EndsWith(".cube", StringComparison.OrdinalIgnoreCase) &&
                    !Path.IsPathRooted(text) && !text.Contains("..", StringComparison.Ordinal))) Set(item, text);
                else Error = "Use a project .cube asset or leave blank.";
            }, "Built-in grading", limit: 256);
            return;
        }
        var (min, max, step) = item.Range;
        double value = item.Number;
        void Apply(double number)
        {
            number = Math.Clamp(number, min, max);
            switch (item.Value)
            {
                case Vector2 v: v[item.Axis] = (float)number; Set(item, v); break;
                case Vector3 v: v[item.Axis] = (float)number; Set(item, v); break;
                case int: Set(item, (int)Math.Round(number)); break;
                default: Set(item, (float)number); break;
            }
        }
        ui.Slider(id, control.Left(control.Width - 71), value, min, max, step, Apply);
        ui.TextBox(id + "/value", control.End(64), value.ToString("0.###", CultureInfo.InvariantCulture), text =>
        {
            if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double n) && double.IsFinite(n))
                Apply(n);
            else Error = "Enter a finite number.";
        }, limit: 20, face: Face.Mono, padding: 6);
    }
}
