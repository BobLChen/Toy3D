using System.Numerics;
using Toy3D.Core.Geometry;
using Toy3D.Rendering;
using Toy3D.Scenes;

namespace WestLake;

internal sealed partial class LakeRenderer : IDisposable
{
    internal static readonly (string Command, string Title, CoastView View, RenderFeature Debug)[] Views =
    [
        ("beauty", "最终画面", CoastView.Beauty, RenderFeature.None),
        ("deferred", "延迟渲染 · G-Buffer", CoastView.Beauty, RenderFeature.Deferred),
        ("normal", "几何法线", CoastView.Normal, RenderFeature.None),
        ("roughness", "材质粗糙度", CoastView.Roughness, RenderFeature.None),
        ("rt", "光追 · 阴影 / 遮蔽 / GI", CoastView.Beauty, RenderFeature.RayTracing),
        ("ao", "环境光遮蔽", CoastView.Occlusion, RenderFeature.None),
        ("gi", "间接光照", CoastView.Indirect, RenderFeature.None),
        ("ssr", "反射", CoastView.Reflections, RenderFeature.None),
        ("hits", "SSR 命中区域", CoastView.Reflections, RenderFeature.SSR),
        ("hiz", "层次深度", CoastView.HiZ, RenderFeature.None),
        ("gpu", "GPU 绘制与剔除", CoastView.Beauty, RenderFeature.GPUDriven),
        ("motion", "运动矢量", CoastView.Motion, RenderFeature.None),
    ];
    public static readonly Vector3 Origin = new(0, Lake.Sea + 1, 0);
    private readonly SceneWorld _scene = new();
    private readonly Explorer _game;
    private readonly SunAndSky _sky;
    private readonly CoastFilm _film;
    private readonly CoastLighting _lighting;
    private readonly CoastEffects _wind;
    private readonly Ocean _water;
    private readonly Coast _coast;
    private readonly LakeMesh[] _chunks = new LakeMesh[LakeMesh.Count];
    private readonly ProceduralSurface[] _hills = LakeHills.Build();
    private readonly LakeVisibility _visibility;
    private readonly List<LocalLight> _lights = [];
    private readonly HashSet<int> _dirty = [];
    private ProceduralSurface[] _surfaces = [];
    private bool[]? _lastSet;
    private Weather _weather;
    private LakeTime _period;
    private bool _lamps = true, _reset = true;
    public int View { get; private set; }
    public int Hidden { get; private set; }
    public int Triangles { get; private set; }
    public int Parts => _surfaces.Length;

    public LakeRenderer(Explorer game)
    {
        _game = game;
        var root = _scene.Create("西湖");
        _coast = _scene.Add<Coast>(root);
        _coast.Animate = false;
        _coast.VariableRate = false;
        _sky = _scene.Add<SunAndSky>(root);
        _lighting = _scene.Add<CoastLighting>(root);
        _lighting.Shadows = ShadowFilter.RayTraced;
        _lighting.RayGI = true;
        _lighting.DiffuseBounces = 1;
        _lighting.SunRadius = .016f;
        _wind = _scene.Add<CoastEffects>(root);
        _wind.Spray = _wind.Embers = _wind.Smoke = _wind.Trails = false;
        _wind.Distortion = 0;
        _water = _scene.Add<Ocean>(root);
        _water.Foam = .09f;
        _water.WaveSteepness = .34f;
        _water.Absorption = new(.43f, .16f, .205f);
        _film = _scene.Add<CoastFilm>(root);
        _film.Reconstruction = Reconstruction.TAA;
        _film.MotionBlur = .14f;
        _film.FilmGrain = _film.ChromaticAberration = 0;
        _film.Vignette = .17f;
        _film.Sharpen = .12f;
        _film.Lift = new(.003f, .008f, .013f);
        ApplyPreset(2);
        PreferencesChanged = false;
        _visibility = new(game.World);
        Parallel.For(0, LakeMesh.Count, new ParallelOptions { MaxDegreeOfParallelism = 6 },
            i => _chunks[i] = new(game.World, i));
        RefreshGeometry();
        game.Changed += Changed;
    }

    private void Changed(Cell p)
    {
        _visibility.Refresh(_game.World, p.X, p.Z);
        Mark(p.X, p.Z);
        Mark(p.X - 1, p.Z);
        Mark(p.X + 1, p.Z);
        Mark(p.X, p.Z - 1);
        Mark(p.X, p.Z + 1);
        void Mark(int x, int z)
        {
            if (Lake.Contains(x, 0, z)) _dirty.Add(LakeMesh.Chunk(x, z));
        }
    }

    private void RefreshGeometry()
    {
        foreach (var index in _dirty) _chunks[index] = new(_game.World, index);
        _dirty.Clear();
        Triangles = _chunks.Sum(c => c.Triangles) + LakeHills.Triangles;
        _surfaces = new ProceduralSurface[_chunks.Sum(c => c.Parts.Length) + _hills.Length];
        _hills.CopyTo(_surfaces, _surfaces.Length - _hills.Length);
        _lastSet = null;
        _reset = true;
    }

    private void LightScene()
    {
        bool evening = _period is LakeTime.Sunset or LakeTime.Night;
        bool night = _period == LakeTime.Night;
        bool rain = _weather == Weather.Rain;
        bool snow = _weather == Weather.Snow;
        (_sky.Hour, _sky.Azimuth, _sky.Haze, _sky.VolumeDensity, _sky.HeightFog, _film.ExposureEV) = _period switch
        {
            LakeTime.Sunset => (17.71f, -42f, .68f, .72f, .50f, -.38f),
            LakeTime.Night => (19.02f, 126f, .36f, .98f, .37f, 1.15f),
            LakeTime.Morning => (6.86f, 92f, .45f, 1.15f, 1.01f, -.14f),
            _ => (15.85f, -5f, .41f, .62f, .43f, -.38f)
        };
        _sky.Weather = _weather;
        _sky.Intensity = rain ? .78f : .54f;
        _sky.CloudCover = rain ? .65f : snow ? .51f : night ? .20f : .35f;
        _sky.CloudShadowStrength = rain ? .60f : .33f;
        _sky.LocalLightScattering = night ? 1.3f : evening || rain ? .90f : .35f;
        if (rain) { _sky.Haze = .88f; _sky.VolumeDensity = 1.14f; _sky.HeightFog = .88f; }
        _film.Bloom = night ? .21f : evening || rain ? .155f : .092f;
        _film.BloomThreshold = night ? .84f : evening ? 1.14f : 1.54f;
        _film.LensFlare = evening && !night && !rain ? .065f : .022f;
        _film.Gain = evening ? new(1.04f, .995f, 1.04f) : new(.99f, 1.02f, 1.015f);
        _film.Saturation = rain ? .99f : 1.12f;
        _film.Contrast = night ? 1f : 1.03f;
        _wind.Wind = rain ? new(2.8f, 1.4f) : new(1.05f, .41f);
        _water.Swell = rain ? .18f : evening ? .075f : .115f;
        int count = 0;
        if (_lamps)
        {
            // Mount point lights just outside the solid lanterns so their housings can cast shadows.
            foreach (var chunk in _chunks)
            foreach (var p in chunk.Lamps)
            {
                var offset = Lake.Solid(_game.World.Get(p.X, p.Y - 1, p.Z))
                    ? new Vector3(.5f, .5f, 1.35f) : new Vector3(.5f, -.35f, .5f);
                Add(p.Position + offset, null, 14, night ? 45 : evening || rain ? 88 : 18);
            }
            Add(new(429, 28, 294), new(414, 19, 281), 38, night ? 590 : evening ? 1240 : 370);
            Add(new(433, 29, 202), new(441, 21, 214), 32, night ? 780 : evening ? 1800 : 600);
            Add(new(80, 91, 27), new(65, 101, 12), 58, night ? 1900 : evening ? 4300 : 1400);
        }
        for (int i = count; i < _lights.Count; ++i) _lights[i].Enabled = false;

        void Add(Vector3 position, Vector3? target, float range, float intensity)
        {
            if (count == _lights.Count) _lights.Add(_scene.Add<LocalLight>(_scene.Create("景观灯")));
            var light = _lights[count++];
            light.Enabled = true;
            light.Type = target.HasValue ? LocalLightType.Spot : LocalLightType.Point;
            light.Node.Transform.Local = Transform3.FromMatrix(Matrix4x4.CreateWorld(position - Origin,
                target.HasValue ? target.Value - position : -Vector3.UnitZ, Vector3.UnitY));
            light.Range = range;
            light.Intensity = intensity;
            light.Shadows = LocalShadow.RayTraced;
            light.ShadowRadius = .15f;
            light.ShadowStrength = .88f;
            light.Color = target.HasValue ? new(1, .60f, .31f) : new(1, .42f, .12f);
            light.OuterDegrees = 80;
        }
    }

    public void SetView(int index)
    {
        View = index % Views.Length;
        _coast.View = Views[View].View;
        _coast.DebugFeature = Views[View].Debug;
        _reset = true;
    }

    public void Build(SceneFrame frame, float aspect, bool zoom, float time)
    {
        if (_dirty.Count != 0) RefreshGeometry();
        var weather = Enabled(RenderFeature.Weather) ? _game.Conditions : Weather.Clear;
        if (_reset || _weather != weather || _period != _game.Period)
        {
            _weather = weather;
            _period = _game.Period;
            LightScene();
            _lastSet = null;
            frame.InvalidateHistory();
            _reset = false;
        }
        if (_lastSet == null)
        {
            int offset = 0;
            foreach (var chunk in _chunks)
            foreach (ref readonly var part in chunk.Parts.AsSpan())
                _surfaces[offset++] = _weather switch
                {
                    Weather.Snow => part.Snow,
                    Weather.Rain => part.Wet,
                    _ => part.Dry,
                };
        }
        var hidden = Enabled(RenderFeature.PVS) ? _visibility.Hidden(_game.Eye,
            _surfaces.AsSpan(0, _surfaces.Length - _hills.Length)) : Array.Empty<bool>();
        if (_lastSet != hidden)
        {
            Hidden = 0;
            for (int i = 0; i < _surfaces.Length - _hills.Length; ++i)
            {
                bool skip = hidden.Length > 0 && hidden[i];
                if (skip) ++Hidden;
                _surfaces[i] = _surfaces[i] with { HiddenByPvs = skip };
            }
            _lastSet = hidden;
        }
        _coast.StartSeconds = time + 4;
        frame.BuildProcedural(_scene, _game.Camera(aspect, zoom, Origin), _surfaces);
    }

    public void Dispose()
    {
        _game.Changed -= Changed;
        _scene.Dispose();
    }
}
