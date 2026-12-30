using Toy3D.Scenes;

namespace Toy3D.Rendering;

public readonly record struct CoastStatus(Reconstruction Requested, Reconstruction Active, bool FrameGeneration,
    bool HardwareRays, bool GpuDriven, bool Deferred, bool MeshShader, bool VariableRate, RenderFeature Debug, UInt128 Disabled);

internal sealed record CoastFrame(Coast World, Camera? Lens, SunAndSky Sky, CoastLighting Lighting,
    Ocean? Ocean, CoastFilm Film, CoastEffects? Effects)
{
    public bool On(RenderFeature feature) => World.IsEnabled(feature);
    public bool Beauty => World.View == CoastView.Beauty && World.DebugFeature == RenderFeature.None;
    public bool GpuDriven => On(RenderFeature.GPUDriven);
    public bool HiZ => On(RenderFeature.HiZ);
    public bool Cull => World.OcclusionCulling && On(RenderFeature.OcclusionCulling) && GpuDriven;
    public bool RayGI => Lighting.RayGI && On(RenderFeature.GI);
    public bool Rays => On(RenderFeature.RayTracing) && (Shadows == ShadowFilter.RayTraced ||
        Occlusion == AmbientOcclusion.RayTraced || RayGI);
    public ShadowFilter Shadows => Lighting.Shadows switch
    {
        ShadowFilter.RayTraced when !On(RenderFeature.Deferred) || !On(RenderFeature.RayTracedShadow) => ShadowFilter.PCSS,
        ShadowFilter.Variance when !On(RenderFeature.VSM) => ShadowFilter.PCF,
        _ => Lighting.Shadows,
    };
    public AmbientOcclusion Occlusion => Lighting.Occlusion switch
    {
        AmbientOcclusion.SSAO when !On(RenderFeature.SSAO) => AmbientOcclusion.Off,
        AmbientOcclusion.HBAO when !On(RenderFeature.HBAO) => AmbientOcclusion.Off,
        AmbientOcclusion.GTAO when !On(RenderFeature.GTAO) => AmbientOcclusion.Off,
        AmbientOcclusion.RayTraced when !On(RenderFeature.RTAO) => AmbientOcclusion.Off,
        _ => Lighting.Occlusion,
    };
    public Reconstruction Reconstruction => Film.Reconstruction switch
    {
        Reconstruction.TAA when !On(RenderFeature.TAA) => Reconstruction.Native,
        Reconstruction.TAAU when !On(RenderFeature.TAAU) => Reconstruction.Native,
        Reconstruction.DLSS when !On(RenderFeature.DLSS) => On(RenderFeature.TAAU) ? Reconstruction.TAAU : Reconstruction.Native,
        _ => Film.Reconstruction,
    };

    private static readonly SunAndSky DefaultSky = new();
    private static readonly CoastLighting DefaultLight = new();
    private static readonly CoastFilm DefaultFilm = new();

    public static CoastFrame? Read(SceneWorld world, Camera? lens)
    {
        var coast = Find<Coast>();
        return coast == null ? null : new(coast, lens, Find<SunAndSky>() ?? DefaultSky,
            Find<CoastLighting>() ?? DefaultLight, Find<Ocean>(), Find<CoastFilm>() ?? DefaultFilm, Find<CoastEffects>());

        T? Find<T>() where T : Component
        {
            for (int i = 0; i < world.Nodes.Count; i++)
                if (world.Nodes[i].Get<T>() is { Enabled: true } component && component.Node.ActiveInHierarchy)
                    return component;
            return null;
        }
    }
}
