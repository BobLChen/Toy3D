using Toy3D.Core.Reflection;

namespace Toy3D.Scenes;

/// <summary>Stable IDs shared by scene serialization, the inspector and the GPU feature mask.</summary>
public enum RenderFeature
{
    None = 0,
    Deferred = 1,
    GPUDriven = 2,
    RayTracing = 3,
    HiZ = 4,
    RenderGraph = 5,
    PBR = 6,
    IBL = 7,
    GI = 8,
    SSGI = 9,
    CSM = 10,
    PCF = 11,
    PCSS = 12,
    VSM = 13,
    RayTracedShadow = 14,
    SSAO = 15,
    HBAO = 16,
    GTAO = 17,
    RTAO = 18,
    SSR = 19,
    TAA = 20,
    TAAU = 21,
    DLSS = 22,
    FrameGeneration = 23,
    VRS = 24,
    HDR = 25,
    ToneMapping = 26,
    Bloom = 27,
    DepthOfField = 28,
    MotionBlur = 29,
    ColorGrading = 30,
    LUT = 31,
    AutoExposure = 32,
    LensFlare = 33,
    ChromaticAberration = 34,
    Vignette = 35,
    FilmGrain = 36,
    Sharpen = 37,
    Dithering = 38,
    Outline = 39,
    MeshShader = 40,
    Impostor = 41,
    Billboard = 42,
    OcclusionCulling = 43,
    FrustumCulling = 44,
    PVS = 45,
    WorldStreaming = 46,
    WorldPartition = 47,
    FloatingOrigin = 48,
    Heightmap = 49,
    TerrainLOD = 50,
    GeometryClipmap = 51,
    VirtualTexture = 52,
    RuntimeVirtualTexture = 53,
    ProceduralGeneration = 54,
    PCG = 55,
    Foliage = 56,
    Grass = 57,
    AtmosphericScattering = 58,
    Rayleigh = 59,
    Mie = 60,
    VolumetricCloud = 61,
    VolumetricFog = 62,
    HeightFog = 63,
    RayMarching = 64,
    FFTOcean = 65,
    GerstnerWave = 66,
    Foam = 67,
    Underwater = 68,
    DayNight = 69,
    Weather = 70,
    CPUParticle = 71,
    GPUParticle = 72,
    ComputeParticles = 73,
    Ribbon = 74,
    Trail = 75,
    SoftParticle = 76,
    Flipbook = 77,
    Distortion = 78,
    Dissolve = 79,
    FlowMap = 80,
    Noise = 81,
    FluidSimulation = 82,
    VectorField = 83,
    OIT = 84,
}

public sealed partial class Coast
{
    private RenderFeature[] _disabled = [];
    private UInt128 _mask;

    [EngineProperty(Hidden = true)]
    public RenderFeature[] DisabledFeatures
    {
        get => [.. _disabled];
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            if (value.Length > 128) throw new ArgumentOutOfRangeException(nameof(value));
            UInt128 mask = 0;
            foreach (var item in value) mask |= Bit(item);
            _disabled = value.Distinct().Order().ToArray();
            _mask = mask;
        }
    }

    [EngineProperty(Hidden = true)] public RenderFeature DebugFeature { get; set; }
    public UInt128 DisabledMask => _mask;

    public void SetFeature(RenderFeature feature, bool enabled)
    {
        if (IsEnabled(feature) == enabled) return;
        DisabledFeatures = enabled ? _disabled.Where(f => f != feature).ToArray() : [.. _disabled, feature];
    }

    public bool IsEnabled(RenderFeature feature) => (_mask & Bit(feature)) == 0;

    private static UInt128 Bit(RenderFeature feature)
    {
        if (feature == RenderFeature.None || !Enum.IsDefined(feature))
            throw new ArgumentOutOfRangeException(nameof(feature));
        return UInt128.One << ((int)feature - 1);
    }
}
