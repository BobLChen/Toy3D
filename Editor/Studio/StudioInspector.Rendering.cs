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
                _ => true,
            });
            var toggle = Flag(Title(feature), enabled, on => Studio.Edit(_ =>
            {
                world.SetFeature(feature, on);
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
        _ => "Green marks the selected geometry.",
    };
}
