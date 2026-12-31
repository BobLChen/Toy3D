using System.Numerics;
using Toy3D.Core;
using Toy3D.Core.Reflection;

namespace Toy3D.Scenes;

public enum CoastView { Beauty, Albedo, Normal, Roughness, Depth, Motion, HiZ, Cascades, Occlusion, Indirect, Reflections, VirtualPages }
public enum ShadowFilter { PCF, PCSS, Variance, RayTraced, Hard }
public enum AmbientOcclusion { Off, SSAO, HBAO, GTAO, RayTraced }
public enum Weather { Clear, Rain, Snow }
public enum Reconstruction { Native, TAA, TAAU, DLSS, Spatial }

[EngineType("Coast", 2)]
public sealed partial class Coast : ScriptComponent
{
    [EngineProperty] public bool Terrain { get; set; }
    [EngineProperty] public bool Beacon { get; set; }
    [EngineProperty(Minimum = 1, Maximum = 1024)] public int MeshCellSize { get; set; } = 32;
    [EngineProperty(Minimum = 1, Maximum = 32000)] public float MeshDistance { get; set; } = 256;
    [EngineProperty(Minimum = 0, Maximum = 4096)] public int MeshPrefetchMB { get; set; } = 64;
    [EngineProperty] public int Seed { get; set; } = 87;
    [EngineProperty] public CoastView View { get; set; }
    [EngineProperty(Minimum = 0, Maximum = 16)] public int DepthMip { get; set; } = 4;
    [EngineProperty] public bool MeshShading { get; set; } = true;
    [EngineProperty] public bool VariableRate { get; set; } = true;
    [EngineProperty] public bool OcclusionCulling { get; set; } = true;
    [EngineProperty] public bool UsePvs { get; set; } = true;
    [EngineProperty] public bool Foliage { get; set; } = true;
    [EngineProperty] public bool Grass { get; set; } = true;
    [EngineProperty(Minimum = 0, Maximum = 1, Step = 0.05)] public float TreeDensity { get; set; } = 1;
    [EngineProperty(Minimum = 0, Maximum = 1, Step = 0.05)] public float GrassDensity { get; set; } = 1;
    [EngineProperty] public bool Animate { get; set; } = true;
    [EngineProperty(Minimum = 0, Maximum = 86400, Step = 0.1)] public float StartSeconds { get; set; } = 4;
    public double Elapsed { get; private set; }
    public float Seconds => StartSeconds + (float)(Elapsed % 86400);

    public override void Start() => Elapsed = 0;
    public override void Update(in FrameTime time)
    {
        if (Animate) Elapsed += time.DeltaSeconds;
    }
}

[EngineType("SunAndSky")]
public sealed class SunAndSky : Component
{
    [EngineProperty(Minimum = 0, Maximum = 24, Step = 0.05)] public float Hour { get; set; } = 17.2f;
    [EngineProperty(Minimum = 0, Maximum = 3600, Step = 0.1)] public float DayLengthSeconds { get; set; }
    [EngineProperty(Minimum = -180, Maximum = 180)] public float Azimuth { get; set; } = 23;
    [EngineProperty(Minimum = 0, Maximum = 1, Step = 0.01)] public float CloudCover { get; set; } = 0.46f;
    [EngineProperty] public bool MultipleScattering { get; set; } = true;
    [EngineProperty(Minimum = 0, Maximum = 5, Step = 0.01)] public float Haze { get; set; } = 0.6f;
    [EngineProperty(Minimum = 0, Maximum = 5, Step = 0.01)] public float HeightFog { get; set; } = 0.65f;
    [EngineProperty(Minimum = 0, Maximum = 5, Step = 0.01)] public float VolumeDensity { get; set; } = 0.7f;
    [EngineProperty(Minimum = 0, Maximum = 1, Step = 0.01)] public float CloudShadowStrength { get; set; }
    [EngineProperty(Minimum = 0, Maximum = 4, Step = 0.05)] public float LocalLightScattering { get; set; }
    [EngineProperty(Minimum = 4, Maximum = 96)] public int CloudSteps { get; set; } = 24;
    [EngineProperty(Minimum = 4, Maximum = 96)] public int FogSteps { get; set; } = 16;
    [EngineProperty] public Weather Weather { get => field; set { field = value; _duration = 0; } }
    [EngineProperty(Minimum = 0, Maximum = 1, Step = 0.01)] public float Intensity { get; set; } = 0.8f;

    private double _start, _duration;
    private Vector2 _from;

    /// <summary>Start a rain/snow crossfade on the simulation clock. Retargeting preserves current precipitation.</summary>
    public void ChangeWeather(Weather target, float intensity, double seconds, double now)
    {
        if (!Enum.IsDefined(target)) throw new ArgumentOutOfRangeException(nameof(target));
        if (!float.IsFinite(intensity) || intensity is < 0 or > 1) throw new ArgumentOutOfRangeException(nameof(intensity));
        if (!double.IsFinite(seconds) || seconds < 0) throw new ArgumentOutOfRangeException(nameof(seconds));
        _from = PrecipitationAt(now);
        Weather = target;
        Intensity = intensity;
        _start = now;
        _duration = seconds;
    }

    /// <summary>Rain and snow fractions at Coast.Elapsed, independent of frame rate and viewport rebuilds.</summary>
    public Vector2 PrecipitationAt(double elapsed)
    {
        if (!double.IsFinite(elapsed) || elapsed < 0) throw new ArgumentOutOfRangeException(nameof(elapsed));
        float amount = float.IsFinite(Intensity) ? Math.Clamp(Intensity, 0, 1) : 0;
        var target = Weather switch
        {
            Weather.Rain => new Vector2(amount, 0),
            Weather.Snow => new Vector2(0, amount),
            _ => Vector2.Zero,
        };
        if (_duration <= 0) return target;
        float t = (float)Math.Clamp((elapsed - _start) / _duration, 0, 1);
        return Vector2.Lerp(_from, target, t * t * (3 - 2 * t));
    }

    public Vector4 SunAt(double elapsed, bool cycle)
    {
        if (!double.IsFinite(elapsed) || elapsed < 0) throw new ArgumentOutOfRangeException(nameof(elapsed));
        double hour = Hour;
        if (cycle && DayLengthSeconds > 0) hour += elapsed % DayLengthSeconds / DayLengthSeconds * 24;
        hour = (hour % 24 + 24) % 24;
        double altitude = 1.12 * Math.Sin((hour - 6) * Math.PI / 12);
        double azimuth = Azimuth * Math.PI / 180 + (hour - 17.2) * Math.PI / 12;
        return new((float)(Math.Sin(azimuth) * Math.Cos(altitude)), (float)Math.Sin(altitude),
            (float)(-Math.Cos(azimuth) * Math.Cos(altitude)), (float)hour);
    }
}

[EngineType("CoastLighting")]
public sealed class CoastLighting : Component
{
    [EngineProperty] public ShadowFilter Shadows { get; set; } = ShadowFilter.PCSS;
    [EngineProperty] public AmbientOcclusion Occlusion { get; set; } = AmbientOcclusion.GTAO;
    [EngineProperty(Minimum = 0.05, Maximum = 6, Step = 0.05)] public float OcclusionRadius { get; set; } = 1.7f;
    [EngineProperty(Minimum = 0.25, Maximum = 9, Step = 0.1)] public float FilterRadius { get; set; } = 1.4f;
    [EngineProperty(Minimum = 0.001, Maximum = 0.1, Step = 0.001)] public float SunRadius { get; set; } = 0.032f;
    [EngineProperty(Minimum = 1, Maximum = 4)] public int DiffuseBounces { get; set; } = 2;
    [EngineProperty] public bool DenoiseIndirect { get; set; } = true;
    [EngineProperty(Minimum = 1, Maximum = 32)] public int OcclusionSamples { get; set; } = 4;
    [EngineProperty(Minimum = 0.01, Maximum = 1, Step = 0.01)] public float ReflectionThickness { get; set; } = 0.21f;
    [EngineProperty] public bool RayGI { get; set; }
    [EngineProperty] public bool ScreenGI { get; set; } = true;
    [EngineProperty] public bool Reflections { get; set; } = true;
    [EngineProperty] public bool EnvironmentLight { get; set; } = true;
}

[EngineType("Ocean")]
public sealed class Ocean : Component
{
    [EngineProperty(Minimum = -10, Maximum = 10, Step = 0.1)] public float Level { get; set; }
    [EngineProperty(Minimum = 0, Maximum = 3, Step = 0.05)] public float Swell { get; set; } = 0.75f;
    [EngineProperty(Minimum = 0, Maximum = 3, Step = 0.05)] public float Foam { get; set; } = 1;
    [EngineProperty(Minimum = 0.1, Maximum = 20, Step = 0.1)] public float FoamHalfLife { get; set; } = 2.4f;
    [EngineProperty(Minimum = 0, Maximum = 2, Step = 0.01)] public float WaveSteepness { get; set; } = 1;
    [EngineProperty] public Vector3 Absorption { get; set; } = new(0.36f, 0.119f, 0.082f);
    [EngineProperty] public bool FourierWaves { get; set; } = true;
    [EngineProperty] public bool GerstnerWaves { get; set; } = true;
}

[EngineType("CoastFilm")]
public sealed class CoastFilm : Component
{
    [EngineProperty] public Reconstruction Reconstruction { get; set; } = Reconstruction.TAA;
    [EngineProperty(Minimum = 0.5, Maximum = 1, Step = 0.05)] public float Scale { get; set; } = 0.67f;
    [EngineProperty] public bool FrameGeneration { get; set; }
    [EngineProperty] public bool AutoExposure { get; set; } = true;
    [EngineProperty(Minimum = 0.1, Maximum = 12, Step = 0.1)] public float ExposureSpeed { get; set; } = 2;
    [EngineProperty(Minimum = 0, Maximum = 16, Step = 0.05)] public float BloomThreshold { get; set; } = 1.05f;
    [EngineProperty(Minimum = 1, Maximum = 6)] public int OutlineWidth { get; set; } = 1;
    [EngineProperty(Minimum = 0.1, Maximum = 2, Step = 0.01)] public float Contrast { get; set; } = 1;
    [EngineProperty] public string LutPath { get; set; } = "";
    [EngineProperty(Minimum = 0, Maximum = 1, Step = 0.01)] public float LutStrength { get; set; } = 1;
    [EngineProperty(Minimum = -6, Maximum = 6, Step = 0.05)] public float ExposureEV { get; set; }
    [EngineProperty(Minimum = 0, Maximum = 2, Step = 0.01)] public float Bloom { get; set; } = 0.11f;
    [EngineProperty(Minimum = 0, Maximum = 2, Step = 0.01)] public float LensFlare { get; set; } = 0.22f;
    [EngineProperty(Minimum = 0, Maximum = 1, Step = 0.01)] public float MotionBlur { get; set; } = 0.12f;
    [EngineProperty(Minimum = 0, Maximum = 1, Step = 0.01)] public float ChromaticAberration { get; set; } = 0.08f;
    [EngineProperty(Minimum = 0, Maximum = 1, Step = 0.01)] public float Vignette { get; set; } = 0.25f;
    [EngineProperty(Minimum = 0, Maximum = 1, Step = 0.01)] public float FilmGrain { get; set; } = 0.035f;
    [EngineProperty(Minimum = 0, Maximum = 1, Step = 0.01)] public float Sharpen { get; set; } = 0.2f;
    [EngineProperty(Minimum = 0, Maximum = 1, Step = 0.01)] public float Outline { get; set; }
    [EngineProperty] public bool Dither { get; set; } = true;
    [EngineProperty] public bool Grade { get; set; } = true;
    [EngineProperty] public Vector3 Lift { get; set; } = new(0, 0.006f, 0.012f);
    [EngineProperty] public Vector3 Gain { get; set; } = new(1.04f, 1.01f, 1);
    [EngineProperty(Minimum = 0, Maximum = 2, Step = 0.02)] public float Saturation { get; set; } = 1.1f;
}

[EngineType("CoastEffects", 2)]
public sealed class CoastEffects : Component
{
    [EngineProperty] public bool Spray { get; set; } = true;
    [EngineProperty(Minimum = 0, Maximum = 1024)] public int SprayCount { get; set; } = 1024;
    [EngineProperty] public Vector2 SprayCenter { get; set; }
    [EngineProperty(Minimum = 0, Maximum = 250, Step = 0.1)] public float SprayRadius { get; set; } = 1;
    [EngineProperty] public Vector3 Emitter { get; set; }
    [EngineProperty(Minimum = 0, Maximum = 128)] public int EmberCount { get; set; } = 24;
    [EngineProperty(Minimum = 0.003, Maximum = 0.2, Step = 0.001)] public float RibbonWidth { get; set; } = 0.036f;
    [EngineProperty(Minimum = 0.04, Maximum = 1.5, Step = 0.01)] public float TrailLifetime { get; set; } = 0.36f;
    [EngineProperty(Minimum = 0.01, Maximum = 2, Step = 0.01)] public float SoftDistance { get; set; } = 0.34f;
    [EngineProperty(Minimum = 0, Maximum = 4, Step = 0.01)] public float FieldStrength { get; set; } = 1;
    [EngineProperty] public bool Embers { get; set; } = true;
    [EngineProperty] public bool Smoke { get; set; } = true;
    [EngineProperty] public bool Trails { get; set; } = true;
    [EngineProperty(Minimum = 0, Maximum = 1, Step = 0.01)] public float Dissolve { get; set; }
    [EngineProperty(Minimum = 0, Maximum = 1, Step = 0.01)] public float Distortion { get; set; } = 0.25f;
    [EngineProperty] public Vector3 DistortionSource { get; set; }
    [EngineProperty(Minimum = 0.01, Maximum = 50, Step = 0.05)] public float DistortionRadius { get; set; } = 2;
    [EngineProperty(Minimum = -5, Maximum = 5, Step = 0.01)] public float FlowSpeed { get; set; } = 0.34f;
    [EngineProperty(Minimum = 0.05, Maximum = 16, Step = 0.05)] public float NoiseFrequency { get; set; } = 1;
    [EngineProperty] public Vector2 Wind { get; set; } = new(2, 0.6f);
}
