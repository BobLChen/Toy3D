using Toy3D.Scenes;

namespace Toy3D.Rendering;

public readonly record struct CoastStatus(Reconstruction Requested, Reconstruction Active, bool FrameGeneration,
    bool HardwareRays, bool GpuDriven, bool Deferred, bool MeshShader, bool VariableRate, RenderFeature Debug, UInt128 Disabled,
    ShadowFilter Shadows, AmbientOcclusion Occlusion);

internal sealed record CoastFrame(Coast World, Camera? Lens, SunAndSky Sky, CoastLighting Lighting,
    Ocean? Ocean, CoastFilm Film, CoastEffects? Effects)
{
    public CameraPipelineSettings Settings;
    public bool On(RenderFeature feature) => Settings.IsEnabled(feature);
    public bool Beauty => World.View == CoastView.Beauty && World.DebugFeature == RenderFeature.None;
    public bool FilmView => Beauty || World.DebugFeature is >= RenderFeature.TAA and <= RenderFeature.FrameGeneration
        or >= RenderFeature.HDR and <= RenderFeature.Outline;
    public bool Interpolate => (Settings.FrameGeneration || World.DebugFeature == RenderFeature.FrameGeneration) &&
        On(RenderFeature.FrameGeneration) && (Beauty || World.DebugFeature == RenderFeature.FrameGeneration);
    public bool GpuDriven => On(RenderFeature.GPUDriven);
    public bool HiZ => On(RenderFeature.HiZ);
    public bool Cull => World.OcclusionCulling && On(RenderFeature.OcclusionCulling) && GpuDriven;
    public bool RayGI => (Settings.RayGI || World.DebugFeature is RenderFeature.GI or RenderFeature.RayTracing) && On(RenderFeature.GI);
    public bool Ibl => (Lighting.EnvironmentLight || World.DebugFeature == RenderFeature.IBL) && On(RenderFeature.IBL);
    public bool ScreenGI => (Lighting.ScreenGI || World.DebugFeature == RenderFeature.SSGI) && On(RenderFeature.SSGI);
    public bool Reflections => (Lighting.Reflections || World.DebugFeature == RenderFeature.SSR) && On(RenderFeature.SSR);
    public bool Foam => Ocean?.Foam > 0 && On(RenderFeature.Foam);
    public bool Gerstner => Ocean?.GerstnerWaves == true && On(RenderFeature.GerstnerWave);
    internal bool LocalRays;
    public bool Rays => On(RenderFeature.RayTracing) && (LocalRays || Shadows == ShadowFilter.RayTraced ||
        Occlusion == AmbientOcclusion.RayTraced || RayGI);

    public ShadowFilter Shadows => SelectShadow(true);
    public ShadowFilter SelectShadow(bool hardware)
    {
        var choice = World.DebugFeature switch
        {
            RenderFeature.PCF => ShadowFilter.PCF,
            RenderFeature.PCSS => ShadowFilter.PCSS,
            RenderFeature.VSM => ShadowFilter.Variance,
            RenderFeature.RayTracedShadow or RenderFeature.RayTracing => ShadowFilter.RayTraced,
            _ => Settings.Shadows,
        };
        if (choice == ShadowFilter.RayTraced && (!hardware || !On(RenderFeature.RayTracing) ||
            !On(RenderFeature.Deferred) || !On(RenderFeature.RayTracedShadow))) choice = ShadowFilter.PCSS;
        if (choice == ShadowFilter.Variance && !On(RenderFeature.VSM)) choice = ShadowFilter.PCF;
        if (choice == ShadowFilter.PCSS && !On(RenderFeature.PCSS)) choice = ShadowFilter.PCF;
        if (choice == ShadowFilter.PCF && !On(RenderFeature.PCF)) choice = ShadowFilter.Hard;
        return choice;
    }

    public AmbientOcclusion Occlusion => SelectOcclusion(true);
    public AmbientOcclusion SelectOcclusion(bool hardware)
    {
        var choice = World.DebugFeature switch
        {
            RenderFeature.SSAO => AmbientOcclusion.SSAO,
            RenderFeature.HBAO => AmbientOcclusion.HBAO,
            RenderFeature.GTAO => AmbientOcclusion.GTAO,
            RenderFeature.RTAO or RenderFeature.RayTracing => AmbientOcclusion.RayTraced,
            _ => Settings.Occlusion,
        };
        if (choice == AmbientOcclusion.RayTraced && (!hardware || !On(RenderFeature.RayTracing) || !On(RenderFeature.RTAO)))
            choice = AmbientOcclusion.GTAO;
        return choice switch
        {
            AmbientOcclusion.SSAO when !On(RenderFeature.SSAO) => AmbientOcclusion.Off,
            AmbientOcclusion.HBAO when !On(RenderFeature.HBAO) => AmbientOcclusion.Off,
            AmbientOcclusion.GTAO when !On(RenderFeature.GTAO) => AmbientOcclusion.Off,
            _ => choice,
        };
    }

    public Reconstruction Requested => World.DebugFeature switch
    {
        RenderFeature.TAA => Reconstruction.TAA,
        RenderFeature.TAAU => Reconstruction.TAAU,
        RenderFeature.DLSS => Reconstruction.DLSS,
        _ => Settings.Reconstruction,
    };

    public Reconstruction Reconstruction => Requested switch
    {
        Reconstruction.TAA when !On(RenderFeature.TAA) => Reconstruction.Native,
        Reconstruction.TAAU when !On(RenderFeature.TAAU) => Reconstruction.Native,
        Reconstruction.DLSS when !On(RenderFeature.DLSS) => On(RenderFeature.TAAU) ? Reconstruction.TAAU : Reconstruction.Native,
        _ => Requested,
    };

    private static readonly SunAndSky DefaultSky = new();
    private static readonly CoastLighting DefaultLight = new();
    public Reconstruction ActiveReconstruction(bool dlssActive) =>
        Reconstruction == Reconstruction.DLSS && !dlssActive
            ? On(RenderFeature.TAAU) ? Reconstruction.TAAU : Reconstruction.Spatial
            : Reconstruction;

    private static readonly CoastFilm DefaultFilm = new();

    public static CoastFrame? Read(SceneWorld world, Camera? lens, CoastFrame? previous, Coast? fallback = null)
    {
        var coast = Find<Coast>() ?? fallback;
        if (coast == null) return null;
        var sky = Find<SunAndSky>() ?? DefaultSky;
        var lighting = Find<CoastLighting>() ?? DefaultLight;
        var ocean = Find<Ocean>();
        var film = Find<CoastFilm>() ?? DefaultFilm;
        var effects = Find<CoastEffects>();
        if (previous != null && previous.World == coast && previous.Lens == lens && previous.Sky == sky &&
            previous.Lighting == lighting && previous.Ocean == ocean && previous.Film == film && previous.Effects == effects)
            return previous;
        return new(coast, lens, sky, lighting, ocean, film, effects);

        T? Find<T>() where T : Component
        {
            for (int i = 0; i < world.Nodes.Count; i++)
                if (world.Nodes[i].Get<T>() is { Enabled: true } component && component.Node.ActiveInHierarchy)
                    return component;
            return null;
        }
    }
}
