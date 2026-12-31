using System.Numerics;
using Toy3D.Core.Geometry;
using Toy3D.Rendering;
using Toy3D.Scenes;

namespace WestLake;

internal sealed class LakeRenderer : IDisposable
{
    internal static readonly (string Option, string Label, RenderFeature Feature)[] Features =
    [
        ("lights", "宫灯与景观照明", RenderFeature.None),
        ("rt", "硬件光追", RenderFeature.RayTracing),
        ("pbr", "PBR 材质", RenderFeature.PBR),
        ("taa", "TAA 时域抗锯齿", RenderFeature.TAA),
        ("ssr", "SSR 屏幕空间反射", RenderFeature.SSR),
        ("gpu", "GPU Driven 间接绘制", RenderFeature.GPUDriven),
        ("hiz", "Hi-Z 遮挡剔除", RenderFeature.HiZ),
        ("pvs", "PVS 潜在可见集", RenderFeature.PVS),
    ];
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
    private readonly Coast _coast;
    private readonly LakeMesh[] _chunks = new LakeMesh[LakeMesh.Count];
    private readonly LakeVisibility _visibility;
    private readonly List<LocalLight> _lights = [];
    private readonly HashSet<int> _dirty = [];
    private ProceduralSurface[] _surfaces = [];
    private bool[]? _lastSet;
    private bool _snow, _evening, _lamps = true, _reset = true;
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
        _sky.CloudCover = .32f;
        _sky.HeightFog = .48f;
        _sky.VolumeDensity = .38f;
        _sky.FogSteps = 10;
        _sky.CloudSteps = 16;
        _sky.Intensity = .54f;
        var lighting = _scene.Add<CoastLighting>(root);
        lighting.Shadows = ShadowFilter.RayTraced;
        lighting.Occlusion = AmbientOcclusion.RayTraced;
        lighting.RayGI = true;
        lighting.DiffuseBounces = 1;
        lighting.OcclusionSamples = 2;
        lighting.SunRadius = .015f;
        var lake = _scene.Add<Ocean>(root);
        lake.Swell = .07f;
        lake.Foam = .09f;
        lake.WaveSteepness = .3f;
        lake.Absorption = new(.38f, .16f, .18f);
        _film = _scene.Add<CoastFilm>(root);
        _film.Reconstruction = Reconstruction.TAA;
        _film.AutoExposure = false;
        _film.MotionBlur = _film.FilmGrain = _film.ChromaticAberration = 0;
        _film.LensFlare = .09f;
        _film.Vignette = .18f;
        _film.Saturation = 1.17f;
        _film.Sharpen = .17f;
        _film.BloomThreshold = 1.2f;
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
        Triangles = _chunks.Sum(c => c.Triangles);
        _surfaces = new ProceduralSurface[_chunks.Sum(c => c.Parts.Length)];
        _lastSet = null;
        _reset = true;
    }

    private void LightScene()
    {
        _sky.Hour = _evening ? 17.79f : 15.85f;
        _sky.Azimuth = _evening ? -40 : -5;
        _sky.Weather = _snow ? Weather.Snow : Weather.Clear;
        _film.ExposureEV = _evening ? -.14f : -.24f;
        int count = 0;
        if (_lamps)
        {
            // Mount point lights just outside the solid lanterns so their housings can cast shadows.
            foreach (var chunk in _chunks)
            foreach (var p in chunk.Lamps)
            {
                var offset = Lake.Solid(_game.World.Get(p.X, p.Y - 1, p.Z))
                    ? new Vector3(.5f, .5f, 1.35f) : new Vector3(.5f, -.35f, .5f);
                Add(p.Position + offset, null, 14, _evening ? 100 : 18);
            }
            Add(new(429, 28, 294), new(414, 19, 281), 38, _evening ? 1240 : 370);
            Add(new(433, 29, 202), new(441, 21, 214), 32, _evening ? 1800 : 600);
            Add(new(80, 91, 27), new(65, 101, 12), 58, _evening ? 4300 : 1400);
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

    public bool Enabled(RenderFeature feature) => feature == RenderFeature.None ? _lamps : _coast.IsEnabled(feature);

    public void Toggle(RenderFeature feature)
    {
        if (feature == RenderFeature.None) _lamps = !_lamps;
        else _coast.SetFeature(feature, !_coast.IsEnabled(feature));
        _coast.OcclusionCulling = _coast.IsEnabled(RenderFeature.HiZ);
        _reset = true;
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
        if (_reset || _snow != _game.Snow || _evening != _game.Evening)
        {
            _snow = _game.Snow;
            _evening = _game.Evening;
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
                _surfaces[offset++] = _snow ? part.Snow : part.Dry;
        }
        var hidden = Enabled(RenderFeature.PVS) ? _visibility.Hidden(_game.Eye, _surfaces) : Array.Empty<bool>();
        if (_lastSet != hidden)
        {
            Hidden = 0;
            for (int i = 0; i < _surfaces.Length; ++i)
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
