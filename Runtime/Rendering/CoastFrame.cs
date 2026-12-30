using Toy3D.Scenes;

namespace Toy3D.Rendering;

internal sealed record CoastFrame(Coast World, Camera? Lens, SunAndSky Sky, CoastLighting Lighting,
    Ocean? Ocean, CoastFilm Film, CoastEffects? Effects)
{
    public bool Rays => Lighting.Shadows == ShadowFilter.RayTraced || Lighting.Occlusion == AmbientOcclusion.RayTraced ||
        Lighting.RayGI;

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
