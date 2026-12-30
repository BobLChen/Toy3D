using Avalonia.Controls;
using Avalonia.Layout;
using Toy3D.Scenes;
using static Toy3D.Editor.Studio.StudioUI;
using static Toy3D.Scenes.RenderFeature;

namespace Toy3D.Editor.Studio;

internal sealed partial class StudioInspector
{
    private int _renderGroup;
    private static readonly (string Name, RenderFeature[] Features)[] FeatureGroups =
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
    ];

    private void Rendering(StackPanel body, Coast world)
    {
        var group = Group(body, "Rendering", "Renderer", IconButton("Reset", "Return to beauty", () => Inspect(None)));
        var active = world.DebugFeature;
        group.Children.Add(Choice(FeatureGroups.Select(g => g.Name).ToArray(), _renderGroup, index =>
        {
            _renderGroup = index;
            Rebuild();
        }));
        if (active != None)
        {
            var back = ActionButton("Exit debug  ·  " + Title(active), () => Inspect(None), "Close", true);
            back.HorizontalAlignment = HorizontalAlignment.Stretch;
            group.Children.Add(back);
            group.Children.Add(Note(Legend(active)));
        }
        var lighting = Studio.World.Nodes.Where(n => n.ActiveInHierarchy).Select(n => n.Get<CoastLighting>())
            .FirstOrDefault(l => l is { Enabled: true });
        var light = lighting ?? new CoastLighting();
        var ocean = Studio.World.Nodes.Where(n => n.ActiveInHierarchy).Select(n => n.Get<Ocean>())
            .FirstOrDefault(o => o is { Enabled: true });
        var effects = Studio.World.Nodes.Where(n => n.ActiveInHierarchy).Select(n => n.Get<CoastEffects>())
            .FirstOrDefault(e => e is { Enabled: true });
        foreach (var feature in FeatureGroups[_renderGroup].Features)
        {
            bool enabled = world.IsEnabled(feature) && (feature switch
            {
                PVS => world.UsePvs,
                MeshShader => world.MeshShading,
                VRS => world.VariableRate,
                OcclusionCulling => world.OcclusionCulling,
                Foliage => world.Foliage,
                Grass => world.Grass,
                CPUParticle => effects?.Embers == true,
                Trail => effects?.Trails == true,
                FluidSimulation => effects?.Smoke == true,
                FFTOcean => ocean?.FourierWaves == true,
                GerstnerWave => ocean?.GerstnerWaves == true,
                Foam or Underwater => ocean != null,
                GI => light.RayGI,
                IBL => light.EnvironmentLight,
                SSGI => light.ScreenGI,
                SSR => light.Reflections,
                PCF => light.Shadows == ShadowFilter.PCF,
                PCSS => light.Shadows == ShadowFilter.PCSS,
                VSM => light.Shadows == ShadowFilter.Variance,
                RayTracedShadow => light.Shadows == ShadowFilter.RayTraced,
                SSAO => light.Occlusion == AmbientOcclusion.SSAO,
                HBAO => light.Occlusion == AmbientOcclusion.HBAO,
                GTAO => light.Occlusion == AmbientOcclusion.GTAO,
                RTAO => light.Occlusion == AmbientOcclusion.RayTraced,
                _ => true,
            });
            var toggle = Flag(Title(feature), enabled, on => Studio.Edit(scene =>
            {
                world.SetFeature(feature, on);
                if (feature is CPUParticle or Trail or FluidSimulation)
                {
                    effects ??= world.Node.Get<CoastEffects>() ?? scene.Add<CoastEffects>(world.Node);
                    effects.Enabled = true;
                    if (feature == CPUParticle) effects.Embers = on;
                    if (feature == Trail) effects.Trails = on;
                    if (feature == FluidSimulation) effects.Smoke = on;
                }
                if (feature is >= FFTOcean and <= Underwater)
                {
                    ocean ??= world.Node.Get<Ocean>() ?? scene.Add<Ocean>(world.Node);
                    ocean.Enabled = true;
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
            }));
            toggle.Tag = feature;
            var inspect = ActionButton(active == feature ? "Hide" : "Debug",
                () => Inspect(active == feature ? None : feature), primary: active == feature);
            inspect.Tag = feature;
            ToolTip.SetTip(inspect, Legend(feature));
            Grid.SetColumn(inspect, 1);
            group.Children.Add(new Grid { ColumnDefinitions = new("*,Auto"), Children = { toggle, inspect } });
        }
        if (_renderGroup is 4 or 5)
            group.Children.Add(Note("Select one method. Debug previews a method without changing the selection."));
        if (_renderGroup is 3 or 4 or 5 && !world.IsEnabled(RayTracing))
            group.Children.Add(Note("Hardware rays disabled. Ray GI is off. Shadows and AO fall back to raster methods."));
        if (_renderGroup == 6 && !world.IsEnabled(RayMarching))
            group.Children.Add(Note("Clouds and volumetric fog require ray marching. Sky and height fog use analytic integration."));
        if (_renderGroup == 6 && !world.IsEnabled(AtmosphericScattering))
            group.Children.Add(Note("Enable atmospheric scattering to show the Rayleigh and Mie contributions."));
        if (_renderGroup == 8 && !world.IsEnabled(GPUParticle))
            group.Children.Add(Note("Enable GPU particles to see simulation and spray. CPU trails remain independent."));
        if (!world.IsEnabled(GPUDriven))
            group.Children.Add(Note("CPU draws active. Occlusion culling requires GPU driven draws."));

        void Inspect(RenderFeature feature) => Studio.Edit(_ =>
        {
            world.DebugFeature = feature;
            world.View = CoastView.Beauty;
        });
    }

    private static string Title(RenderFeature f) => f switch
    {
        GPUDriven => "GPU driven", HiZ => "Hi-Z", Deferred => "Deferred lighting",
        CPUParticle => "CPU particles", GPUParticle => "GPU particles", ComputeParticles => "Compute simulation",
        _ => Words(f.ToString()),
    };

    private static string Legend(RenderFeature f) => f switch
    {
        HiZ => "Maximum depth by block. Select the level with Depth Mip. Disabled shows full depth.",
        RenderGraph => "Rows depend on columns in cyan. Green graphics, blue compute, orange transfer, gray fixed schedule.",
        Deferred => "Top row shows color and normals. Bottom shows roughness / metal and motion / depth.",
        GPUDriven => "Instance counts per draw, on a log scale. Camera groups, shadow groups and far terrain. Blue GPU, orange CPU.",
        FrustumCulling => "Top down. White camera, green visible, red outside the frustum.",
        OcclusionCulling => "Top down. White camera, green visible, orange hidden by current depth.",
        MeshShader => "Green marks grass drawn with mesh shaders. Gray indicates vertex fallback.",
        VRS => "Green marks geometry using the 2×2 shading rate. Gray uses the normal rate.",
        WorldPartition => "Colors label independent cells. Disabling partitioning replaces the region as one batch.",
        WorldStreaming => "Green resident, amber pending, gray frozen. Disable to pin the current region.",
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
        VolumetricCloud => "Cloud opacity from the camera to the first surface.",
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
        Dissolve => "Green surviving noise, red near the threshold. Set Dissolve on Coast Effects.",
        FlowMap => "Red and green encode flow. Blue shows two-phase advection.",
        Noise => "Fractal noise field with the scene seed.",
        FluidSimulation => "Red and green show projected velocity. Blue is smoke density.",
        VectorField => "A moving slice of the 3D velocity field. RGB encode the three components.",
        OIT => "Red accumulated opacity, green weighted coverage, blue tile occupancy relative to 96 sprites.",
        _ => "Green marks the selected geometry.",
    };
}
