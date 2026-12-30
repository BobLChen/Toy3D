using static Toy3D.Scenes.RenderFeature;

namespace Toy3D.Scenes;

/// <summary>Shared rendering options. Rebind when the scene's active components change.</summary>
public sealed class RenderControls
{
    public static IReadOnlyList<(string Name, IReadOnlyList<RenderFeature> Features)> FeatureGroups { get; } =
    [
        ("Frame & visibility", [RenderGraph, Deferred, GPUDriven, HiZ, FrustumCulling, OcclusionCulling, MeshShader, VRS]),
        ("World & terrain", [WorldPartition, WorldStreaming, FloatingOrigin, PVS, Heightmap, TerrainLOD, GeometryClipmap,
            VirtualTexture, RuntimeVirtualTexture, ProceduralGeneration, PCG]),
        ("Vegetation", [Grass, Foliage, Impostor, Billboard]),
        ("Materials & light", [PBR, IBL, RayTracing, GI, SSGI, SSR]),
        ("Shadows", [CSM, PCF, PCSS, VSM, RayTracedShadow]),
        ("Ambient occlusion", [SSAO, HBAO, GTAO, RTAO]),
        ("Atmosphere & weather", [AtmosphericScattering, Rayleigh, Mie, VolumetricCloud, VolumetricFog,
            HeightFog, RayMarching, DayNight, RenderFeature.Weather]),
        ("Ocean", [FFTOcean, GerstnerWave, Foam, Underwater]),
        ("Particles & trails", [CPUParticle, GPUParticle, ComputeParticles, Ribbon, Trail, SoftParticle, Flipbook, OIT]),
        ("Effects & fields", [Distortion, Dissolve, FlowMap, Noise, FluidSimulation, VectorField]),
        ("Reconstruction", [TAA, TAAU, DLSS, FrameGeneration]),
        ("Color & exposure", [HDR, ToneMapping, AutoExposure, ColorGrading, LUT, Dithering]),
        ("Lens & detail", [Bloom, DepthOfField, MotionBlur, LensFlare, ChromaticAberration, Vignette, FilmGrain, Sharpen, Outline]),
    ];

    private readonly SceneWorld scene;
    private readonly Coast world;
    private CoastLighting? lighting;
    private CoastFilm? settings;
    private Ocean? ocean;
    private SunAndSky? sky;
    private CoastEffects? effects;
    private static readonly CoastLighting DefaultLight = new();
    private static readonly CoastFilm DefaultFilm = new();
    private CoastLighting Light => lighting ?? DefaultLight;
    private CoastFilm Film => settings ?? DefaultFilm;

    public Coast World => world;
    public CoastEffects? Effects => effects;

    public RenderControls(SceneWorld scene, Coast world)
    {
        this.scene = scene;
        this.world = world;
        lighting = Find<CoastLighting>();
        settings = Find<CoastFilm>();
        ocean = Find<Ocean>();
        sky = Find<SunAndSky>();
        effects = Find<CoastEffects>();

        T? Find<T>() where T : Component => scene.Nodes.Where(n => n.ActiveInHierarchy)
            .Select(n => n.Get<T>()).FirstOrDefault(c => c is { Enabled: true });
    }

    public bool Enabled(RenderFeature feature) =>
        world.IsEnabled(feature) && (feature switch
        {
            DayNight => sky?.DayLengthSeconds > 0 && world.Animate,
            RenderFeature.Weather => sky is { Weather: not Scenes.Weather.Clear, Intensity: > 0 },
            PVS => world.UsePvs,
            MeshShader => world.MeshShading,
            VRS => world.VariableRate,
            OcclusionCulling => world.OcclusionCulling,
            Foliage => world.Foliage,
            Grass => world.Grass,
            TAA => Film.Reconstruction == Reconstruction.TAA,
            TAAU => Film.Reconstruction == Reconstruction.TAAU,
            DLSS => Film.Reconstruction == Reconstruction.DLSS,
            FrameGeneration => Film.FrameGeneration,
            AutoExposure => Film.AutoExposure,
            Dithering => Film.Dither,
            ColorGrading => Film.Grade,
            LUT => Film.LutStrength > 0,
            Bloom => Film.Bloom > 0,
            DepthOfField => scene.Settings.MainCamera?.ApertureRadius > 0,
            MotionBlur => Film.MotionBlur > 0,
            LensFlare => Film.LensFlare > 0,
            ChromaticAberration => Film.ChromaticAberration > 0,
            Vignette => Film.Vignette > 0,
            FilmGrain => Film.FilmGrain > 0,
            Sharpen => Film.Sharpen > 0,
            Outline => Film.Outline > 0,
            Distortion => effects?.Distortion > 0,
            Dissolve => !world.Beacon || effects?.Dissolve > 0 || scene.Materials.Any(m => m.Dissolve > 0),
            CPUParticle => effects?.Embers == true,
            Trail => effects?.Trails == true,
            FluidSimulation => effects?.Smoke == true,
            FFTOcean => ocean?.FourierWaves == true,
            GerstnerWave => ocean?.GerstnerWaves == true,
            Foam => ocean?.Foam > 0,
            Underwater => ocean != null,
            GI => Light.RayGI,
            IBL => Light.EnvironmentLight,
            SSGI => Light.ScreenGI,
            SSR => Light.Reflections,
            PCF => Light.Shadows == ShadowFilter.PCF,
            PCSS => Light.Shadows == ShadowFilter.PCSS,
            VSM => Light.Shadows == ShadowFilter.Variance,
            RayTracedShadow => Light.Shadows == ShadowFilter.RayTraced,
            SSAO => Light.Occlusion == AmbientOcclusion.SSAO,
            HBAO => Light.Occlusion == AmbientOcclusion.HBAO,
            GTAO => Light.Occlusion == AmbientOcclusion.GTAO,
            RTAO => Light.Occlusion == AmbientOcclusion.RayTraced,
            _ => true,
        });

    public void Set(RenderFeature feature, bool on)
    {
        world.SetFeature(feature, on);
        if (feature is TAA or TAAU or DLSS or FrameGeneration or AutoExposure or Dithering or ColorGrading)
        {
            settings ??= world.Node.Get<CoastFilm>() ?? scene.Add<CoastFilm>(world.Node);
            settings.Enabled = true;
            switch (feature)
            {
                case TAA or TAAU or DLSS:
                    settings.Reconstruction = !on ? Reconstruction.Native : feature switch
                    {
                        TAA => Reconstruction.TAA, TAAU => Reconstruction.TAAU, _ => Reconstruction.DLSS,
                    };
                    break;
                case FrameGeneration: settings.FrameGeneration = on; break;
                case AutoExposure: settings.AutoExposure = on; break;
                case Dithering: settings.Dither = on; break;
                case ColorGrading: settings.Grade = on; break;
            }
        }
        if (on && feature is >= Bloom and <= Outline && feature != DepthOfField)
        {
            settings ??= world.Node.Get<CoastFilm>() ?? scene.Add<CoastFilm>(world.Node);
            settings.Enabled = true;
            // A zero intensity means initially off. Preserve any authored positive value across toggles.
            switch (feature)
            {
                case LUT when settings.LutStrength == 0: settings.LutStrength = 1; break;
                case Bloom when settings.Bloom == 0: settings.Bloom = 0.11f; break;
                case MotionBlur when settings.MotionBlur == 0: settings.MotionBlur = 0.12f; break;
                case LensFlare when settings.LensFlare == 0: settings.LensFlare = 0.22f; break;
                case ChromaticAberration when settings.ChromaticAberration == 0: settings.ChromaticAberration = 0.08f; break;
                case Vignette when settings.Vignette == 0: settings.Vignette = 0.25f; break;
                case FilmGrain when settings.FilmGrain == 0: settings.FilmGrain = 0.035f; break;
                case Sharpen when settings.Sharpen == 0: settings.Sharpen = 0.2f; break;
                case Outline when settings.Outline == 0: settings.Outline = 0.6f; break;
            }
        }
        if (on && feature == DepthOfField && scene.Settings.MainCamera is { ApertureRadius: 0 } camera)
            camera.ApertureRadius = 0.01f;
        if (on && feature is DayNight or RenderFeature.Weather)
        {
            sky ??= world.Node.Get<SunAndSky>() ?? scene.Add<SunAndSky>(world.Node);
            sky.Enabled = true;
            if (feature == DayNight)
            {
                world.Animate = true;
                if (sky.DayLengthSeconds <= 0) sky.DayLengthSeconds = 240;
            }
            else
            {
                if (sky.Weather == Scenes.Weather.Clear) sky.Weather = Scenes.Weather.Rain;
                if (sky.Intensity <= 0) sky.Intensity = 0.8f;
            }
        }
        if (feature is CPUParticle or Trail or FluidSimulation or Distortion ||
            feature == Dissolve && world.Beacon && !scene.Materials.Any(m => m.Dissolve > 0))
        {
            effects ??= world.Node.Get<CoastEffects>();
            if (effects == null)
            {
                // A single switch must not implicitly turn on the other emitters.
                effects = scene.Add<CoastEffects>(world.Node);
                effects.Spray = effects.Embers = effects.Trails = effects.Smoke = false;
                effects.Distortion = 0;
            }
            effects.Enabled = true;
            if (on && feature == Distortion && effects.Distortion == 0) effects.Distortion = 0.25f;
            if (on && feature == Dissolve && effects.Dissolve == 0) effects.Dissolve = 0.4f;
            if (feature == CPUParticle) effects.Embers = on;
            if (feature == Trail) effects.Trails = on;
            if (feature == FluidSimulation) effects.Smoke = on;
        }
        if (feature is >= FFTOcean and <= Underwater)
        {
            ocean ??= world.Node.Get<Ocean>();
            if (ocean == null)
            {
                ocean = scene.Add<Ocean>(world.Node);
                ocean.FourierWaves = ocean.GerstnerWaves = false;
                ocean.Foam = 0;
            }
            ocean.Enabled = true;
            if (on && feature == Foam && ocean.Foam <= 0) ocean.Foam = 1;
            if (feature == FFTOcean) ocean.FourierWaves = on;
            if (feature == GerstnerWave) ocean.GerstnerWaves = on;
        }
        if (feature is GI or IBL or SSGI or SSR or >= PCF and <= RTAO)
        {
            lighting ??= world.Node.Get<CoastLighting>() ?? scene.Add<CoastLighting>(world.Node);
            lighting.Enabled = true;
            switch (feature)
            {
                case GI: lighting.RayGI = on; break;
                case IBL: lighting.EnvironmentLight = on; break;
                case SSGI: lighting.ScreenGI = on; break;
                case SSR: lighting.Reflections = on; break;
                case >= PCF and <= RayTracedShadow:
                    lighting.Shadows = on ? feature switch
                    {
                        PCSS => ShadowFilter.PCSS, VSM => ShadowFilter.Variance,
                        RayTracedShadow => ShadowFilter.RayTraced, _ => ShadowFilter.PCF,
                    } : ShadowFilter.Hard;
                    break;
                case >= SSAO and <= RTAO:
                    lighting.Occlusion = on ? feature switch
                    {
                        HBAO => AmbientOcclusion.HBAO, GTAO => AmbientOcclusion.GTAO,
                        RTAO => AmbientOcclusion.RayTraced, _ => AmbientOcclusion.SSAO,
                    } : AmbientOcclusion.Off;
                    break;
            }
        }
        switch (feature)
        {
            case PVS: world.UsePvs = on; break;
            case MeshShader: world.MeshShading = on; break;
            case VRS: world.VariableRate = on; break;
            case OcclusionCulling: world.OcclusionCulling = on; break;
            case Foliage: world.Foliage = on; break;
            case Grass: world.Grass = on; break;
        }
    }

    public void Inspect(RenderFeature feature)
    {
        world.DebugFeature = feature;
        world.View = CoastView.Beauty;
    }

    public static string Words(string name) => string.Concat(name.Select((c, i) =>
        i > 0 && char.IsUpper(c) && char.IsLower(name[i - 1]) ? " " + c : c.ToString()));

    public static string Title(RenderFeature f) => f switch
    {
        FFTOcean => "FFT ocean", RayTracedShadow => "Ray traced shadows",
        DayNight => "Day / night cycle", GPUDriven => "GPU driven", HiZ => "Hi-Z", Deferred => "Deferred lighting",
        CPUParticle => "CPU particles", GPUParticle => "GPU particles", ComputeParticles => "Compute simulation",
        _ => Words(f.ToString()),
    };

    public static string Legend(RenderFeature f) => f switch
    {
        HiZ => "Maximum depth by block. Select the level with Depth Mip. Disabled shows full depth.",
        RenderGraph => "Rows depend on columns in cyan. Green graphics, blue compute, orange transfer, gray fixed schedule.",
        Deferred => "Top row shows color and normals. Bottom shows roughness / metal and motion / depth.",
        GPUDriven => "Log instance counts. Plain scenes show total, visible, outside and hidden. Terrain adds camera and shadow groups. Blue GPU, orange CPU.",
        FrustumCulling => "Top down. White camera, green visible, red outside the frustum.",
        OcclusionCulling => "Top down. White camera, green visible, orange hidden by current depth.",
        MeshShader => "Green marks grass drawn with mesh shaders. Gray indicates vertex fallback.",
        VRS => "Green marks geometry using the 2×2 shading rate. Gray uses the normal rate.",
        WorldPartition => "Colors label cells. With partitioning off, meshes use pivot distance and terrain loads as one batch.",
        WorldStreaming => "Green resident, amber terrain pending, gray frozen, blue always loaded. Disable to pin the current region.",
        FloatingOrigin => "Red and green show local X/Z. Blue identifies the 128 m origin block.",
        PVS => "Red tiles omit hidden props. Green remains potentially visible.",
        Heightmap => "Red and green show height. Blue shows slope.",
        TerrainLOD => "Color identifies the terrain level. Disable for a single resolution.",
        GeometryClipmap => "White tile edges, blue to green LOD rings. Disable for quadtree selection.",
        VirtualTexture => "Red virtual address, green physical slot, blue page-table lookup.",
        RuntimeVirtualTexture => "Red and green material channels, blue path coverage. Gray uses direct evaluation.",
        ProceduralGeneration => "Green generated height, blue project tile, gray flat fallback.",
        PCG => "Orange rocks, green trees, yellow-green grass.",
        Billboard => "Red and green show the camera-facing card UVs.",
        PBR => "Direct response per unit of incoming light. Disable for Lambert diffuse.",
        IBL => "Diffuse irradiance and prefiltered specular from the environment.",
        RayTracing => "Red shadow, green ambient occlusion, blue indirect light. Black without ray queries.",
        GI => "Indirect diffuse radiance from traced bounces. Requires ray queries.",
        SSGI => "Indirect light from visible surfaces, log₂(1 + 32 × radiance).",
        CSM => "Red near, green middle, blue far. Mixed colors show cascade blending.",
        PCF => "White lit, black blocked. Filter Radius in shadow texels controls the edge width.",
        PCSS => "Contact hardening. Sun Radius controls penumbra growth with blocker distance.",
        VSM => "Visibility from filtered depth moments. Inspect bright leaks and narrow contacts.",
        RayTracedShadow => "White lit, black blocked. Blends to shadow maps at 70 to 84 m.",
        SSAO or HBAO or GTAO or RTAO => "White open, black occluded. Occlusion Radius is in metres.",
        SSR => "Reflected scene radiance on solids. Cyan indicates ocean hit confidence. Black means no hit.",
        AtmosphericScattering => "Combined sky scattering. Rayleigh and Mie views isolate each contribution.",
        Rayleigh => "Radiance scattered by molecules along the viewing direction.",
        Mie => "Aerosol scattering. Adjust Haze to control its density.",
        VolumetricCloud => "Red cloud opacity, green sunlit coverage, blue shadowed coverage.",
        HeightFog => "Opacity of the exponential height layer.",
        VolumetricFog => "Red total opacity, green sunlit fog, blue shadowed fog.",
        RayMarching => "Red cloud steps, green fog steps relative to 96 samples, blue accumulated opacity.",
        DayNight => "Lower strip shows day and night. White marks the current hour. Gray indicates a fixed hour.",
        RenderFeature.Weather => "Blue rain, red snow, green exposed surfaces. Clear weather has zero contribution.",
        FFTOcean or GerstnerWave => "48 m field. Red height, green X slope, blue Z slope. Subtract 0.5 to read each value.",
        Foam => "Red breaking waves, green accumulated foam, blue shore contact.",
        Underwater => "At the interface, red reflection, green transmission through water, blue refraction weight.",
        CPUParticle => "CPU emitters, isolated from weather, spray and smoke.",
        GPUParticle => "Simulated spray and precipitation. Adjust the weather or spray count to populate the view.",
        ComputeParticles => "Red and green show GPU velocity. Blue shows age. Disable for analytic playback.",
        Ribbon => "Red spans ribbon width. Green runs along the strip from head to tail.",
        Trail => "Red marks older samples. Green marks the head. Move an emitter to inspect continuity.",
        SoftParticle => "Red near geometry, green clear of intersections, blue coverage.",
        Flipbook => "The 16 animation frames in playback order.",
        Distortion => "Red and green show absolute displacement. Blue shows total warp.",
        Dissolve => "Green surviving noise, red near the threshold. Set Dissolve on a material or on Coast Effects for the beacon.",
        FlowMap => "Red and green encode flow. Blue shows two-phase advection.",
        Noise => "Fractal noise field with the scene seed.",
        FluidSimulation => "Red and green show projected velocity. Blue is smoke density.",
        VectorField => "A moving slice of the 3D velocity field. RGB encode the three components.",
        OIT => "Red accumulated opacity, green weighted coverage, blue tile occupancy relative to 96 sprites.",
        TAA => "Red depth rejection, green correction, blue motion. A cut rejects all history.",
        TAAU => "Left source resolution. Right depth rejection, temporal correction and motion.",
        DLSS => "Left input, right output. Green bar for NGX, orange for fallback.",
        FrameGeneration => "Green real frame, orange midpoint. Bright areas differ from the next real frame.",
        HDR => "Red counts stops above white. Green is base luminance. Blue marks shadows.",
        ToneMapping => "Mapped linear color before grading. The lower ramp spans input values 0 to 4.",
        Bloom => "Isolated bright-pass pyramid. Use Bloom Threshold on Coast Film.",
        DepthOfField => "Red near blur, blue far blur. Set the aperture and focus distance on the camera.",
        MotionBlur => "Shutter displacement in pixels. Red horizontal, green vertical, blue speed. Move the camera.",
        ColorGrading => "Absolute change from contrast and saturation, amplified eight times.",
        LUT => "Change from the 3D lookup table. The strip samples an RGB ramp with blue fixed at 0.5.",
        AutoExposure => "Log luminance histogram with a marker at the trimmed geometric mean.",
        LensFlare => "Visible ghosts and glare. The sun must be on screen and unobstructed.",
        ChromaticAberration => "Red and blue show the horizontal and vertical offsets from the image center.",
        Vignette => "Amount of radial light loss before tone mapping.",
        FilmGrain => "Signed grain centered on 0.5. Adjust Film Grain to change the amplitude.",
        Sharpen => "Absolute high-frequency correction, amplified ten times.",
        Dithering => "Noise added in sRGB code values, centered on 0.5.",
        Outline => "Depth and normal discontinuities. Adjust Outline and Outline Width on Coast Film.",
        _ => "Green marks the selected geometry.",
    };
}
